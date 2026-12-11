// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates;

/// <summary>
/// Template file changes matched using the template engine's glob semantics.
/// </summary>
internal sealed class TemplateFileChangeList(IList<TemplateFileChange> changes)
    : ReadOnlyCollection<TemplateFileChange>(changes), ITemplateFileChangeList
{
    /// <inheritdoc />
    public IEnumerable<TemplateFileChange> MatchSourcePattern(string sourcePattern)
    {
        ArgumentNullException.ThrowIfNull(sourcePattern);
        var glob = Glob.Parse(sourcePattern);
        return this.Where(change => glob.IsMatch(change.SourceRelativePath));
    }
}
