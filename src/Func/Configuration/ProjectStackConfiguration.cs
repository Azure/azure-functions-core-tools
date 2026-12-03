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
        ProjectStackSettings settings = new(HasProjectConfig: true,
            StackIdentifier: GetString(stack, CliConfigurationNames.StackRuntimeKey),
            Language: GetString(stack, CliConfigurationNames.StackLanguageKey));
        return WithSavedAttributes(settings, stack, CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory));
    }

    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        CancellationToken cancellationToken)
        => CreateAsync(projectDirectory, stack, language, ReadOnlyDictionary<string, string>.Empty, cancellationToken);

    public async Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken)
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
            section[CliConfigurationNames.StackAttributesKey] = JsonSerializer.SerializeToNode(validated);
        }

        JsonObject root = new() { [CliConfigurationNames.StackSectionName] = section };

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

    public async Task AddMissingFactsAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(language);
        cancellationToken.ThrowIfCancellationRequested();
        LanguageDescriptor supported = GetDeclaredLanguage(stack, language);
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        IReadOnlyDictionary<string, string> validated = ValidateAttributes(attributes, path);
        JsonObject? root = ReadRoot(projectDirectory);
        JsonObject? section = root is null ? null : GetStack(root);
        if (section is null
            || !string.Equals(GetString(section, CliConfigurationNames.StackRuntimeKey),
                stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase)
            || (GetString(section, CliConfigurationNames.StackLanguageKey) is { } savedLanguage
                && !supported.IsMatch(savedLanguage)))
        {
            throw new ProjectStackConfigurationException(
                $"Project config '{path}' changed before its facts could be completed. Re-run 'func init'.");
        }

        bool changed = stack.SupportedLanguages.Count > 1 && GetString(section, CliConfigurationNames.StackLanguageKey) is null;
        if (changed)
        {
            SetProperty(section, CliConfigurationNames.StackLanguageKey, JsonValue.Create(supported.LanguageIdentifier));
        }

        ProjectStackSettings saved = WithSavedAttributes(new(), section, path);
        if (saved.AttributesReadError is { } error)
        {
            throw new ProjectStackConfigurationException(error);
        }

        TryGetProperty(section, CliConfigurationNames.StackAttributesKey, out JsonNode? node);
        var entries = node as JsonObject;
        foreach ((string key, string value) in validated)
        {
            if (!saved.Attributes.ContainsKey(key))
            {
                if (entries is null)
                {
                    entries = [];
                    SetProperty(section, CliConfigurationNames.StackAttributesKey, entries);
                }

                entries.Add(key, value);
                changed = true;
            }
        }

        if (changed)
        {
            await WriteUpdateAsync(path, root!, cancellationToken);
        }
    }

    private async Task WriteUpdateAsync(string path, JsonObject root, CancellationToken cancellationToken)
    {
        try
        {
            await _fileSystem.WriteAllTextAsync(path, root.ToJsonString(_jsonOptions) + Environment.NewLine, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectStackConfigurationException($"Could not update '{path}': {ex.Message}", ex);
        }
    }

    private static ProjectStackSettings WithSavedAttributes(ProjectStackSettings settings, JsonObject? section, string path)
    {
        try
        {
            if (section is null || !TryGetProperty(section, CliConfigurationNames.StackAttributesKey, out JsonNode? node))
            {
                return settings;
            }

            using var document = JsonDocument.Parse(node?.ToJsonString() ?? "null");
            return settings with { Attributes = StackAttributeRules.Read(document.RootElement, path) };
        }
        catch (Exception ex) when (ex is ArgumentException or ProjectStackConfigurationException)
        {
            // Commands that don't use attributes must still run with a bad attributes section.
            return settings with { AttributesReadError = ex.Message };
        }
    }

    private static IReadOnlyDictionary<string, string> ValidateAttributes(IReadOnlyDictionary<string, string> attributes, string path)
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

            using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return JsonNode.Parse(reader.ReadToEnd(), _nodeOptions, _documentOptions) as JsonObject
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
            _ => throw new ProjectStackConfigurationException("The 'stack' property in .func/config.json must be an object."),
        } : null;

    private static string? GetString(JsonObject? section, string name)
    {
        if (section is null || !TryGetProperty(section, name, out JsonNode? node))
        {
            return null;
        }

        return node is JsonValue value && value.TryGetValue(out string? text) ? text
            : throw new ProjectStackConfigurationException($"The 'stack.{name}' property in .func/config.json must be a string.");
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
