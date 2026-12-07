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
            List<InstalledBundleWorkload> result = [];
            bool allLeased = true;
            foreach (WorkloadEntry entry in await _store.GetWorkloadsAsync(cancellationToken))
            {
                if (entry.Kind != WorkloadKind.Content
                    || !string.Equals(entry.PackageId, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(entry.PackageRoot) && !await TryLeaseAsync(entry.PackageRoot, cancellationToken))
                {
                    allLeased = false;
                    continue;
                }

                result.Add(new InstalledBundleWorkload(entry.PackageVersion, entry.PackageRoot));
            }

            // A directory missing after re-reading is a broken install rather than a replacement, so it is skipped.
            if (allLeased || attempt == MaxAttempts)
            {
                return result;
            }
        }
    }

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