// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Configuration;

internal sealed class ProjectStackConfiguration(IFileSystem fileSystem, ILocalSettingsProvider localSettings) : IProjectStackConfiguration
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private static readonly JsonNodeOptions _nodeOptions = new() { PropertyNameCaseInsensitive = false };
    private static readonly JsonDocumentOptions _documentOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly ILocalSettingsProvider _localSettings = localSettings ?? throw new ArgumentNullException(nameof(localSettings));

    public ProjectStackSettings Read(DirectoryInfo projectDirectory)
    {
        JsonObject? root = ReadRoot(projectDirectory);
        if (root is null)
        {
            LocalSettingsSnapshot local = _localSettings.Get(projectDirectory);
            if (local.WorkerRuntimeReadError is { } error)
            {
                throw new ProjectStackConfigurationException(error);
            }
            return new(WorkerRuntime: local.WorkerRuntime,
                IsAdoptable: _fileSystem.FileExists(Path.Combine(projectDirectory.FullName, "host.json")));
        }

        JsonObject? stack = GetStack(root);
        return new(HasProjectConfig: true,
            StackIdentifier: GetString(stack, CliConfigurationNames.StackRuntimeKey),
            Language: GetString(stack, CliConfigurationNames.StackLanguageKey),
            InitializationPending: ReadInitializationPending(root,
                CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory)));
    }

    public IReadOnlyDictionary<string, string> ReadAttributes(DirectoryInfo projectDirectory)
    {
        JsonObject? root = ReadRoot(projectDirectory);
        return ReadAttributes(root is null ? null : GetStack(root),
            CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory));
    }

    public Stream? OpenConfigurationWithoutAttributes(DirectoryInfo projectDirectory)
    {
        JsonObject? root = ReadRoot(projectDirectory);
        if (root is null)
        {
            return null;
        }

        // Attribute validation belongs to commands that consume facts, not to host startup.
        foreach ((string name, JsonNode? node) in root)
        {
            if (!name.Equals(CliConfigurationNames.StackSectionName, StringComparison.OrdinalIgnoreCase)
                || node is not JsonObject section)
            {
                continue;
            }

            foreach (string key in section.Select(property => property.Key)
                .Where(key => key.Equals("attributes", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                section.Remove(key);
            }
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(root.ToJsonString()));
    }

    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        CancellationToken cancellationToken, bool initializationPending = false)
        => CreateWithAttributesAsync(projectDirectory, stack, language,
            ReadOnlyDictionary<string, string>.Empty, cancellationToken, initializationPending);

    public async Task CreateWithAttributesAsync(DirectoryInfo projectDirectory, IProjectStack stack,
        LanguageDescriptor? language, IReadOnlyDictionary<string, string> attributes,
        CancellationToken cancellationToken, bool initializationPending = false)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(attributes);
        cancellationToken.ThrowIfCancellationRequested();
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        IReadOnlyDictionary<string, string> validated = ValidateAttributes(attributes, path);
        JsonObject section = new() { [CliConfigurationNames.StackRuntimeKey] = stack.Descriptor.Identifier };
        if (language is not null)
        {
            LanguageDescriptor supported = GetDeclaredLanguage(stack, language);
            if (stack.SupportedLanguages.Count > 1)
            {
                section[CliConfigurationNames.StackLanguageKey] = supported.LanguageIdentifier;
            }
        }

        if (validated.Count > 0)
        {
            section["attributes"] = JsonSerializer.SerializeToNode(validated);
        }

        JsonObject root = new() { [CliConfigurationNames.StackSectionName] = section };
        if (initializationPending)
        {
            root[CliConfigurationNames.InitializationPendingKey] = true;
        }

        // Never replace a config created by another invocation after our initial read.
        string staging = $"{path}.{Guid.NewGuid():N}";
        try
        {
            await _fileSystem.WriteAllTextAsync(staging, root.ToJsonString(_jsonOptions) + Environment.NewLine, cancellationToken);
            _fileSystem.MoveFile(staging, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectStackConfigurationException($"Could not create '{path}': {ex.Message}", ex);
        }
        finally
        {
            await _fileSystem.DeleteFileIfExistsAsync(staging);
        }
    }

    public async Task CompleteInitializationAsync(DirectoryInfo directory, IProjectStack stack,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stack);
        cancellationToken.ThrowIfCancellationRequested();
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(directory);
        JsonObject? root = ReadRoot(directory);
        if (root is null || !ReadInitializationPending(root, path)
            || !string.Equals(GetString(GetStack(root), CliConfigurationNames.StackRuntimeKey),
                stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase))
        {
            throw new ProjectStackConfigurationException(
                $"Project config '{path}' changed before initialization could finish. Nothing was changed.");
        }

        string key = root.Select(property => property.Key)
            .Single(key => key.Equals(CliConfigurationNames.InitializationPendingKey,
                StringComparison.OrdinalIgnoreCase));
        root.Remove(key);
        await WriteUpdateAsync(path, root, cancellationToken);
    }

    public async Task AddMissingLanguageAsync(DirectoryInfo projectDirectory, IProjectStack stack,
        LanguageDescriptor language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(language);
        await AddMissingFactsAsync(projectDirectory, stack, language, ReadOnlyDictionary<string, string>.Empty,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> AddMissingFactsAsync(
        DirectoryInfo directory, IProjectStack stack, LanguageDescriptor? language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(attributes);
        cancellationToken.ThrowIfCancellationRequested();
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(directory);
        IReadOnlyDictionary<string, string> detected = ValidateAttributes(attributes, path);
        JsonObject? root = ReadRoot(directory);
        JsonObject? section = root is null ? null : GetStack(root);
        if (root is not null && ReadInitializationPending(root, path))
        {
            throw new ProjectStackConfigurationException(
                $"Initialization of '{path}' did not finish. Repair cannot complete a partly created project. " +
                "Use 'func init --force' to start over; it deletes existing project files.");
        }

        if (section is null
            || !string.Equals(GetString(section, CliConfigurationNames.StackRuntimeKey),
                stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase)
            || (language is not null && GetString(section, CliConfigurationNames.StackLanguageKey) is not null))
        {
            throw new ProjectStackConfigurationException(
                $"Project config '{path}' changed before it could be completed. Re-run 'func init'.");
        }

        if (language is not null)
        {
            language = GetDeclaredLanguage(stack, language);
            if (stack.SupportedLanguages.Count < 2)
            {
                throw new ProjectStackConfigurationException(
                    $"Stack '{stack.Descriptor.Identifier}' does not require a persisted language.");
            }
        }

        IReadOnlyDictionary<string, string> stored = ReadAttributes(section, path);
        Dictionary<string, string> merged = new(stored, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in detected)
        {
            if (stored.TryGetValue(name, out string? existing)
                && !string.Equals(existing, value, StringComparison.Ordinal))
            {
                throw new ProjectStackConfigurationException(
                    $"Attribute '{name}' in '{path}' is '{existing}', but the project declares '{value}'. " +
                    "Resolve the disagreement before running 'func init' again. Nothing was changed.");
            }

            merged.TryAdd(name, value);
        }

        if (merged.Count == stored.Count && language is null)
        {
            return false;
        }

        if (merged.Count > stored.Count)
        {
            SetProperty(section, "attributes", JsonSerializer.SerializeToNode(merged));
        }

        if (language is not null)
        {
            SetProperty(section, CliConfigurationNames.StackLanguageKey,
                JsonValue.Create(language.LanguageIdentifier));
        }
        await WriteUpdateAsync(path, root!, cancellationToken);
        return true;
    }

    private async Task WriteUpdateAsync(string path, JsonObject root, CancellationToken cancellationToken)
    {
        try
        {
            await _fileSystem.WriteAllTextAsync(path, root.ToJsonString(_jsonOptions) + Environment.NewLine,
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectStackConfigurationException($"Could not update '{path}': {ex.Message}", ex);
        }
    }

    private static bool ReadInitializationPending(JsonObject root, string path)
    {
        if (!TryGetProperty(root, CliConfigurationNames.InitializationPendingKey, out JsonNode? node))
        {
            return false;
        }

        return node is JsonValue value && value.TryGetValue(out bool pending) ? pending
            : throw new ProjectStackConfigurationException(
                $"The '{CliConfigurationNames.InitializationPendingKey}' property in '{path}' must be a boolean. " +
                "Restore a valid configuration from a backup before running 'func init' again.");
    }

    private static IReadOnlyDictionary<string, string> ReadAttributes(JsonObject? section, string path)
    {
        if (section is null || !TryGetProperty(section, "attributes", out JsonNode? node))
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        using var document = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        try
        {
            return StackAttributeRules.Read(document.RootElement, path);
        }
        catch (ArgumentException ex)
        {
            throw new ProjectStackConfigurationException(ex.Message, ex);
        }
    }

    private static IReadOnlyDictionary<string, string> ValidateAttributes(
        IReadOnlyDictionary<string, string> attributes, string path)
    {
        try
        {
            return StackAttributeRules.Validate(attributes, path);
        }
        catch (ArgumentException ex)
        {
            throw new ProjectStackConfigurationException(ex.Message, ex);
        }
    }

    private JsonObject? ReadRoot(DirectoryInfo projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        try
        {
            using Stream? stream = _fileSystem.OpenReadIfExists(path);
            if (stream is null)
            {
                return null;
            }

            return JsonNode.Parse(stream, _nodeOptions, _documentOptions) as JsonObject
                ?? throw new ProjectStackConfigurationException($"Project config '{path}' must contain a JSON object.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ProjectStackConfigurationException($"Could not read project config '{path}': {ex.Message}", ex);
        }
    }

    private static JsonObject? GetStack(JsonObject root)
        => TryGetProperty(root, CliConfigurationNames.StackSectionName, out JsonNode? node) ? node switch
        {
            null => null,
            JsonObject section => section,
            _ => throw new ProjectStackConfigurationException(
                "The 'stack' property in .func/config.json must be an object."),
        } : null;

    private static string? GetString(JsonObject? section, string name)
    {
        if (section is null || !TryGetProperty(section, name, out JsonNode? node))
        {
            return null;
        }

        return node is JsonValue value && value.TryGetValue(out string? text) ? text
            : throw new ProjectStackConfigurationException(
                $"The 'stack.{name}' property in .func/config.json must be a string.");
    }

    private static bool TryGetProperty(JsonObject source, string name, out JsonNode? value)
    {
        value = null;
        bool found = false;
        foreach ((string key, JsonNode? node) in source)
        {
            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (found)
            {
                throw new ProjectStackConfigurationException(
                    $"Property '{name}' in .func/config.json is declared more than once. Remove the duplicate.");
            }

            value = node;
            found = true;
        }

        return found;
    }

    private static void SetProperty(JsonObject section, string name, JsonNode? value)
    {
        string key = section.Select(property => property.Key)
            .FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
        section[key] = value;
    }

    private static LanguageDescriptor GetDeclaredLanguage(IProjectStack stack, LanguageDescriptor language) =>
        stack.SupportedLanguages.SingleOrDefault(l => l == language) ?? throw new ProjectStackConfigurationException(
            $"Language '{language.LanguageIdentifier}' is not declared by stack '{stack.Descriptor.Identifier}'.");
}
