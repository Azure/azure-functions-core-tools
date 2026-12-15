// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Decides whether this CLI can use a package from its contract version (<see cref="WorkloadMetadata.ContractVersion"/>, read
/// from the package's <c>.nuspec</c>). Reads metadata only; never loads workload code.
/// </summary>
internal sealed class WorkloadCompatibilityChecker
{
    private readonly ICliVersionProvider _cliVersion;
    private readonly HashSet<Version> _contracts;
    private readonly Version _newestContract;

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion)
        : this(cliVersion, WorkloadContract.Supported)
    {
    }

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion, IEnumerable<Version> supportedContracts)
    {
        _cliVersion = cliVersion ?? throw new ArgumentNullException(nameof(cliVersion));
        ArgumentNullException.ThrowIfNull(supportedContracts);
        _contracts = [.. supportedContracts.Select(WorkloadContract.Normalize)];
        if (_contracts.Count == 0)
        {
            throw new ArgumentException("At least one contract version must be supported.", nameof(supportedContracts));
        }

        _newestContract = _contracts.Max()!;
    }

    /// <summary>
    /// Version of the running CLI, as shown to users.
    /// </summary>
    public string CliVersion => _cliVersion.Version;

    /// <summary>
    /// Returns why this CLI cannot use the package, or <see langword="null"/> when it can.
    /// A declared contract version must be listed, for every kind. A package without one is a preview package when the CLI
    /// would load its code (<c>kind: workload</c>); other kinds keep loading without one.
    /// </summary>
    public WorkloadIncompatibility? GetIncompatibility(WorkloadMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (!WorkloadContract.IsDeclared(metadata.ContractVersion))
        {
            if (metadata.Kind == WorkloadKind.Workload)
            {
                return new(WorkloadIncompatibilityKind.NeedsNewerWorkload, WorkloadCompatibilityMessages.PreviewReason);
            }
        }
        else
        {
            Version contract = WorkloadContract.Normalize(metadata.ContractVersion!);
            if (!_contracts.Contains(contract))
            {
                return contract > _newestContract
                    ? new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason)
                    : new(WorkloadIncompatibilityKind.NeedsNewerWorkload, WorkloadCompatibilityMessages.OlderContractReason);
            }
        }

        return null;
    }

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
    /// <exception cref="IncompatibleWorkloadException">The package needs a newer CLI, or the CLI would load its code and it has no
    /// supported contract version.</exception>
    public void EnsureCompatible(string packageId, string packageVersion, string? displayName, WorkloadMetadata metadata)
    {
        if (GetIncompatibility(metadata) is { } incompatibility)
        {
            throw new IncompatibleWorkloadException(packageId, packageVersion, displayName, incompatibility);
        }
    }
}
