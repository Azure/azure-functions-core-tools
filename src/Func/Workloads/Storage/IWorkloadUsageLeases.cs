// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Marks workload install directories this process uses, so registry changes in any CLI process keep them in place.
/// </summary>
internal interface IWorkloadUsageLeases
{
    /// <summary>
    /// Leases <paramref name="installDirectory"/> for the rest of the process.
    /// </summary>
    /// <returns>
    /// <c>false</c> when the directory no longer exists, for example because another process replaced the install after this
    /// process read the registry. The caller should re-read the registry. An install without a lease file, such as one from
    /// an older CLI, is used without a lease.
    /// </returns>
    /// <exception cref="WorkloadBusyException">Another process kept the lease file locked while retiring the directory.</exception>
    public Task<bool> AcquireAsync(string installDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves <paramref name="installDirectory"/> to <paramref name="destination"/> unless another process leases it. Call
    /// only while holding <see cref="IWorkloadRegistryLock"/>.
    /// </summary>
    /// <remarks>
    /// Releases this process's own lease on the directory first: the process changing a workload no longer uses the version
    /// it replaces.
    /// </remarks>
    /// <returns><c>true</c> when <paramref name="installDirectory"/> no longer exists.</returns>
    public bool TryRetire(string installDirectory, string destination);

    /// <summary>
    /// Creates the lease file for <paramref name="installDirectory"/> so processes can lease it. Call only while holding
    /// <see cref="IWorkloadRegistryLock"/>.
    /// </summary>
    public void EnableLeases(string installDirectory);

    /// <summary>
    /// Deletes lease files in <paramref name="packageDirectory"/> for unique install directories that no longer exist.
    /// </summary>
    /// <remarks>
    /// Lease files for version directories are kept, because the name can be reused and a reader may still hold the file.
    /// </remarks>
    public void DeleteStaleLeases(string packageDirectory);
}
