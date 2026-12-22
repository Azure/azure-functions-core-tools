// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Configuration;

internal sealed class LocalSettingsProvider(IFileSystem fileSystem) : ILocalSettingsProvider
{
    private static readonly JsonDocumentOptions _documentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly ConcurrentDictionary<IFileSystem, ConcurrentDictionary<string, LocalSettingsSnapshot>> _caches
        = new(ReferenceEqualityComparer.Instance);

    public LocalSettingsSnapshot Get(DirectoryInfo projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);

        return Get(_fileSystem.GetDirectory(projectDirectory.FullName));
    }

    public LocalSettingsSnapshot Get(IDirectory projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);

        ConcurrentDictionary<string, LocalSettingsSnapshot> cache = _caches.GetOrAdd(
            projectDirectory.FileSystem, static _ => new(StringComparer.OrdinalIgnoreCase));
        return cache.GetOrAdd(projectDirectory.FullName, static (_, directory) => ReadCore(directory), projectDirectory);
    }

    private static LocalSettingsSnapshot ReadCore(IDirectory projectDirectory)
    {
        IFile localSettings = projectDirectory.GetFile(CliConfigurationNames.LocalSettingsFileName);
        try
        {
            using Stream stream = localSettings.OpenRead();
            using var document = JsonDocument.Parse(stream, _documentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new()
                {
                    WorkerRuntimeReadError = "local.settings.json must contain a JSON object.",
                    LoadError = "The file must contain a JSON object.",
                };
            }

            bool isEncrypted = ReadNullableBoolean(document.RootElement, "IsEncrypted") == true;
            string? runtimeError = null;
            IReadOnlyDictionary<string, string> values = isEncrypted ? LocalSettingsSnapshot.Empty.Values : ReadValues(document.RootElement, out runtimeError);

            return new LocalSettingsSnapshot
            {
                IsEncrypted = isEncrypted,
                Values = values,
                WorkerRuntimeReadError = runtimeError,
                SkippedValueNames = isEncrypted ? [] : ReadSkippedValueNames(document.RootElement),
                HasNonObjectValues = !isEncrypted && ReadHasNonObjectValues(document.RootElement),
                Host = ReadHost(document.RootElement),
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return LocalSettingsSnapshot.Empty;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            string reason = DescribeReadFailure(ex);
            return new()
            {
                WorkerRuntimeReadError = $"Could not read {ProjectStackSettings.WorkerRuntimeSource}: {reason}",
                LoadError = reason,
            };
        }
    }

    // Exception messages can echo file content or paths, so report only the location of a parse error.
    private static string DescribeReadFailure(Exception ex) => ex is JsonException { LineNumber: { } line, BytePositionInLine: { } position }
        ? string.Create(CultureInfo.InvariantCulture, $"The file is not valid JSON (line {line + 1}, position {position + 1}).")
        : "The file could not be read.";

    private static IReadOnlyDictionary<string, string> ReadValues(JsonElement root, out string? runtimeError)
    {
        runtimeError = null;
        if (!root.TryGetProperty(CliConfigurationNames.LocalSettingsValuesSectionName, out JsonElement values))
        {
            return LocalSettingsSnapshot.Empty.Values;
        }

        if (values.ValueKind != JsonValueKind.Object)
        {
            runtimeError = $"Cannot read {ProjectStackSettings.WorkerRuntimeSource}: 'Values' must be an object.";
            return LocalSettingsSnapshot.Empty.Values;
        }

        Dictionary<string, string> result = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (JsonProperty property in values.EnumerateObject())
        {
            bool isWorkerRuntime = string.Equals(property.Name, CliConfigurationNames.WorkerRuntimeSettingName, StringComparison.OrdinalIgnoreCase);
            if (isWorkerRuntime)
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    runtimeError = $"{ProjectStackSettings.WorkerRuntimeSource} must be a string, not {property.Value.ValueKind}.";
                }
                else if (result.ContainsKey(property.Name))
                {
                    runtimeError = $"{ProjectStackSettings.WorkerRuntimeSource} is declared more than once.";
                }
            }

            string? value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False when !isWorkerRuntime => property.Value.GetRawText(),
                _ => null,
            };

            if (value is not null)
            {
                // Replace the key too: environment variable names are case-sensitive on Unix.
                result.Remove(property.Name);
                result[property.Name] = value;
            }
        }

        return result;
    }

    private static IReadOnlyList<string> ReadSkippedValueNames(JsonElement root)
    {
        if (!root.TryGetProperty(CliConfigurationNames.LocalSettingsValuesSectionName, out JsonElement values)
            || values.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        // Judged per property: a later entry that differs only by case must not mask an unsupported one.
        return
        [
            .. values.EnumerateObject()
                .Where(p => p.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                .Where(p => !string.Equals(p.Name, CliConfigurationNames.WorkerRuntimeSettingName, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static bool ReadHasNonObjectValues(JsonElement root)
        => root.TryGetProperty(CliConfigurationNames.LocalSettingsValuesSectionName, out JsonElement values)
            && values.ValueKind != JsonValueKind.Object;

    private static LocalSettingsHostSnapshot? ReadHost(JsonElement root)
    {
        if (!root.TryGetProperty(CliConfigurationNames.LocalSettingsHostSectionName, out JsonElement host)
            || host.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new LocalSettingsHostSnapshot
        {
            LocalHttpPort = ReadNullableInt32(host, "LocalHttpPort"),
            LocalHttpAddress = ReadNullableString(host, "LocalHttpAddress"),
            Cors = ReadNullableString(host, "CORS"),
            CorsCredentials = ReadNullableBoolean(host, "CORSCredentials"),
        };
    }

    private static int? ReadNullableInt32(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? ReadNullableString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? raw = value.GetString();
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    private static bool? ReadNullableBoolean(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out bool parsed) => parsed,
            _ => null,
        };
    }
}
