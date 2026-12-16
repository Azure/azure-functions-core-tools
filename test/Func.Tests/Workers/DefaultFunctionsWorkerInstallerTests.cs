// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workers;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Workers;

public class DefaultFunctionsWorkerInstallerTests
{
    private const string WorkerRuntime = "node";
    private const string WorkerPackageId = "Azure.Functions.Cli.Workloads.Workers.node";

    private readonly IWorkloadCatalog _workloadCatalog = Substitute.For<IWorkloadCatalog>();
    private readonly IWorkloadInstaller _workloadInstaller = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkerConfigFileSystem _fileSystem = Substitute.For<IWorkerConfigFileSystem>();

    public DefaultFunctionsWorkerInstallerTests()
    {
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
    }

    [Fact]
    public async Task InstallAsync_ProfileRangeInstallsResolvedVersionAndReturnsWorker()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        var range = VersionRange.Parse("[3.13.0]");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            [WorkerRuntime] = range,
        };
        _workloadCatalog.ResolveLatestVersionInRangeAsync(
                WorkerPackageId,
                range,
                includePrerelease: null,
                source: null,
                Arg.Any<CancellationToken>())
            .Returns(new ResolvedPackage(
                WorkerPackageId,
                NuGetVersion.Parse("3.13.0"),
                new PackageSource("https://example.test/v3/index.json")));
        _workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(CreateWorkerEntry("3.13.0"), AlreadyInstalled: false));
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        FunctionsWorkerInstallResult result = await installer.InstallAsync(workerId, workerRanges, CancellationToken.None);

        result.Worker.WorkerRuntime.Should().Be(WorkerRuntime);
        result.Worker.Version.Should().Be("3.13.0");
        result.WorkloadInstallResult.AlreadyInstalled.Should().BeFalse();
        result.Worker.WorkerConfigPath.Should().Be(Path.Combine(GetInstallDirectory("3.13.0"), "tools", "any", "worker.config.json"));
        await _workloadInstaller.Received(1).InstallFromCatalogAsync(
            WorkerPackageId,
            Arg.Is<NuGetVersion?>(version => version != null && version.ToNormalizedString() == "3.13.0"),
            "https://example.test/v3/index.json",
            includePrerelease: null,
            exact: true,
            force: false,
            progress: null,
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallAsync_NewestInRangeNeedsNewerCli_InstallsOlderVersionFromTheSameRange()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        var range = VersionRange.Parse("[3.0.0, 4.0.0)");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase) { [WorkerRuntime] = range };
        _workloadCatalog.ResolveLatestVersionInRangeAsync(WorkerPackageId, range, includePrerelease: null, source: null, Arg.Any<CancellationToken>())
            .Returns(new ResolvedPackage(WorkerPackageId, NuGetVersion.Parse("3.13.0"), new PackageSource("https://example.test/v3/index.json")));
        var newestFailure = new IncompatibleWorkloadException(WorkerPackageId, "3.13.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _workloadInstaller.InstallFromCatalogAsync(Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .ThrowsAsync(newestFailure);
        Func<NuGetVersion, bool>? isCandidate = null;
        _workloadInstaller.InstallOlderCompatibleAsync(WorkerPackageId, Arg.Is<NuGetVersion>(v => v.ToNormalizedString() == "3.13.0"), Arg.Do<Func<NuGetVersion, bool>>(f => isCandidate = f), newestFailure, "https://example.test/v3/index.json", null, false, cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(CreateWorkerEntry("3.12.0"), AlreadyInstalled: false, SkippedIncompatibleVersion: "Skipped 3.13.0."));
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        FunctionsWorkerInstallResult result = await installer.InstallAsync(workerId, workerRanges, CancellationToken.None);

        result.Worker.Version.Should().Be("3.12.0");
        isCandidate.Should().NotBeNull();
        isCandidate!(NuGetVersion.Parse("3.12.0")).Should().BeTrue();
        isCandidate(NuGetVersion.Parse("2.9.0")).Should().BeFalse("the fallback must stay inside the profile range");
    }

    [Fact]
    public async Task InstallAsync_NewestPrereleaseOfAPinnedVersionNeedsNewerCli_FallbackAcceptsAnOlderPrereleaseOfIt()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        var range = VersionRange.Parse("[3.16.0]");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase) { [WorkerRuntime] = range };

        // With prereleases on, the first resolution accepts 3.16.0-preview.2 for [3.16.0].
        _workloadCatalog.ResolveLatestVersionInRangeAsync(WorkerPackageId, range, includePrerelease: null, source: null, Arg.Any<CancellationToken>())
            .Returns(new ResolvedPackage(WorkerPackageId, NuGetVersion.Parse("3.16.0-preview.2"), new PackageSource("https://example.test/v3/index.json")));
        var newestFailure = new IncompatibleWorkloadException(WorkerPackageId, "3.16.0-preview.2", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _workloadInstaller.InstallFromCatalogAsync(Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .ThrowsAsync(newestFailure);
        Func<NuGetVersion, bool>? isCandidate = null;
        _workloadInstaller.InstallOlderCompatibleAsync(WorkerPackageId, Arg.Any<NuGetVersion>(), Arg.Do<Func<NuGetVersion, bool>>(f => isCandidate = f), newestFailure, Arg.Any<string?>(), null, false, cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(CreateWorkerEntry("3.16.0-preview.1"), AlreadyInstalled: false));

        FunctionsWorkerInstallResult result = await CreateInstaller(includePrerelease: true).InstallAsync(workerId, workerRanges, CancellationToken.None);

        result.Worker.Version.Should().Be("3.16.0-preview.1");
        isCandidate.Should().NotBeNull();
        isCandidate!(NuGetVersion.Parse("3.16.0-preview.1")).Should().BeTrue("the first resolution accepted a prerelease of the pinned version");
        isCandidate(NuGetVersion.Parse("3.15.0")).Should().BeFalse("the fallback must stay inside the profile range");
    }

    [Fact]
    public async Task InstallAsync_NoProfileRangeInstallsLatestAndReturnsAlreadyInstalledWorker()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        _workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(CreateWorkerEntry("3.14.0"), AlreadyInstalled: true));
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        FunctionsWorkerInstallResult result = await installer.InstallAsync(workerId, new Dictionary<string, VersionRange>(), CancellationToken.None);

        result.WorkloadInstallResult.AlreadyInstalled.Should().BeTrue();
        result.Worker.Version.Should().Be("3.14.0");
        await _workloadInstaller.Received(1).InstallFromCatalogAsync(
            WorkerPackageId,
            version: null,
            source: null,
            includePrerelease: null,
            exact: true,
            force: false,
            progress: null,
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallAsync_RidPointerImplementationReturnsWorker()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        WorkloadEntry entry = new()
        {
            PackageId = $"{WorkerPackageId}.win-x64",
            PackageVersion = "3.14.0",
            PackageRoot = GetInstallDirectory("3.14.0", $"{WorkerPackageId}.win-x64"),
            Kind = WorkloadKind.Content,
            Aliases = ["node-worker"],
            DisplayName = WorkerPackageId,
            Description = string.Empty,
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = WorkerPackageId,
                PackageVersion = "3.14.0",
            },
        };
        _workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(entry, AlreadyInstalled: false));
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        FunctionsWorkerInstallResult result = await installer.InstallAsync(
            workerId,
            new Dictionary<string, VersionRange>(),
            CancellationToken.None);

        result.Worker.WorkerRuntime.Should().Be(WorkerRuntime);
        result.Worker.WorkerConfigPath.Should()
            .Be(Path.Combine(GetInstallDirectory("3.14.0", entry.PackageId), "tools", "any", "worker.config.json"));
    }

    [Fact]
    public async Task InstallAsync_NoPackageInProfileRange_ThrowsWorkloadPackageNotFound()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        var range = VersionRange.Parse("[3.13.0]");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            [WorkerRuntime] = range,
        };
        _workloadCatalog.ResolveLatestVersionInRangeAsync(
                WorkerPackageId,
                range,
                includePrerelease: null,
                source: null,
                Arg.Any<CancellationToken>())
            .Returns((ResolvedPackage?)null);
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        WorkloadPackageNotFoundException exception = (await FluentActions.Awaiting(async () => await installer.InstallAsync(workerId, workerRanges, CancellationToken.None)).Should().ThrowAsync<WorkloadPackageNotFoundException>()).Which;

        exception.Message.Should().Contain(WorkerPackageId);
        exception.Message.Should().Contain("[3.13.0]");
    }

    [Fact]
    public async Task InstallAsync_InstalledPackageIsNotContent_ThrowsInvalidWorkload()
    {
        var workerId = new FunctionsWorkerId(WorkerRuntime);
        WorkloadEntry entry = CreateWorkerEntry("3.13.0", WorkloadKind.Workload);
        _workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(entry, AlreadyInstalled: false));
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        InvalidWorkloadException exception = (await FluentActions.Awaiting(async () => await installer.InstallAsync(workerId, new Dictionary<string, VersionRange>(), CancellationToken.None)).Should().ThrowAsync<InvalidWorkloadException>()).Which;

        exception.Message.Should().Contain("kind 'content'");
    }

    [Fact]
    public async Task InstallAsync_NullWorkerId_Throws()
    {
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        await FluentActions.Awaiting(async () => await installer.InstallAsync(null!, new Dictionary<string, VersionRange>(), CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task InstallAsync_NullWorkerVersionRanges_Throws()
    {
        DefaultFunctionsWorkerInstaller installer = CreateInstaller();

        await FluentActions.Awaiting(async () => await installer.InstallAsync(new FunctionsWorkerId(WorkerRuntime), null!, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void Ctor_NullDependencies_Throw()
    {
        var contentResolver = new DefaultFunctionsWorkerContentResolver(_fileSystem, Options.Create(new WorkloadCatalogOptions()), NullLogger<DefaultFunctionsWorkerContentResolver>.Instance);

        FluentActions.Invoking(() => new DefaultFunctionsWorkerInstaller(null!, _workloadInstaller, contentResolver)).Should().ThrowExactly<ArgumentNullException>();
        FluentActions.Invoking(() => new DefaultFunctionsWorkerInstaller(_workloadCatalog, null!, contentResolver)).Should().ThrowExactly<ArgumentNullException>();
        FluentActions.Invoking(() => new DefaultFunctionsWorkerInstaller(_workloadCatalog, _workloadInstaller, null!)).Should().ThrowExactly<ArgumentNullException>();
    }

    private DefaultFunctionsWorkerInstaller CreateInstaller(bool includePrerelease = false)
    {
        var contentResolver = new DefaultFunctionsWorkerContentResolver(_fileSystem, Options.Create(new WorkloadCatalogOptions { IncludePrerelease = includePrerelease }), NullLogger<DefaultFunctionsWorkerContentResolver>.Instance);
        return new DefaultFunctionsWorkerInstaller(_workloadCatalog, _workloadInstaller, contentResolver);
    }

    private static WorkloadEntry CreateWorkerEntry(
        string packageVersion,
        WorkloadKind kind = WorkloadKind.Content,
        string packageId = WorkerPackageId)
        => new()
        {
            PackageId = packageId,
            PackageVersion = packageVersion,
            PackageRoot = GetInstallDirectory(packageVersion, packageId),
            Kind = kind,
            Aliases = ["node-worker"],
            DisplayName = WorkerPackageId,
            Description = string.Empty,
        };

    private static string GetInstallDirectory(string packageVersion, string packageId = WorkerPackageId)
        => Path.Combine(Path.GetTempPath(), "workloads", packageId, packageVersion);
}
