// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography.X509Certificates;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class HostHttpsCertificate(X509Certificate2 leaf, X509Certificate2Collection chain) : IDisposable
{
    internal X509Certificate2 Leaf { get; } = leaf ?? throw new ArgumentNullException(nameof(leaf));

    internal X509Certificate2Collection Chain { get; } = chain ?? throw new ArgumentNullException(nameof(chain));

    public void Dispose()
    {
        Leaf.Dispose();
        foreach (X509Certificate2 certificate in Chain)
        {
            certificate.Dispose();
        }
    }
}
