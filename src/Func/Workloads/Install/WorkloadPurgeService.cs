// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Packaging;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class WorkloadPurgeService(IWorkloadStore store, IWorkloadPaths paths, IWorkloadRegistryLock registryLock,
    WorkloadUsageLock usageLock, WorkloadDirectoryReplacer replacer) : IWorkloadPurgeService
{
    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadRegistryLock _registryLock = registryLock ?? throw new ArgumentNullException(nameof(registryLock));
    private readonly WorkloadUsageLock _usageLock = usageLock ?? throw new ArgumentNullException(nameof(usageLock));
    private readonly WorkloadDirectoryReplacer _replacer = replacer ?? throw new ArgumentNullException(nameof(replacer));

    public async Task<WorkloadPurgeStatus> PurgeAsync(Func<CancellationToken, Task<bool>> confirm,
        Action<string, string, Exception?> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(report);

        if (!await _registryLock.RunAsync(async () =>
            (await _store.GetWorkloadsAsync(cancellationToken)).Count > 0 || _replacer.GetPendingPurges().Count > 0, cancellationToken))
        {
            return WorkloadPurgeStatus.Empty;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable admission = _usageLock.Acquire(exclusive: true);
        return await _registryLock.RunAsync(async () =>
        {
            IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(cancellationToken);
            IReadOnlyList<(string InstallPath, string RetiredPath)> pending = _replacer.GetPendingPurges();
            if (entries.Count == 0 && pending.Count == 0)
            {
                return WorkloadPurgeStatus.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!await confirm(cancellationToken))
            {
                return WorkloadPurgeStatus.Declined;
            }

            return await PurgeTargetsAsync(entries, pending, report, cancellationToken);
        }, cancellationToken);
    }

    private async Task<WorkloadPurgeStatus> PurgeTargetsAsync(IReadOnlyList<WorkloadEntry> entries,
        IReadOnlyList<(string InstallPath, string RetiredPath)> pending, Action<string, string, Exception?> report,
        CancellationToken cancellationToken)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, WorkloadEntry> installed = [with(pathComparer)];
        ILookup<string, string> retired = pending.ToLookup(item => item.InstallPath, item => item.RetiredPath, pathComparer);
        bool failed = false;
        foreach (WorkloadEntry entry in entries)
        {
            if (!PackageIdValidator.IsValidPackageId(entry.PackageId) || !NuGetVersion.TryParse(entry.PackageVersion, out _))
            {
                failed = true;
                report(entry.PackageId, entry.PackageVersion, new IOException("The registry entry does not identify a valid workload version."));
                continue;
            }

            string installPath = _paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion);
            if (!installed.TryAdd(installPath, entry))
            {
                throw new IOException($"More than one registry entry points at '{installPath}'.");
            }
        }

        foreach (string installPath in installed.Keys.Union(retired.Select(group => group.Key), pathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string packageDirectory = Path.GetDirectoryName(installPath)!;
            installed.TryGetValue(installPath, out WorkloadEntry? entry);
            string packageId = entry?.PackageId ?? Path.GetFileName(packageDirectory);
            string version = entry?.PackageVersion ?? Path.GetFileName(installPath);
            List<Exception> failures = [];

            try
            {
                if (entry is not null)
                {
                    _replacer.RecoverPurgeTarget(installPath);
                    string? newlyRetired = _replacer.RetireForPurge(installPath);
                    if (!await _store.RemoveWorkloadAsync(packageId, version, cancellationToken))
                    {
                        throw new IOException($"The registry entry for '{packageId}' version '{version}' changed during purge.");
                    }

                    if (newlyRetired is not null)
                    {
                        TryComplete(newlyRetired, failures);
                    }
                }

                foreach (string retiredPath in retired[installPath])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TryComplete(retiredPath, failures);
                }
            }
            catch (IOException ex)
            {
                failures.Add(ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                failures.Add(ex);
            }

            failed |= failures.Count > 0;
            report(packageId, version, failures.Count switch
            {
                0 => null,
                1 => failures[0],
                _ => new AggregateException(failures),
            });
        }

        return failed ? WorkloadPurgeStatus.Incomplete : WorkloadPurgeStatus.Complete;
    }

    private void TryComplete(string retiredPath, List<Exception> failures)
    {
        try
        {
            _replacer.CompletePurge(retiredPath);
        }
        catch (IOException ex)
        {
            failures.Add(ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            failures.Add(ex);
        }
    }
}
