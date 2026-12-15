// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

internal interface IWorkloadPackageInspector
{
    /// <summary>
    /// Reads a package's identity, contract version and manifest. Checks the contract version before reading
    /// <c>workload.json</c>.
    /// </summary>
    /// <exception cref="Compatibility.IncompatibleWorkloadException">This CLI can't use the package's contract version.</exception>
    /// <exception cref="Discovery.InvalidWorkloadException">The package or its manifest is invalid.</exception>
    public Task<InspectedWorkloadPackage> InspectAsync(string path, CancellationToken cancellationToken = default);

    public bool MatchesIdentity(string path, string packageId, string version);

    public void ValidateIdentity(WorkloadPackageIdentity identity, string expectedPackageId, string expectedVersion);
}
