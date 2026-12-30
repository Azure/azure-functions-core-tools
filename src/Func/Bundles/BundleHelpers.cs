// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Bundles;

/// <summary>
/// Helper methods for bundle-related operations.
/// </summary>
internal static class BundleHelpers
{
    public const string StableBundleId = "Microsoft.Azure.Functions.ExtensionBundle";
    public const string PreviewBundleId = "Microsoft.Azure.Functions.ExtensionBundle.Preview";
    public const string ExperimentalBundleId = "Microsoft.Azure.Functions.ExtensionBundle.Experimental";

    public const string StableLabel = "stable";
    public const string PreviewLabel = "preview";
    public const string ExperimentalLabel = "experimental";

    private static readonly Dictionary<string, BundleChannel> _bundleIdToChannelMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [StableBundleId] = BundleChannel.Stable,
            [PreviewBundleId] = BundleChannel.Preview,
            [ExperimentalBundleId] = BundleChannel.Experimental
        };

    private static readonly Dictionary<string, BundleChannel> _releaseToChannelMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [PreviewLabel] = BundleChannel.Preview,
            [ExperimentalLabel] = BundleChannel.Experimental
        };

    /// <summary>
    /// Converts a bundle channel to its display string.
    /// </summary>
    /// <param name="channel">The channel to convert.</param>
    /// <returns>The display string for the channel.</returns>
    public static string ToDisplayString(this BundleChannel channel) =>
        channel switch
        {
            BundleChannel.Unknown => "unknown",
            BundleChannel.Stable => StableLabel,
            BundleChannel.Preview => PreviewLabel,
            BundleChannel.Experimental => ExperimentalLabel,
            _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, null)
        };

    /// <summary>
    /// Filters bundle workload versions to the installed channel, or stable for a fresh install.
    /// Returns <see langword="null"/> for other workloads.
    /// </summary>
    public static Func<NuGetVersion, bool>? GetWorkloadChannelFilter(string packageId, NuGetVersion? currentVersion, bool includePrerelease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        if (!string.Equals(packageId, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        BundleChannel channel = currentVersion is null ? BundleChannel.Stable : GetBundleChannel(currentVersion);
        return version => MatchesChannel(version, channel, includePrerelease);
    }

    /// <summary>
    /// Determines whether <paramref name="version"/> belongs to <paramref name="channel"/>.
    /// Preview and experimental match prerelease versions whose label identifies that channel.
    /// Stable matches released versions, plus prerelease builds of the stable channel
    /// (e.g. <c>4.39.1-ci.1</c>) when <paramref name="includePrerelease"/> is set.
    /// </summary>
    /// <param name="version">The nuget package version.</param>
    /// <param name="channel">The channel to test against.</param>
    /// <param name="includePrerelease">Whether prerelease builds of the stable channel are accepted.</param>
    /// <returns>True when the version belongs to the channel.</returns>
    public static bool MatchesChannel(NuGetVersion version, BundleChannel channel, bool includePrerelease = false)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (channel == BundleChannel.Stable)
        {
            return !version.IsPrerelease || (includePrerelease && GetBundleChannel(version) == BundleChannel.Stable);
        }

        return version.IsPrerelease && GetBundleChannel(version) == channel;
    }

    /// <summary>
    /// Gets the channel label for a given bundle ID.
    /// </summary>
    /// <param name="bundleId">The bundle ID.</param>
    /// <param name="channelLabel">The channel label.</param>
    /// <returns>True if the channel label is found, false otherwise.</returns>
    public static bool TryGetBundleChannel(string bundleId, out BundleChannel channel)
    {
        if (_bundleIdToChannelMap.TryGetValue(bundleId, out channel))
        {
            return true;
        }

        channel = BundleChannel.Unknown;
        return false;
    }

    /// <summary>
    /// Determines the channel of a bundle based on its ID.
    /// </summary>
    /// <param name="bundleId">The bundle ID.</param>
    /// <returns>The channel of the bundle.</returns>
    public static BundleChannel GetBundleChannel(string bundleId)
    {
        if (TryGetBundleChannel(bundleId, out BundleChannel channel))
        {
            return channel;
        }

        throw new ArgumentException("Invalid bundle ID.", nameof(bundleId));
    }

    /// <summary>
    /// Determines the channel of a bundle based on its version.
    /// </summary>
    /// <param name="version">The nuget package version.</param>
    /// <returns>The channel of the bundle.</returns>
    public static BundleChannel GetBundleChannel(NuGetVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!version.IsPrerelease)
        {
            // shortcut for optimization.
            return BundleChannel.Stable;
        }

        // Prerelease check above ensures that the version has a label.
        string label = version.ReleaseLabels.FirstOrDefault()!;
        if (_releaseToChannelMap.TryGetValue(label, out BundleChannel channel))
        {
            return channel;
        }

        return BundleChannel.Stable; // no matching label, assume stable.
    }
}
