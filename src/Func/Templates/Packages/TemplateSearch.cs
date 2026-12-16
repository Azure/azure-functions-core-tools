// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Searches individual templates from the configured catalog.
/// </summary>
internal class TemplateSearch(ITemplateSearchCatalog catalog)
{
    private readonly ITemplateSearchCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

    /// <summary>
    /// Returns templates whose name or short name contains the supplied name, ignoring case.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    /// <exception cref="TemplateSearchException">The catalog cannot acquire a supported index.</exception>
    public virtual Task<IReadOnlyList<TemplateSearchResult>> SearchAsync(string name, CancellationToken cancellationToken)
        => SearchAsync(name, forceRefresh: false, cancellationToken);

    /// <summary>
    /// Searches the catalog, optionally forcing a fresh index download.
    /// </summary>
    public virtual async Task<IReadOnlyList<TemplateSearchResult>> SearchAsync(string name, bool forceRefresh, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        TemplateSearchIndex index = await _catalog.GetIndexAsync(forceRefresh, cancellationToken);
        return index.Search(name);
    }
}
