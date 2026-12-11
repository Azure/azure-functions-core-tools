// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Thrown when a workload package declares a CLI version or capability this CLI does not meet.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidWorkloadException"/> so commands that already present invalid packages as user errors
/// report it the same way; the installer catches it specifically to try an older version.
/// </remarks>
internal sealed class IncompatibleWorkloadException(string packageId, string packageVersion, string reason)
    : InvalidWorkloadException(WorkloadCompatibilityMessages.Incompatible(packageId, packageVersion, reason))
{
    public string PackageId { get; } = packageId;

    public string PackageVersion { get; } = packageVersion;

    public string Reason { get; } = reason;
}
