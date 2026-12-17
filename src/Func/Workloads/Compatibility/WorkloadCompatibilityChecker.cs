// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Decides whether this CLI can use a package from its contract version (<see cref="WorkloadMetadata.ContractVersion"/>, read
/// from the package's <c>.nuspec</c>), and a workload from the contract in its assembly. Reads metadata only; never loads
/// workload code.
/// </summary>
internal sealed class WorkloadCompatibilityChecker
{
    private readonly ICliVersionProvider _cliVersion;
    private readonly Version _minimumContract;
    private readonly Version _maximumContract;

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion)
        : this(cliVersion, WorkloadContract.Minimum, WorkloadContract.Maximum)
    {
    }

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion, Version minimumContract, Version maximumContract)
    {
        _cliVersion = cliVersion ?? throw new ArgumentNullException(nameof(cliVersion));
        _minimumContract = WorkloadContract.Normalize(minimumContract);
        _maximumContract = WorkloadContract.Normalize(maximumContract);
        if (_minimumContract > _maximumContract)
        {
            throw new ArgumentException("The minimum contract version must not be above the maximum.", nameof(minimumContract));
        }
    }

    /// <summary>
    /// Version of the running CLI, as shown to users.
    /// </summary>
    public string CliVersion => _cliVersion.Version;

    /// <summary>
    /// Full version of the running CLI, build metadata included, as recorded by <see cref="IWorkloadCheckMarker"/>.
    /// </summary>
    public string CliInformationalVersion => _cliVersion.InformationalVersion;

    /// <summary>
    /// Returns why this CLI cannot use the package, or <see langword="null"/> when it can. The contract version must be in the
    /// accepted range for every kind; a package without one reads as 0.0.
    /// </summary>
    public WorkloadIncompatibility? GetIncompatibility(WorkloadMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return GetIncompatibility(metadata.ContractVersion);
    }

    /// <summary>
    /// Returns why this CLI cannot use a package with <paramref name="contractVersion"/>, or <see langword="null"/> when it can.
    /// Needs only the <c>.nuspec</c>, so callers can decide before reading <c>workload.json</c>.
    /// </summary>
    /// <param name="contractVersion">Contract version from the package's <c>.nuspec</c>; <see langword="null"/> reads as 0.0.</param>
    public WorkloadIncompatibility? GetIncompatibility(Version? contractVersion)
    {
        Version contract = WorkloadContract.Normalize(contractVersion ?? WorkloadContract.Undeclared);
        if (contract > _maximumContract)
        {
            return new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason);
        }

        return contract < _minimumContract
            ? new(WorkloadIncompatibilityKind.NeedsNewerWorkload, WorkloadCompatibilityMessages.OlderContractReason)
            : null;
    }

    /// <summary>
    /// Returns why this CLI can't run a workload whose assembly declares <paramref name="assemblyContract"/> (read with
    /// <see cref="WorkloadAssemblyContract"/>), or <see langword="null"/> when it can. An assembly without one, or with a 0.x one
    /// the Workload SDK never writes, was built before the SDK wrote it, so it needs a newer version of the workload.
    /// </summary>
    public WorkloadIncompatibility? GetAssemblyIncompatibility(Version? assemblyContract)
        => assemblyContract is null || assemblyContract.Major < 1
            ? new(WorkloadIncompatibilityKind.NeedsNewerWorkload, WorkloadCompatibilityMessages.OlderContractReason)
            : GetIncompatibility(assemblyContract);

    /// <summary>
    /// Returns why this CLI cannot use the package, or <see langword="null"/> when it can.
    /// </summary>
    public string? GetIncompatibilityReason(WorkloadMetadata metadata) => GetIncompatibility(metadata)?.Reason;

    /// <summary>
    /// Throws when this CLI cannot use the package.
    /// </summary>
    /// <param name="packageId">Package id.</param>
    /// <param name="packageVersion">Package version.</param>
    /// <param name="displayName">Name shown to users; the package id when empty.</param>
    /// <param name="metadata">Package manifest with its contract version.</param>
    /// <exception cref="IncompatibleWorkloadException">The package's contract version is outside the range this CLI accepts.</exception>
    public void EnsureCompatible(string packageId, string packageVersion, string? displayName, WorkloadMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        EnsureCompatible(packageId, packageVersion, displayName, metadata.ContractVersion);
    }

    /// <summary>
    /// Throws when this CLI cannot use a package with <paramref name="contractVersion"/>.
    /// </summary>
    /// <exception cref="IncompatibleWorkloadException">The contract version is outside the range this CLI accepts.</exception>
    public void EnsureCompatible(string packageId, string packageVersion, string? displayName, Version? contractVersion)
    {
        if (GetIncompatibility(contractVersion) is { } incompatibility)
        {
            throw new IncompatibleWorkloadException(packageId, packageVersion, displayName, incompatibility);
        }
    }
}
