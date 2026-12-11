// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates;

/// <summary>
/// The file changes evaluated by the template engine, with source-path glob matching.
/// </summary>
public interface ITemplateFileChangeList : IReadOnlyList<TemplateFileChange>
{
    /// <summary>
    /// Finds file changes whose <see cref="TemplateFileChange.SourceRelativePath"/> matches a template-engine glob.
    /// </summary>
    /// <param name="sourcePattern">The source-relative glob pattern.</param>
    /// <returns>Matching file changes in file-change order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourcePattern"/> is null.</exception>
    public IEnumerable<TemplateFileChange> MatchSourcePattern(string sourcePattern);
}
