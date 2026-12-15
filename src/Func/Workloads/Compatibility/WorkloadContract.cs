// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Workload contract versions. A workload declares its contract as the version of its <c>FuncCliWorkload</c> or
/// <c>FuncCliWorkloadRidPackage</c> package type, which the Workload SDK writes; the CLI accepts every version from
/// <see cref="Minimum"/> to <see cref="Maximum"/>, inclusive.
/// </summary>
/// <remarks>
/// Contract 1.0 is frozen at GA. An additive change raises <see cref="Maximum"/> (for example to 1.1); a breaking change raises
/// <see cref="Minimum"/> or moves to 2.0, and raising the minimum is itself a breaking change for users. A CLI that accepts a new
/// maximum ships before the workloads that need it.
/// </remarks>
internal static class WorkloadContract
{
    /// <summary>
    /// Oldest contract version this CLI accepts. 0.0 accepts packages with no contract version, such as the RC1 and RC2 stacks.
    /// </summary>
    public static Version Minimum { get; } = new(0, 0);

    /// <summary>
    /// Newest contract version this CLI accepts: the version the Workload SDK writes.
    /// </summary>
    public static Version Maximum { get; } = new(1, 0);

    /// <summary>
    /// Version NuGet reports for a package type that has no version: 0.0, the same as <c>PackageType.EmptyVersion</c>.
    /// </summary>
    public static Version Undeclared { get; } = new(0, 0);

    /// <summary>
    /// Treats missing build and revision parts as zero so 1.0, 1.0.0 and 1.0.0.0 compare equal.
    /// </summary>
    public static Version Normalize(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
    }
}
