// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Workload contract versions. A workload declares its contract as the version of its <c>FuncCliWorkload</c> or
/// <c>FuncCliWorkloadRidPackage</c> package type, which the Workload SDK writes; the CLI accepts only the versions it lists.
/// </summary>
/// <remarks>
/// Contract 1.0 is frozen at GA. A breaking change becomes a new major version, which a later CLI adds here, possibly
/// beside 1.0. Removing a version is itself a breaking change. Additive changes use a capability in
/// <see cref="CliCapabilities"/>.
/// </remarks>
internal static class WorkloadContract
{
    /// <summary>
    /// Contract versions this CLI build supports, matched exactly (1.0 and 1.0.0 are the same version).
    /// </summary>
    public static IReadOnlyCollection<Version> Supported { get; } = [new Version(1, 0)];

    /// <summary>
    /// Version NuGet reports for a package type that has no version: 0.0, the same as <c>PackageType.EmptyVersion</c>.
    /// </summary>
    public static Version Undeclared { get; } = new(0, 0);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="version"/> declares a contract; a package type without a version
    /// reads as <see cref="Undeclared"/>.
    /// </summary>
    public static bool IsDeclared(Version? version) => version is not null && Normalize(version) != Normalize(Undeclared);

    /// <summary>
    /// Treats missing build and revision parts as zero so 1.0, 1.0.0 and 1.0.0.0 compare equal.
    /// </summary>
    public static Version Normalize(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
    }
}
