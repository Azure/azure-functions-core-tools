// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates;

/// <summary>
/// Describes a file change evaluated by the template engine, mapping a template source path to an output target path.
/// </summary>
public sealed record TemplateFileChange
{
    /// <summary>
    /// Initializes an evaluated template file change.
    /// </summary>
    /// <param name="sourceRelativePath">The source path relative to the template root, as reported by the template engine.</param>
    /// <param name="targetRelativePath">The target path relative to the output directory.</param>
    /// <param name="kind">The evaluated change kind.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sourceRelativePath"/> or <paramref name="targetRelativePath"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="sourceRelativePath"/> or <paramref name="targetRelativePath"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a defined change kind.</exception>
    public TemplateFileChange(string sourceRelativePath, string targetRelativePath, TemplateFileChangeKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRelativePath);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown template file change kind.");
        }

        SourceRelativePath = sourceRelativePath;
        TargetRelativePath = targetRelativePath;
        Kind = kind;
    }

    /// <summary>
    /// Gets the source path relative to the template root, as reported by the template engine.
    /// </summary>
    public string SourceRelativePath { get; }

    /// <summary>
    /// Gets the target path relative to the template's output directory. The CLI uses forward slash separators.
    /// </summary>
    public string TargetRelativePath { get; }

    /// <summary>
    /// Gets the evaluated change kind.
    /// </summary>
    public TemplateFileChangeKind Kind { get; }
}
