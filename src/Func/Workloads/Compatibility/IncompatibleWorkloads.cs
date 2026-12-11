// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Installed workload versions that startup did not activate because this CLI can't use them.
/// </summary>
internal sealed class IncompatibleWorkloads(IReadOnlyList<IncompatibleWorkload> workloads)
{
    public static IncompatibleWorkloads None { get; } = new([]);

    public IReadOnlyList<IncompatibleWorkload> Workloads { get; } = workloads ?? throw new ArgumentNullException(nameof(workloads));

    /// <summary>
    /// Returns the skip reason for an installed physical package version, or <see langword="null"/> if it wasn't skipped.
    /// </summary>
    public string? FindReason(string packageId, string packageVersion)
        => Workloads.FirstOrDefault(w => string.Equals(w.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.PackageVersion, packageVersion, StringComparison.Ordinal))?.Reason;
}

/// <summary>
/// One installed package version that was skipped, with the user-facing reason.
/// </summary>
internal sealed record IncompatibleWorkload(string PackageId, string PackageVersion, string Reason);
