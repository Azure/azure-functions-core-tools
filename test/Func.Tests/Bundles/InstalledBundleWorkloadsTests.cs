// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Bundles.Tests;

public class InstalledBundleWorkloadsTests
{
    [Fact]
    public async Task FiltersToBundleWorkloadPackageId_CaseInsensitive()
    {
        IWorkloadStore store = Substitute.For<IWorkloadStore>();

        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<WorkloadEntry>>(
        [
            new WorkloadEntry { PackageId = "Azure.Functions.Cli.Workloads.Node", PackageVersion = "1.0.0", Kind = WorkloadKind.Workload },
            new WorkloadEntry { PackageId = "azure.functions.cli.workloads.extensionbundles", PackageVersion = "4.35.0", Kind = WorkloadKind.Content },
            new WorkloadEntry { PackageId = "Azure.Functions.Cli.Workloads.ExtensionBundles", PackageVersion = "4.36.0", Kind = WorkloadKind.Content },
        ]);
        IReadOnlyList<InstalledBundleWorkload> result = await new InstalledBundleWorkloads(store, Leases(true)).ListInstalledAsync(
            TestContext.Current.CancellationToken);

        result.Count.Should().Be(2);
        result.Should().Contain(r => r.PackageVersion == "4.35.0");
        result.Should().Contain(r => r.PackageVersion == "4.36.0");
    }

    [Fact]
    public async Task SkipsWorkloadKindEntries()
    {
        IWorkloadStore store = Substitute.For<IWorkloadStore>();

        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<WorkloadEntry>>(
        [
            new WorkloadEntry
            {
                PackageId = IInstalledBundleWorkloads.BundleWorkloadPackageId,
                PackageVersion = "4.35.0",
                Kind = WorkloadKind.Workload,
            },
        ]);
        (await new InstalledBundleWorkloads(store, Leases(true)).ListInstalledAsync(
            TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task ReturnsInstallDirectoryFromEntry()
    {
        IWorkloadStore store = Substitute.For<IWorkloadStore>();

        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<WorkloadEntry>>(
        [
            new WorkloadEntry
            {
                PackageId = IInstalledBundleWorkloads.BundleWorkloadPackageId,
                PackageVersion = "4.35.0",
                PackageRoot = "/home/.func/workloads/bundles/4.35.0",
                Kind = WorkloadKind.Content,
            },
        ]);
        IReadOnlyList<InstalledBundleWorkload> result = await new InstalledBundleWorkloads(store, Leases(true)).ListInstalledAsync(
            TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.InstallDirectory.Should().Be("/home/.func/workloads/bundles/4.35.0");
    }

    [Fact]
    public async Task BundleReplacedAfterRegistryRead_RereadsAndLeasesReplacement()
    {
        IWorkloadStore store = Substitute.For<IWorkloadStore>();
        WorkloadEntry original = Bundle("/home/workloads/bundles/4.35.0");
        WorkloadEntry replacement = Bundle("/home/workloads/bundles/4.35.0_0123456789abcdef0123456789abcdef");
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([original], [replacement]);
        IWorkloadUsageLeases leases = Substitute.For<IWorkloadUsageLeases>();
        leases.AcquireAsync(original.PackageRoot, Arg.Any<CancellationToken>()).Returns(false);
        leases.AcquireAsync(replacement.PackageRoot, Arg.Any<CancellationToken>()).Returns(true);

        IReadOnlyList<InstalledBundleWorkload> result = await new InstalledBundleWorkloads(store, leases).ListInstalledAsync(
            TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.InstallDirectory.Should().Be(replacement.PackageRoot);
        await leases.Received(1).AcquireAsync(replacement.PackageRoot, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BundleBeingRetiredByAnotherProcess_RereadsInsteadOfFailing()
    {
        IWorkloadStore store = Substitute.For<IWorkloadStore>();
        WorkloadEntry original = Bundle("/home/workloads/bundles/4.35.0");
        WorkloadEntry replacement = Bundle("/home/workloads/bundles/4.35.0_0123abcd");
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([original], [replacement]);
        IWorkloadUsageLeases leases = Substitute.For<IWorkloadUsageLeases>();
        leases.AcquireAsync(original.PackageRoot, Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new WorkloadBusyException("busy"));
        leases.AcquireAsync(replacement.PackageRoot, Arg.Any<CancellationToken>()).Returns(true);

        IReadOnlyList<InstalledBundleWorkload> result = await new InstalledBundleWorkloads(store, leases).ListInstalledAsync(
            TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.InstallDirectory.Should().Be(replacement.PackageRoot);
    }

    private static WorkloadEntry Bundle(string packageRoot) => new()
    {
        PackageId = IInstalledBundleWorkloads.BundleWorkloadPackageId,
        PackageVersion = "4.35.0",
        PackageRoot = packageRoot,
        Kind = WorkloadKind.Content,
    };

    private static IWorkloadUsageLeases Leases(bool acquired)
    {
        IWorkloadUsageLeases leases = Substitute.For<IWorkloadUsageLeases>();
        leases.AcquireAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(acquired);
        return leases;
    }
}