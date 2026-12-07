// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Bundles;

/// <summary>
/// Adapter over <see cref="IWorkloadStore"/> that surfaces only the installed bundle workload rows.
/// </summary>
/// <remarks>
/// Leases each returned install directory, so another CLI process can't retire a bundle this process passes to the host.
/// Rows come from a registry read taken after leasing, because another process can replace a bundle and reuse its
/// directory before the lease is taken.
/// </remarks>
internal sealed class InstalledBundleWorkloads(IWorkloadStore store, IWorkloadUsageLeases usageLeases) : IInstalledBundleWorkloads
{
    private const int MaxAttempts = 3;

    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IWorkloadUsageLeases _usageLeases = usageLeases ?? throw new ArgumentNullException(nameof(usageLeases));

    public async Task<IReadOnlyList<InstalledBundleWorkload>> ListInstalledAsync(CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            HashSet<string> leased = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (WorkloadEntry entry in Bundles(await _store.GetWorkloadsAsync(cancellationToken)))
            {
                if (!string.IsNullOrWhiteSpace(entry.PackageRoot) && await TryLeaseAsync(entry.PackageRoot, cancellationToken))
                {
                    leased.Add(Path.GetFullPath(entry.PackageRoot));
                }
            }

            WorkloadEntry[] confirmed = Bundles(await _store.GetWorkloadsAsync(cancellationToken));
            InstalledBundleWorkload[] result = [.. confirmed
                .Where(entry => string.IsNullOrWhiteSpace(entry.PackageRoot) || leased.Contains(Path.GetFullPath(entry.PackageRoot)))
                .Select(entry => new InstalledBundleWorkload(entry.PackageVersion, entry.PackageRoot))];

            // A directory still missing or unleased after re-reading is a broken install or one still being replaced, so
            // it is skipped rather than passed to the host unprotected.
            if (result.Length == confirmed.Length || attempt == MaxAttempts)
            {
                return result;
            }
        }
    }

    private static WorkloadEntry[] Bundles(IReadOnlyList<WorkloadEntry> entries)
        => [.. entries.Where(entry => entry.Kind == WorkloadKind.Content
            && string.Equals(entry.PackageId, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase))];

    // A directory another process is retiring is treated like a replaced one, so the registry is read again.
    private async Task<bool> TryLeaseAsync(string installDirectory, CancellationToken cancellationToken)
    {
        try
        {
            return await _usageLeases.AcquireAsync(installDirectory, cancellationToken);
        }
        catch (WorkloadBusyException)
        {
            return false;
        }
    }
}