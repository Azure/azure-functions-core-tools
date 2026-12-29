// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Serializes changes to the workload registry and install directories across CLI processes.
/// </summary>
internal interface IWorkloadRegistryLock
{
    /// <summary>
    /// Runs <paramref name="action"/> while holding the lock. Calls nested inside <paramref name="action"/> reuse the
    /// held lock instead of waiting for it.
    /// </summary>
    /// <exception cref="WorkloadBusyException">Another process held the lock longer than the CLI waits.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled while waiting.</exception>
    public Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default);
}
