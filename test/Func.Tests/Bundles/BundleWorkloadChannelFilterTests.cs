// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NuGet.Versioning;

namespace Azure.Functions.Cli.Bundles.Tests;

public class BundleWorkloadChannelFilterTests
{
    private const string BundlePackageId = IInstalledBundleWorkloads.BundleWorkloadPackageId;

    [Fact]
    public void GetWorkloadChannelFilter_OtherPackage_ReturnsNull()
    {
        Func<NuGetVersion, bool>? filter = BundleHelpers.GetWorkloadChannelFilter("Contoso.Workload", currentVersion: null, includePrerelease: true);

        filter.Should().BeNull();
    }

    [Theory]
    [InlineData("4.39.1", false, true)]
    [InlineData("4.39.1-ci.1", false, false)]
    [InlineData("4.39.1-ci.1", true, true)]
    [InlineData("4.50.0-preview.1", true, false)]
    [InlineData("4.50.0-experimental.1", true, false)]
    public void GetWorkloadChannelFilter_FreshInstall_AcceptsOnlyStableChannel(string version, bool includePrerelease, bool expected)
    {
        Func<NuGetVersion, bool>? filter = BundleHelpers.GetWorkloadChannelFilter(BundlePackageId.ToLowerInvariant(), currentVersion: null, includePrerelease);

        filter.Should().NotBeNull();
        filter!(NuGetVersion.Parse(version)).Should().Be(expected);
    }

    [Theory]
    [InlineData("4.39.1", "4.50.0-preview.1", false)]
    [InlineData("4.39.1-ci.1", "4.50.0-preview.1", false)]
    [InlineData("4.49.0-preview.1", "4.50.0-preview.1", true)]
    [InlineData("4.49.0-preview.1", "4.40.0", false)]
    [InlineData("4.49.0-experimental.1", "4.50.0-preview.1", false)]
    public void GetWorkloadChannelFilter_Update_StaysOnInstalledChannel(string installed, string candidate, bool expected)
    {
        Func<NuGetVersion, bool>? filter = BundleHelpers.GetWorkloadChannelFilter(BundlePackageId, NuGetVersion.Parse(installed), includePrerelease: false);

        filter!(NuGetVersion.Parse(candidate)).Should().Be(expected);
    }
}
