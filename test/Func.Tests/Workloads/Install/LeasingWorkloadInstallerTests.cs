// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class LeasingWorkloadInstallerTests
{
    private readonly IWorkloadInstaller _inner = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkloadUsageLeases _leases = Substitute.For<IWorkloadUsageLeases>();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();
    private readonly WorkloadEntry _entry = new() { PackageId = "host", PackageVersion = "4.0.0", PackageRoot = Path.Combine("home", "host", "4.0.0") };

    public LeasingWorkloadInstallerTests()
    {
        _inner.InstallFromCatalogAsync("host", Arg.Any<NuGetVersion?>(), null, null, true, false, null, false, null, Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(_entry, AlreadyInstalled: true));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([_entry]);
    }

    [Fact]
    public async Task InstallFromCatalogAsync_LeasesReturnedInstall()
    {
        _leases.AcquireAsync(_entry.PackageRoot, Arg.Any<CancellationToken>()).Returns(true);

        WorkloadInstallResult result = await Installer().InstallFromCatalogAsync(
            "host", null, null, null, exact: true, force: false, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.Should().BeSameAs(_entry);
        await _leases.Received(1).AcquireAsync(_entry.PackageRoot, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalogAsync_InstallReplacedBeforeLease_ThrowsBusy()
    {
        _leases.AcquireAsync(_entry.PackageRoot, Arg.Any<CancellationToken>()).Returns(false);

        Func<Task> act = () => Installer().InstallFromCatalogAsync(
            "host", null, null, null, exact: true, force: false, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<WorkloadBusyException>()).Which.Message.Should().Contain("Run the command again");
    }

    [Fact]
    public async Task UninstallAsync_DoesNotLease()
    {
        _inner.UninstallAsync("host", "4.0.0", Arg.Any<CancellationToken>()).Returns(true);

        (await Installer().UninstallAsync("host", "4.0.0", TestContext.Current.CancellationToken)).Should().BeTrue();

        await _leases.DidNotReceive().AcquireAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalogAsync_DirectoryReusedByAnotherInstall_ReturnsRegistryEntryForLeasedDirectory()
    {
        _leases.AcquireAsync(_entry.PackageRoot, Arg.Any<CancellationToken>()).Returns(true);
        WorkloadEntry current = new() { PackageId = "host", PackageVersion = "4.0.0", PackageRoot = _entry.PackageRoot, TemplateRoot = "templates/new" };
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);

        WorkloadInstallResult result = await Installer().InstallFromCatalogAsync(
            "host", null, null, null, exact: true, force: false, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.Should().BeSameAs(current, "another process may have placed a new payload in the same directory");
    }

    [Fact]
    public async Task InstallFromCatalogAsync_RegistryNoLongerReferencesLeasedDirectory_ThrowsBusy()
    {
        _leases.AcquireAsync(_entry.PackageRoot, Arg.Any<CancellationToken>()).Returns(true);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadEntry { PackageId = "host", PackageVersion = "4.0.0", PackageRoot = _entry.PackageRoot + "_0123abcd" }]);

        Func<Task> act = () => Installer().InstallFromCatalogAsync(
            "host", null, null, null, exact: true, force: false, cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<WorkloadBusyException>();
    }

    private LeasingWorkloadInstaller Installer() => new(_inner, _leases, _store);
}
