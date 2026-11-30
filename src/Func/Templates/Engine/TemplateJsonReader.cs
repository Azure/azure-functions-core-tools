// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Mount;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Reads a template's raw <c>template.json</c> through the engine's mount points.
/// </summary>
internal sealed class TemplateJsonReader : ITemplateJsonReader
{
    internal static readonly Guid ComponentId = new("6B0F3C1E-5D7A-4C52-9E61-2F8A4D3B7C90");

    /// <inheritdoc />
    public Guid Id => ComponentId;

    /// <inheritdoc />
    public async Task<JsonDocument> ReadAsync(
        IEngineEnvironmentSettings settings, ITemplateInfo template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(template);
        if (!settings.TryGetMountPoint(template.MountPointUri, out IMountPoint? mount) || mount is null)
        {
            throw new IOException($"Could not mount template source '{template.MountPointUri}'.");
        }

        using (mount)
        {
            IFile? file = mount.FileInfo(template.ConfigPlace);
            if (file is null || !file.Exists)
            {
                throw new FileNotFoundException("The template configuration was not found.", template.ConfigPlace);
            }

            using Stream stream = file.OpenRead();
            return await JsonDocument.ParseAsync(stream,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip },
                cancellationToken);
        }
    }
}
