// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
            Language: GetString(stack, CliConfigurationNames.StackLanguageKey));
    }

    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        CancellationToken cancellationToken)
        => WriteAsync(projectDirectory, stack, language, overwrite: false, cancellationToken);

    public Task<string?> UpdateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        CancellationToken cancellationToken)
        => WriteAsync(projectDirectory, stack, language, overwrite: true, cancellationToken);

    private async Task<string?> WriteAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language, bool overwrite,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stack);
        cancellationToken.ThrowIfCancellationRequested();
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        string? languageIdentifier = null;
        if (language is not null)
        {
            LanguageDescriptor supported = GetDeclaredLanguage(stack, language);
            if (stack.SupportedLanguages.Count > 1)
            {
                languageIdentifier = supported.LanguageIdentifier;
            }
        }

        JsonObject root = [];
        JsonObject section = [];
        string? readFailure = null;
        if (overwrite)
        {
            try
            {
                root = ReadRoot(projectDirectory) ?? [];
                section = TryGetProperty(root, CliConfigurationNames.StackSectionName, out JsonNode? node)
                    && node is JsonObject existing ? existing : [];
            }
            catch (ProjectStackConfigurationException ex)
            {
                // Forced recovery is explicit; return the reason so the command reports the replacement.
                readFailure = ex.InnerException?.Message ?? ex.Message;
                root = [];
                section = [];
            }
        }

        SetProperty(section, CliConfigurationNames.StackRuntimeKey, JsonValue.Create(stack.Descriptor.Identifier));
        if (languageIdentifier is not null)
        {
            SetProperty(section, CliConfigurationNames.StackLanguageKey, JsonValue.Create(languageIdentifier));
        }
        else
        {
            string? languageKey = section.Select(property => property.Key)
                .FirstOrDefault(key => key.Equals(CliConfigurationNames.StackLanguageKey, StringComparison.OrdinalIgnoreCase));
            if (languageKey is not null)
            {
                section.Remove(languageKey);
            }
        }
        SetProperty(root, CliConfigurationNames.StackSectionName, section);

        // Without force, never replace a config created by another invocation after our initial read.
        string staging = $"{path}.{Guid.NewGuid():N}";
        try
        {
            await _fileSystem.WriteAllTextAsync(staging, root.ToJsonString(_jsonOptions) + Environment.NewLine, cancellationToken);
            _fileSystem.MoveFile(staging, path, overwrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectStackConfigurationException($"Could not create '{path}': {ex.Message}", ex);
        }
        finally
        {
            await _fileSystem.DeleteFileIfExistsAsync(staging);
        }

        return readFailure;
    }

    public async Task AddMissingLanguageAsync(DirectoryInfo projectDirectory, IProjectStack stack,
        LanguageDescriptor language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(language);
        cancellationToken.ThrowIfCancellationRequested();
        LanguageDescriptor supported = GetDeclaredLanguage(stack, language);
        if (stack.SupportedLanguages.Count < 2)
        {
            throw new ProjectStackConfigurationException($"Stack '{stack.Descriptor.Identifier}' does not require a persisted language.");
        }

        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        JsonObject? root = ReadRoot(projectDirectory);
        JsonObject? section = root is null ? null : GetStack(root);
        if (section is null
            || !string.Equals(GetString(section, CliConfigurationNames.StackRuntimeKey),
                stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase)
            || GetString(section, CliConfigurationNames.StackLanguageKey) is not null)
        {
            throw new ProjectStackConfigurationException(
                $"Project config '{path}' changed before its language could be completed. Re-run 'func init'.");
        }

        SetProperty(section, CliConfigurationNames.StackLanguageKey, JsonValue.Create(supported.LanguageIdentifier));
        SetProperty(root!, CliConfigurationNames.StackSectionName, section);
        await WriteUpdateAsync(path, root!, cancellationToken);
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
        // Enumerate the JSON before JsonObject materializes its dictionary, which rejects exact duplicate keys.
        using var document = JsonDocument.Parse(source.ToJsonString());
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (found)
            {
                throw new ProjectStackConfigurationException(
                    $"Property '{name}' in .func/config.json is declared more than once. Remove the duplicate.");
            }

            value = JsonNode.Parse(property.Value.GetRawText(), _nodeOptions);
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
