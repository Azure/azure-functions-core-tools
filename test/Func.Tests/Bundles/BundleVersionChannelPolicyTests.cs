// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NuGet.Versioning;

namespace Azure.Functions.Cli.Bundles.Tests;

public class BundleVersionChannelPolicyTests
{
    private const string BundlePackageId = IInstalledBundleWorkloads.BundleWorkloadPackageId;

    [Fact]
    public void GetChannelFilter_OtherPackage_ReturnsNull()
    {
        BundleVersionChannelPolicy policy = new();

        Func<NuGetVersion, bool>? filter = policy.GetChannelFilter("Contoso.Workload", currentVersion: null, includePrerelease: true);

        filter.Should().BeNull();
    }

    [Theory]
    [InlineData("4.39.1", false, true)]
    [InlineData("4.39.1-ci.1", false, false)]
    [InlineData("4.39.1-ci.1", true, true)]
    [InlineData("4.50.0-preview.1", true, false)]
    [InlineData("4.50.0-experimental.1", true, false)]
    public void GetChannelFilter_FreshInstall_AcceptsOnlyStableChannel(string version, bool includePrerelease, bool expected)
    {
        BundleVersionChannelPolicy policy = new();

        Func<NuGetVersion, bool>? filter = policy.GetChannelFilter(BundlePackageId.ToLowerInvariant(), currentVersion: null, includePrerelease);

        filter.Should().NotBeNull();
        filter!(NuGetVersion.Parse(version)).Should().Be(expected);
    }

    [Theory]
    [InlineData("4.39.1", "4.50.0-preview.1", false)]
    [InlineData("4.39.1-ci.1", "4.50.0-preview.1", false)]
    [InlineData("4.49.0-preview.1", "4.50.0-preview.1", true)]
    [InlineData("4.49.0-preview.1", "4.40.0", false)]
    [InlineData("4.49.0-experimental.1", "4.50.0-preview.1", false)]
    public void GetChannelFilter_Update_StaysOnInstalledChannel(string installed, string candidate, bool expected)
    {
        BundleVersionChannelPolicy policy = new();

        Func<NuGetVersion, bool>? filter = policy.GetChannelFilter(BundlePackageId, NuGetVersion.Parse(installed), includePrerelease: false);

        filter!(NuGetVersion.Parse(candidate)).Should().Be(expected);
    }
}
