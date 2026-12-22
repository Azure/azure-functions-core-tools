// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Restricts version resolution to a release channel for packages that publish several channels under one package ID.
/// </summary>
internal interface IWorkloadVersionChannelPolicy
{
    /// <summary>
    /// Returns a predicate that accepts only versions on the channel to resolve, or <see langword="null"/> when
    /// <paramref name="packageId"/> has no channels.
    /// </summary>
    /// <param name="packageId">The workload package ID being resolved.</param>
    /// <param name="currentVersion">The installed version being updated, or <see langword="null"/> for a fresh install.</param>
    /// <param name="includePrerelease">Whether prerelease builds are allowed.</param>
    public Func<NuGetVersion, bool>? GetChannelFilter(string packageId, NuGetVersion? currentVersion, bool includePrerelease);
}
