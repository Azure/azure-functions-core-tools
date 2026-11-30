// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Azure.Functions.Cli.Workloads.Host;

/// <summary>
/// Reads the server's bound addresses for local URL reporting.
/// </summary>
internal sealed class BoundHostAddressReader(IServer server)
{
    private readonly IServer _server = server ?? throw new ArgumentNullException(nameof(server));

    internal IReadOnlyList<string> ReadListeningUrls()
    {
        ICollection<string>? addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is null)
        {
            return [];
        }

        var result = new List<string>(addresses.Count);
        foreach (string address in addresses)
        {
            var boundUri = new Uri(address);
            if (boundUri.Port == 0)
            {
                continue;
            }

            string hostName = boundUri.DnsSafeHost.Replace("%25", "%", StringComparison.OrdinalIgnoreCase);
            if (boundUri.HostNameType == UriHostNameType.IPv6
                && IPAddress.TryParse(hostName, out IPAddress? ipAddress)
                && ipAddress.ScopeId != 0)
            {
                string host = ipAddress.ToString().Replace("%", "%25", StringComparison.Ordinal);
                result.Add($"{boundUri.Scheme}://[{host}]:{boundUri.Port}{boundUri.PathAndQuery}");
            }
            else
            {
                result.Add(boundUri.ToString());
            }
        }

        return result;
    }
}
