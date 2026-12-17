// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

internal interface IWorkloadPurgeService
{
    /// <summary>
    /// Requests consent for a nonempty inventory before taking any lock, then purges registered and previously
    /// retired payloads present once admitted, and reports each physical package version's result.
    /// </summary>
    /// <exception cref="WorkloadBusyException">A workload reader or writer prevents admission.</exception>
    /// <exception cref="IOException">The inventory or coordination files could not be accessed safely.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to inventory or coordination files was denied.</exception>
    public Task<WorkloadPurgeStatus> PurgeAsync(Func<CancellationToken, Task<bool>> confirm,
        Action<string, string, Exception?> report, CancellationToken cancellationToken);
}

internal enum WorkloadPurgeStatus
{
    Empty,
    Declined,
    Complete,
    Incomplete,
}
