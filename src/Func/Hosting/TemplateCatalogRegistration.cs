// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.TemplateEngine.Abstractions.Installer;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Registers template acquisition and lifecycle services using the shared NuGet source client factory.
/// </summary>
internal static class TemplateCatalogRegistration
{
    public static IServiceCollection AddTemplateCatalog(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<TemplateCatalogOptions>();
        services.AddSingleton<IConfigureOptions<TemplateCatalogOptions>, TemplateCatalogOptionsSetup>();
        services.AddSingleton<TemplateCatalog>();
        services.AddOptions<TemplateSearchOptions>();
        services.AddSingleton<IConfigureOptions<TemplateSearchOptions>, TemplateSearchOptionsSetup>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(TemplateSearchCatalog.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                // Refresh connections even though the singleton client keeps its handler.
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
            .AddAsKeyed(ServiceLifetime.Singleton);
        services.AddSingleton<ITemplateSearchCache, FileTemplateSearchCache>();
        services.AddSingleton<ITemplateSearchCatalog, TemplateSearchCatalog>();
        services.AddSingleton<TemplateSearch>();
        services.AddSingleton<TemplatePackageVerifier>();
        services.AddTemplateComponent<IInstallerFactory, TemplateNuGetInstallerFactory>();
        return services;
    }
}
