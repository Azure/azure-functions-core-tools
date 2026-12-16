// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Acquires a validated template search index.
/// </summary>
internal interface ITemplateSearchCatalog
{
    /// <summary>
    /// Gets the complete index, optionally bypassing cached content and validators.
    /// </summary>
    /// <exception cref="TemplateSearchException">
    /// The index URL is not configured or invalid, or the index cannot be downloaded or is not a supported format.
    /// </exception>
    public Task<TemplateSearchIndex> GetIndexAsync(bool forceRefresh, CancellationToken cancellationToken);
}
