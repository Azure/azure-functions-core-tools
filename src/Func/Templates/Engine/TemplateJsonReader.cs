// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Mount;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Reads a template's raw <c>template.json</c> and its additional configuration files through the engine's mount points.
/// </summary>
internal sealed class TemplateJsonReader : ITemplateJsonReader
{
    internal static readonly Guid ComponentId = new("6B0F3C1E-5D7A-4C52-9E61-2F8A4D3B7C90");

    private static readonly JsonDocumentOptions _documentOptions =
        new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <inheritdoc />
    public Guid Id => ComponentId;

    /// <inheritdoc />
    public Task<JsonDocument> ReadAsync(IEngineEnvironmentSettings settings, ITemplateInfo template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        return ReadAsync(settings, template, template.ConfigPlace, cancellationToken);
    }

    /// <inheritdoc />
    public Task<JsonDocument> ReadAdditionalConfigAsync(
        IEngineEnvironmentSettings settings, ITemplateInfo template, string fileName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        string folder = template.ConfigPlace[..(template.ConfigPlace.LastIndexOf('/') + 1)];
        return ReadAsync(settings, template, folder + fileName, cancellationToken);
    }

    private static async Task<JsonDocument> ReadAsync(
        IEngineEnvironmentSettings settings, ITemplateInfo template, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.TryGetMountPoint(template.MountPointUri, out IMountPoint? mount) || mount is null)
        {
            throw new IOException($"Could not mount template source '{template.MountPointUri}'.");
        }

        using (mount)
        {
            IFile? file = mount.FileInfo(path);
            if (file is null || !file.Exists)
            {
                throw new FileNotFoundException("The template configuration was not found.", path);
            }

            using Stream stream = file.OpenRead();
            using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return JsonDocument.Parse(await reader.ReadToEndAsync(cancellationToken), _documentOptions);
        }
    }
}
