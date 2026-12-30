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
    /// <remarks>
    /// Shared admission proceeds without a lease when the lease file is absent and the home cannot be written. Such a
    /// home predates the lease, and this process cannot purge it; purge still excludes every reader that holds a lease.
    /// </remarks>
    /// <exception cref="WorkloadBusyException">An incompatible invocation already holds the lock.</exception>
    /// <exception cref="IOException">The lease could not be opened, or exclusive admission could not create it.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the lease was denied, or exclusive admission could not create it.</exception>
    public IDisposable Acquire(bool exclusive)
    {
        string lockPath = _paths.WorkloadRegistryPath + ".usage";
        try
        {
            Directory.CreateDirectory(_paths.Home);

            // Never unlink the file: Unix would allow a second lock on a different inode at the same path.
            return new FileStream(lockPath, FileMode.OpenOrCreate,
                exclusive ? FileAccess.ReadWrite : FileAccess.Read,
                exclusive ? FileShare.None : FileShare.Read);
        }
        catch (IOException ex) when (FileContention.IsHeldByAnotherHandle(ex))
        {
            throw new WorkloadBusyException(exclusive
                ? $"Close other Azure Functions CLI sessions and processes using installed workloads, then retry '{Common.Constants.CliName} workload uninstall --all'."
                : "Another Azure Functions CLI process is purging workloads. Wait for it to finish, then retry.", ex);
        }
        catch (Exception ex) when (!exclusive && ex is IOException or UnauthorizedAccessException && !File.Exists(lockPath))
        {
            return Unleased.Instance;
        }
    }

    private sealed class Unleased : IDisposable
    {
        public static readonly Unleased Instance = new();

        public void Dispose()
        {
        }
    }
}
