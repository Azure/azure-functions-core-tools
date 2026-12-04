// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Serializes changes to one workload package's install directories across CLI processes.
/// </summary>
internal interface IWorkloadPackageLock
{
    /// <summary>
    /// Waits for exclusive access to <paramref name="packageDirectory"/>. Dispose the result to release it.
    /// </summary>
    /// <exception cref="WorkloadBusyException">Another process held the lock longer than the CLI waits.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled while waiting.</exception>
    public Task<IDisposable> AcquireAsync(string packageDirectory, CancellationToken cancellationToken = default);
}
