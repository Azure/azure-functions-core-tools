// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Configures the template search index, independently of the template install feed.
/// </summary>
internal sealed class TemplateSearchOptions
{
    /// <summary>
    /// Gets or sets the absolute HTTP(S) URL of the template search index.
    /// </summary>
    public string? IndexUrl { get; set; }
}
