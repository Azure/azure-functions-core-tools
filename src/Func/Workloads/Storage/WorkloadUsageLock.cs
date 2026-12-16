// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Gives normal CLI invocations shared admission before workload activation and purge exclusive admission.
/// </summary>
internal sealed class WorkloadUsageLock(IWorkloadPaths paths)
{
    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    /// <summary>
    /// Acquires admission until the returned handle is disposed.
    /// </summary>
    /// <exception cref="WorkloadBusyException">An incompatible invocation already holds the lock.</exception>
    public IDisposable Acquire(bool exclusive)
    {
        Directory.CreateDirectory(_paths.Home);
        string lockPath = _paths.WorkloadRegistryPath + ".usage";
        try
        {
            // Never unlink the file: Unix would allow a second lock on a different inode at the same path.
            return new FileStream(lockPath, FileMode.OpenOrCreate,
                exclusive ? FileAccess.ReadWrite : FileAccess.Read,
                exclusive ? FileShare.None : FileShare.Read);
        }
        catch (IOException ex) when (FileContention.IsHeldByAnotherHandle(ex))
        {
            throw new WorkloadBusyException(exclusive
                ? "Close other Azure Functions CLI sessions and processes using installed workloads, then retry 'func workload uninstall --all'."
                : "Another Azure Functions CLI process is purging workloads. Wait for it to finish, then retry.", ex);
        }
    }
}
