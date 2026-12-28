// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed record HostHttpsOptions(IPEndPoint EndPoint, string CertificatePath, string? PasswordFilePath)
{
    internal bool IsLoopback => IPAddress.IsLoopback(EndPoint.Address.IsIPv4MappedToIPv6 ? EndPoint.Address.MapToIPv4() : EndPoint.Address);

    internal void Configure(IWebHostBuilder builder, HostHttpsCertificate certificate)
    {
        builder
            .UseSetting(WebHostDefaults.PreferHostingUrlsKey, "false")
            .ConfigureKestrel((context, options) =>
            {
                // Preserve TLS policy but don't let configuration add or replace the explicit listener at runtime.
                IConfigurationRoot configuration = new ConfigurationBuilder()
                    .AddInMemoryCollection(context.Configuration.GetSection("Kestrel").AsEnumerable(makePathsRelative: true))
                    .Build();
                if (configuration.GetSection("Endpoints").Exists())
                {
                    throw new HostHttpsException("--https cannot be combined with Kestrel:Endpoints settings. "
                        + "Remove the named endpoints and move any required TLS settings to Kestrel:EndpointDefaults.");
                }

                options.Configure(configuration, reloadOnChange: false);
                options.Listen(EndPoint, listener => listener.UseHttps(https =>
                {
                    https.ServerCertificate = certificate.Leaf;
                    https.ServerCertificateChain = certificate.Chain;
                }));
            });
    }
}
