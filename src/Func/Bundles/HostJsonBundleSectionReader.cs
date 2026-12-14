// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Bundles;

/// <summary>
/// Filesystem-backed host.json extension bundle reader.
/// </summary>
internal sealed class HostJsonBundleSectionReader(IFileSystem fileSystem) : IHostJsonBundleSectionReader
{
    private static readonly JsonDocumentOptions _jsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public Task<HostJsonBundleSection?> ReadAsync(DirectoryInfo projectDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        return ReadAsync(_fileSystem.GetDirectory(projectDirectory.FullName), cancellationToken);
    }

    public async Task<HostJsonBundleSection?> ReadAsync(IDirectory projectDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);

        IFile hostJson = projectDirectory.GetFile("host.json");
        if (!hostJson.Exists)
        {
            return null;
        }

        string hostJsonPath = hostJson.FullName;
        try
        {
            await using Stream stream = hostJson.Open(new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite,
                Options = FileOptions.Asynchronous,
            });
            using JsonDocument document = await JsonDocument.ParseAsync(stream, _jsonOptions, cancellationToken);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ExtensionBundleConfigurationException(
                    $"host.json root must be a JSON object: '{hostJsonPath}'. Fix host.json.");
            }

            if (!document.RootElement.TryGetProperty("extensionBundle", out JsonElement bundle))
            {
                return null;
            }

            if (bundle.ValueKind != JsonValueKind.Object)
            {
                throw CreateInvalidBundleSection(hostJsonPath);
            }

            string bundleId = ReadRequiredString(bundle, "id", hostJsonPath);
            string bundleVersion = ReadRequiredString(bundle, "version", hostJsonPath);
            return new HostJsonBundleSection(bundleId, bundleVersion);
        }
        catch (JsonException ex)
        {
            throw new ExtensionBundleConfigurationException(
                $"host.json is not valid JSON: '{hostJsonPath}'. Fix host.json.",
                ex);
        }
        catch (IOException ex)
        {
            throw new ExtensionBundleConfigurationException(
                $"Could not read host.json: '{hostJsonPath}'. Check file permissions.",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ExtensionBundleConfigurationException(
                $"Could not read host.json: '{hostJsonPath}'. Check file permissions.",
                ex);
        }
    }

    private static string ReadRequiredString(JsonElement bundle, string propertyName, string hostJsonPath)
    {
        if (!bundle.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.String)
        {
            throw CreateInvalidBundleSection(hostJsonPath);
        }

        string? value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw CreateInvalidBundleSection(hostJsonPath);
        }

        return value;
    }

    private static ExtensionBundleConfigurationException CreateInvalidBundleSection(string hostJsonPath)
        => new(
            $"host.json extensionBundle must include non-empty string 'id' and 'version' values: '{hostJsonPath}'. "
            + "Fix host.json.");
}
