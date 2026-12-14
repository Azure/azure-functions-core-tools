// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class WorkloadInstallerCompatibilityTests : WorkloadInstallerTestBase
{
    [Fact]
    public async Task InstallFromPackage_RequiresNewerCli_RejectsBeforeDeploying()
    {
        string nupkg = BuildManifestNupkg("1.0.0", minCliVersion: "99.0.0");
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message
            .Should().Be("Workload 'Test.Workload@1.0.0' is not compatible with this CLI: requires Azure Functions CLI 99.0.0 or later (running 5.0.0). Update the CLI, or install a workload version compatible with this CLI.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_UnpinnedNewestIncompatible_InstallsNewestCompatibleVersion()
    {
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be("Skipped 'Test.Workload@2.0.0': requires Azure Functions CLI 99.0.0 or later (running 5.0.0).");
    }

    [Fact]
    public async Task InstallFromCatalog_NoCompatibleCandidate_ReportsNewestRequirementWithoutInstalling()
    {
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "98.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message
            .Should().Contain("Test.Workload@2.0.0").And.Contain("requires Azure Functions CLI 99.0.0");
        await Catalog.Received(1).DownloadAsync(v1, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromCatalog_PinnedIncompatibleVersion_DoesNotFallBack()
    {
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveVersionAsync("test.workload", v2.Version, null, Arg.Any<CancellationToken>()).Returns(v2);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_OnlyCompatibleCandidateIsInAnOlderMajor_InstallsIt()
    {
        ResolvedPackage v1 = Publish("1.4.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        ResolvedPackage v21 = Publish("2.1.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v21);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version, v21.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.4.0", "an unpinned install has no major-version constraint");
        result.SkippedIncompatibleVersion.Should().Contain("Test.Workload@2.1.0");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Theory]
    [InlineData(WorkloadManifestSchema.PackageManifestV1Schema)]
    [InlineData(WorkloadManifestSchema.PackageManifestV2Schema)]
    public async Task InstallFromPackage_WorkloadWithoutMinimum_IsRefusedBeforeCopying(string schema)
    {
        string nupkg = BuildRawManifestNupkg("1.0.0", schema, string.Empty);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, force: true, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be(
            "Workload 'Test.Workload@1.0.0' is not compatible with this CLI: doesn't declare the lowest Azure Functions CLI version it supports (minCliVersion). Install a newer version of 'Test.Workload', or run 'func setup'.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_UnpinnedNewestIsOldFormat_InstallsNewestVersionThatDeclaresAMinimum()
    {
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: null);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be("Skipped 'Test.Workload@2.0.0': doesn't declare the lowest Azure Functions CLI version it supports (minCliVersion).");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromCatalog_PinnedOldFormatVersion_FailsWithTheReasonAndDoesNotFallBack()
    {
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: null);
        Catalog.ResolveVersionAsync("test.workload", v2.Version, null, Arg.Any<CancellationToken>()).Returns(v2);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Reason.Should().Be(WorkloadCompatibilityMessages.MissingMinimumReason);
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_ContentPackageWithoutMinimum_StillInstalls()
    {
        string manifest = $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
              "kind": "content"
            }
            """;
        string nupkg = BuildNupkg(version: "1.0.0", tags: "kind:content", extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json")]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.Kind.Should().Be(WorkloadKind.Content);
        File.Exists(Path.Combine(Paths.GetInstallDirectory("Test.Workload", "1.0.0"), WorkloadMetadataReader.MetadataFileName)).Should().BeTrue();
    }

    [Fact]
    public async Task Install_ForceWithAnIncompatiblePackage_StillRejectsItAndChangesNothing()
    {
        string local = BuildManifestNupkg("3.0.0", minCliVersion: "99.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> fromFile = () => installer.InstallFromPackageAsync(local, force: true, cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> pinned = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        await fromFile.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await pinned.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "3.0.0")).Should().BeFalse();
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromCatalog_InstalledNewestCopyIsIncompatible_FallsBackWithoutReusingIt()
    {
        WorkloadEntry installed = ExistingEntry("Test.Workload", "2.0.0");
        Directory.CreateDirectory(installed.PackageRoot);
        File.WriteAllText(Path.Combine(installed.PackageRoot, WorkloadMetadataReader.MetadataFileName), $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV2Schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" },
              "minCliVersion": "99.0.0"
            }
            """);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([installed]);
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be("Skipped 'Test.Workload@2.0.0': requires Azure Functions CLI 99.0.0 or later (running 5.0.0).");
        await Catalog.DidNotReceive().DownloadAsync(v2, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(
            Arg.Is<WorkloadEntry>(e => e.PackageVersion == "2.0.0"), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_NewestUsesAnUnknownSchema_SkipsItUnpinnedAndFailsPinned()
    {
        const string futureSchema = "https://aka.ms/func-workloads/package/v3/schema.json";
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = PublishNupkg("2.0.0", BuildRawManifestNupkg("2.0.0", futureSchema, ", \"minCliVersion\": \"5.0.0\""));
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult unpinned = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> pinned = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        unpinned.Entry.PackageVersion.Should().Be("1.0.0");
        unpinned.SkippedIncompatibleVersion.Should().Be($"Skipped 'test.workload@2.0.0': uses workload manifest schema '{futureSchema}', which this CLI does not support.");
        (await pinned.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.InnerException.Should().BeOfType<UnsupportedWorkloadSchemaException>();
    }

    [Fact]
    public async Task InstallOlderCompatible_SkipsVersionsTheCallerExcludes_AndRethrowsWhenNoneFit()
    {
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v15 = Publish("1.5.0", minCliVersion: "5.0.0");
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v15.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));
        var newestFailure = new IncompatibleWorkloadException("Test.Workload", "2.0.0", "requires Azure Functions CLI 99.0.0 or later (running 5.0.0)");

        WorkloadInstallResult result = await installer.InstallOlderCompatibleAsync(
            "test.workload", v2.Version, v => v < v15.Version, newestFailure, source: null, includePrerelease: false, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> none = () => installer.InstallOlderCompatibleAsync(
            "test.workload", v2.Version, static _ => false, newestFailure, source: null, includePrerelease: false, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0", "1.5.0 is newer but outside the caller's range");
        result.SkippedIncompatibleVersion.Should().Contain("Test.Workload@2.0.0");
        (await none.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Should().BeSameAs(newestFailure);
    }

    [Fact]
    public async Task UpdateLogical_NewestPointerNeedsNewerCli_KeepsInstalledVersionAndSaysWhy()
    {
        const string source = "https://example.test/v3/index.json";
        WorkloadEntry current = new()
        {
            PackageId = "test.workload.win-x64",
            PackageVersion = "1.0.0",
            RuntimeIdentifier = "win-x64",
            Source = source,
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage { PackageId = "test.workload", PackageVersion = "1.0.0", Source = source },
        };
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, source, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", source, Arg.Any<CancellationToken>()).Returns([NuGetVersion.Parse("1.0.0"), v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false, WorkloadOwnershipKind.Logical,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().Be("Skipped 'Test.Workload@2.0.0': requires Azure Functions CLI 99.0.0 or later (running 5.0.0).");
    }

    [Fact]
    public async Task Update_NewestIncompatible_InstallsOlderCompatibleCandidate()
    {
        WorkloadEntry current = ExistingEntry("test.workload", "1.0.0");
        Directory.CreateDirectory(current.PackageRoot);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v15 = Publish("1.5.0", minCliVersion: "5.0.0");
        ResolvedPackage v19 = Publish("1.9.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v15.Version, v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeFalse();
        result.PreviousVersion.Should().Be("1.0.0");
        result.Entry.PackageVersion.Should().Be("1.5.0");
        result.SkippedIncompatibleVersion.Should().Contain("Test.Workload@1.9.0");
        await Store.Received(1).MoveExplicitOwnershipAsync(
            current.PackageId, current.PackageVersion, Arg.Is<WorkloadEntry>(entry => entry.PackageVersion == "1.5.0"), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.9.0")).Should().BeFalse();
    }

    [Fact]
    public async Task Update_NoCompatibleCandidate_KeepsInstalledVersionAndReportsNewestRequirement()
    {
        WorkloadEntry current = ExistingEntry("test.workload", "1.0.0");
        Directory.CreateDirectory(current.PackageRoot);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v15 = Publish("1.5.0", minCliVersion: "98.0.0");
        ResolvedPackage v19 = Publish("1.9.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v15.Version, v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().Contain("Test.Workload@1.9.0").And.Contain("requires Azure Functions CLI 99.0.0");
        await Catalog.Received(1).DownloadAsync(v15, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().MoveExplicitOwnershipAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
        Directory.Exists(current.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task Update_NewestIncompatibleAndOnlyCompatibleVersionIsOlder_NeverDowngrades()
    {
        WorkloadEntry current = ExistingEntry("test.workload", "1.5.0");
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: "5.0.0");
        ResolvedPackage v19 = Publish("1.9.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.5.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, NuGetVersion.Parse("1.5.0"), v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false, WorkloadOwnershipKind.Explicit,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().Contain("Test.Workload@1.9.0");
        await Catalog.DidNotReceive().DownloadAsync(v1, Arg.Any<CancellationToken>());
    }

    private ResolvedPackage Publish(string version, string? minCliVersion)
        => PublishNupkg(version, BuildManifestNupkg(version, minCliVersion));

    private ResolvedPackage PublishNupkg(string version, string nupkg)
    {
        ResolvedPackage resolved = NewResolved("test.workload", version);
        Catalog.ResolveVersionAsync("test.workload", resolved.Version, null, Arg.Any<CancellationToken>()).Returns(resolved);
        Catalog.DownloadAsync(resolved, Arg.Any<CancellationToken>()).Returns(_ => File.OpenRead(nupkg));
        return resolved;
    }

    private string BuildManifestNupkg(string version, string? minCliVersion)
    {
        string schema = minCliVersion is null ? WorkloadManifestSchema.PackageManifestV1Schema : WorkloadManifestSchema.PackageManifestV2Schema;
        string requirement = minCliVersion is null ? string.Empty : $", \"minCliVersion\": \"{minCliVersion}\"";
        return BuildRawManifestNupkg(version, schema, requirement);
    }

    private string BuildRawManifestNupkg(string version, string schema, string extraProperties)
    {
        string manifest = $$"""
            {
              "$schema": "{{schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" }{{extraProperties}}
            }
            """;
        return BuildNupkg(version: version, extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json")]);
    }

    private static WorkloadCompatibilityChecker Checker(string version)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns(version);
        return new WorkloadCompatibilityChecker(provider, []);
    }
}
