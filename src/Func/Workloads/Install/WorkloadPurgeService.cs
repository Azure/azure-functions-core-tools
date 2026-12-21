// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Packaging;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class WorkloadPurgeService(IWorkloadStore store, IWorkloadPaths paths, IWorkloadRegistryLock registryLock,
    WorkloadUsageLock usageLock, WorkloadDirectoryReplacer replacer) : IWorkloadPurgeService
{
    private static readonly StringComparer _pathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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

        // Ask before admission so an unanswered prompt never blocks other CLI processes. The prompt covers every
        // installed workload rather than a listed inventory, so the locked pass purges whatever is present then.
        cancellationToken.ThrowIfCancellationRequested();
        if ((await _store.GetWorkloadsAsync(cancellationToken)).Count == 0)
        {
            bool discoveryFailed = false;
            if (_replacer.GetPendingPurges((_, _) => discoveryFailed = true).Count == 0
                && _replacer.GetPurgeLeftovers((_, _) => discoveryFailed = true).Count == 0 && !discoveryFailed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return WorkloadPurgeStatus.Empty;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!await confirm(cancellationToken))
        {
            return WorkloadPurgeStatus.Declined;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable admission = _usageLock.Acquire(exclusive: true);
        return await _registryLock.RunAsync(async () =>
        {
            IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(cancellationToken);
            Dictionary<string, Exception> discoveryFailures = [with(_pathComparer)];
            IReadOnlyList<(string InstallPath, string RetiredPath)> pending = _replacer.GetPendingPurges(discoveryFailures.Add);
            IReadOnlyList<string> leftovers = _replacer.GetPurgeLeftovers((path, failure) => discoveryFailures.TryAdd(path, failure));
            if (entries.Count == 0 && pending.Count == 0 && leftovers.Count == 0 && discoveryFailures.Count == 0)
            {
                return WorkloadPurgeStatus.Empty;
            }

            foreach ((string path, Exception failure) in discoveryFailures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                report(Path.GetFileName(path), string.Empty, failure);
            }

            bool leftoversFailed = DeleteLeftovers(leftovers, discoveryFailures, report, cancellationToken);
            WorkloadPurgeStatus status = await PurgeTargetsAsync(entries, pending, discoveryFailures, report, cancellationToken);
            return leftoversFailed ? WorkloadPurgeStatus.Incomplete : status;
        }, cancellationToken);
    }

    // Exclusive admission keeps active sessions from reading these payloads, and generated names prove CLI ownership.
    private bool DeleteLeftovers(IReadOnlyList<string> leftovers, IReadOnlyDictionary<string, Exception> discoveryFailures,
        Action<string, string, Exception?> report, CancellationToken cancellationToken)
    {
        bool failed = false;
        foreach (string leftover in leftovers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string packageDirectory = Path.GetDirectoryName(leftover)!;
            if (discoveryFailures.ContainsKey(packageDirectory))
            {
                continue;
            }

            try
            {
                _replacer.DeleteLeftover(leftover);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed = true;
                report(Path.GetFileName(packageDirectory), string.Empty,
                    new IOException($"Could not delete the leftover directory '{leftover}': {ex.Message}", ex));
            }
        }

        return failed;
    }

    private async Task<WorkloadPurgeStatus> PurgeTargetsAsync(IReadOnlyList<WorkloadEntry> entries,
        IReadOnlyList<(string InstallPath, string RetiredPath)> pending, IReadOnlyDictionary<string, Exception> discoveryFailures,
        Action<string, string, Exception?> report,
        CancellationToken cancellationToken)
    {
        Dictionary<string, WorkloadEntry> installed = [with(_pathComparer)];
        HashSet<string> ambiguous = [with(_pathComparer)];
        ILookup<string, string> retired = pending.ToLookup(item => item.InstallPath, item => item.RetiredPath, _pathComparer);
        bool failed = discoveryFailures.Count > 0;
        foreach (WorkloadEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.PackageId) || !PackageIdValidator.IsValidPackageId(entry.PackageId)
                || string.IsNullOrEmpty(entry.PackageVersion) || !NuGetVersion.TryParse(entry.PackageVersion, out _))
            {
                failed = true;
                report(entry.PackageId ?? "(unknown)", entry.PackageVersion ?? string.Empty,
                    new IOException("The registry entry does not identify a valid workload version."));
                continue;
            }

            string installPath = _paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion);
            if (!installed.TryAdd(installPath, entry) && ambiguous.Add(installPath))
            {
                failed = true;
                report(entry.PackageId, entry.PackageVersion, new IOException($"More than one registry entry points at '{installPath}'."));
            }
        }

        foreach (string installPath in installed.Keys.Union(retired.Select(group => group.Key), _pathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string packageDirectory = Path.GetDirectoryName(installPath)!;
            if (discoveryFailures.ContainsKey(packageDirectory) || ambiguous.Contains(installPath))
            {
                continue;
            }

            installed.TryGetValue(installPath, out WorkloadEntry? entry);
            string packageId = entry?.PackageId ?? Path.GetFileName(packageDirectory);
            string version = entry?.PackageVersion ?? Path.GetFileName(installPath);
            List<Exception> failures = [];

            try
            {
                string? previousRetirement = null;
                if (entry is not null)
                {
                    previousRetirement = _replacer.GetLivePurgeRetirement(installPath);
                    if (previousRetirement is not null)
                    {
                        _replacer.RestoreLivePurgeRetirement(installPath, previousRetirement);
                    }

                    string? obsolete = _replacer.RecoverPurgeTarget(installPath);
                    string? newlyRetired = _replacer.RetireForPurge(installPath);
                    try
                    {
                        if (!await _store.RemoveWorkloadAsync(packageId, version, cancellationToken))
                        {
                            throw new IOException($"The registry entry for '{packageId}' version '{version}' changed during purge.");
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
                    {
                        if (newlyRetired is not null)
                        {
                            try
                            {
                                _replacer.RestoreLivePurgeRetirement(installPath, newlyRetired);
                            }
                            catch (Exception restoreFailure) when (restoreFailure is IOException or UnauthorizedAccessException)
                            {
                                var incomplete = new IOException($"Could not restore the registered payload at '{installPath}'.", restoreFailure);
                                if (ex is OperationCanceledException)
                                {
                                    report(packageId, version, incomplete);
                                }
                                else
                                {
                                    failures.Add(incomplete);
                                }
                            }
                        }

                        throw;
                    }

                    if (newlyRetired is not null)
                    {
                        TryComplete(newlyRetired, failures);
                    }

                    if (obsolete is not null)
                    {
                        TryComplete(obsolete, failures);
                    }
                }

                foreach (string retiredPath in retired[installPath])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_pathComparer.Equals(retiredPath, previousRetirement))
                    {
                        TryComplete(retiredPath, failures);
                    }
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
