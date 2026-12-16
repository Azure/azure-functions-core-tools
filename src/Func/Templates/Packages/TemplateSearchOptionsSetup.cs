// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reads the template search index URL from its dedicated environment variable, falling back to the temporary repository-hosted index.
/// </summary>
internal sealed class TemplateSearchOptionsSetup(IProcessEnvironment environment) : IConfigureOptions<TemplateSearchOptions>
{
    internal const string IndexUrlEnvironmentVariable = "FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL";

    // Temporary until the Functions template index is published to the CDN; a copy of the CDN producer's manifest.
    internal const string DefaultIndexUrl = "https://raw.githubusercontent.com/Azure/azure-functions-core-tools/vnext/eng/templates/search-index.json";

    private readonly IProcessEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));

    public void Configure(TemplateSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? configured = _environment.Get(IndexUrlEnvironmentVariable);
        options.IndexUrl = string.IsNullOrWhiteSpace(configured) ? DefaultIndexUrl : configured;
    }
}
