// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reads template catalog settings without inheriting workload settings.
/// </summary>
internal sealed class TemplateCatalogOptionsSetup(ICliConfigurationProvider configurationProvider)
    : IConfigureOptions<TemplateCatalogOptions>
{
    private const string SourceEnvironmentVariable = "FUNC_CLI_TEMPLATES_SOURCE";
    private const string SourceConfigurationKey = "TEMPLATES_SOURCE";

    private readonly ICliConfigurationProvider _configurationProvider = configurationProvider
        ?? throw new ArgumentNullException(nameof(configurationProvider));

    public void Configure(TemplateCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Source = _configurationProvider.GetEnvironmentConfiguration(SourceEnvironmentVariable)[SourceConfigurationKey];
    }
}
