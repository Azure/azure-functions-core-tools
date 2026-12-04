// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reads the template search index URL from its dedicated environment variable.
/// </summary>
internal sealed class TemplateSearchOptionsSetup(IProcessEnvironment environment) : IConfigureOptions<TemplateSearchOptions>
{
    internal const string IndexUrlEnvironmentVariable = "FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL";

    private readonly IProcessEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));

    public void Configure(TemplateSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.IndexUrl = _environment.Get(IndexUrlEnvironmentVariable);
    }
}
