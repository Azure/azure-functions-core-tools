// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Captures the output directory and evaluated file outputs of template creation.
/// </summary>
public sealed class PostActionOutputs
{
    /// <summary>
    /// Initializes a snapshot of the evaluated template outputs.
    /// </summary>
    /// <param name="outputDirectory">The template output directory.</param>
    /// <param name="primaryOutputs">The primary output files.</param>
    /// <param name="fileChanges">The file changes evaluated by the template engine.</param>
    /// <exception cref="ArgumentNullException">The output directory, a collection, or a primary output is null.</exception>
    public PostActionOutputs(IDirectory outputDirectory, IReadOnlyList<IFile> primaryOutputs, ITemplateFileChangeList fileChanges)
    {
        ArgumentNullException.ThrowIfNull(outputDirectory);
        ArgumentNullException.ThrowIfNull(primaryOutputs);
        ArgumentNullException.ThrowIfNull(fileChanges);
        foreach (IFile file in primaryOutputs)
        {
            ArgumentNullException.ThrowIfNull(file, nameof(primaryOutputs));
        }

        OutputDirectory = outputDirectory;
        PrimaryOutputs = primaryOutputs;
        FileChanges = fileChanges;
    }

    /// <summary>
    /// Gets the output directory used for template creation.
    /// </summary>
    public IDirectory OutputDirectory { get; }

    /// <summary>
    /// Gets the primary output files declared by the template.
    /// </summary>
    public IReadOnlyList<IFile> PrimaryOutputs { get; }

    /// <summary>
    /// Gets the file changes evaluated by the template engine, not a filesystem audit.
    /// </summary>
    /// <remarks>
    /// Target paths are relative to <see cref="OutputDirectory"/>; resolve them with <see cref="IDirectory.GetFile"/>.
    /// </remarks>
    public ITemplateFileChangeList FileChanges { get; }
}
