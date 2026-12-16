// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Captures the output directory and evaluated file outputs of template creation.
/// </summary>
public sealed class PostActionOutputs
{
    /// <summary>
    /// Initializes a snapshot of the evaluated template outputs.
    /// </summary>
    /// <param name="basePath">The template output directory.</param>
    /// <param name="primaryOutputs">The primary output paths relative to the output directory.</param>
    /// <param name="fileChanges">The file changes evaluated by the template engine.</param>
    /// <exception cref="ArgumentNullException">A required collection or output path is null.</exception>
    /// <exception cref="ArgumentException">The output path or a primary output path is empty or whitespace.</exception>
    public PostActionOutputs(string basePath, IReadOnlyList<string> primaryOutputs, ITemplateFileChangeList fileChanges)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        ArgumentNullException.ThrowIfNull(primaryOutputs);
        ArgumentNullException.ThrowIfNull(fileChanges);
        foreach (string path in primaryOutputs)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(primaryOutputs));
        }

        BasePath = basePath;
        PrimaryOutputs = primaryOutputs;
        FileChanges = fileChanges;
    }

    /// <summary>
    /// Gets the output directory used for template creation.
    /// </summary>
    public string BasePath { get; }

    /// <summary>
    /// Gets the primary output paths relative to <see cref="BasePath"/>. The CLI uses forward slash separators.
    /// </summary>
    public IReadOnlyList<string> PrimaryOutputs { get; }

    /// <summary>
    /// Gets the file changes evaluated by the template engine, not a filesystem audit.
    /// </summary>
    public ITemplateFileChangeList FileChanges { get; }
}
