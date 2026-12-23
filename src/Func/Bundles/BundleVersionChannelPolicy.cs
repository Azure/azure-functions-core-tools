// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads.Install;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Bundles;

/// <summary>
/// Keeps the extension bundles workload on one bundle channel: fresh installs use stable and updates stay on the
/// installed version's channel.
/// </summary>
/// <remarks>
/// Stable, preview and experimental bundles share one package ID, so plain SemVer ordering would move a stable
/// install onto a different bundle the project's host.json doesn't reference.
/// </remarks>
internal sealed class BundleVersionChannelPolicy : IWorkloadVersionChannelPolicy
{
    public Func<NuGetVersion, bool>? GetChannelFilter(string packageId, NuGetVersion? currentVersion, bool includePrerelease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        if (!string.Equals(packageId, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        BundleChannel channel = currentVersion is null ? BundleChannel.Stable : BundleHelpers.GetBundleChannel(currentVersion);
        return version => BundleHelpers.MatchesChannel(version, channel, includePrerelease);
    }
}
