// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Workload;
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
    private const string Supported = "1.0";
    private const string NewerContract = "1.1";
    private const string NoContract = "0.0";
    private const string PointerId = "example.workload";
    private const string ImplementationId = "example.workload.win-x64";

    [Theory]
    [InlineData("2.0")]
    [InlineData("1.1")]
    public async Task InstallFromPackage_UnsupportedContract_IsRefusedBeforeCopying(string contract)
    {
        string nupkg = BuildManifestNupkg("1.0.0", contract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, force: true, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be("Version 1.0.0 of the Test.Workload workload requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromPackage_NewerContractWithAnUnreadableManifest_IsRefusedAsNeedingANewerCli()
    {
        string nupkg = BuildNupkg(extraFiles: [(WriteTempFile("workload.json", "{ written for a newer CLI"), "workload.json")], contractVersion: NewerContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, force: true, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be("Version 1.0.0 of the Test.Workload workload requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_WorkloadWithoutAContractVersion_IsRefusedAsBuiltForAnOlderCli()
    {
        string nupkg = BuildManifestNupkg("1.0.0", NoContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be(
            "Version 1.0.0 of the Test.Workload workload was built for an older version of the Azure Functions CLI. Install a newer version of the workload and try again.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_AssemblyWithoutAContract_IsRefusedAsBuiltForAnOlderCli()
    {
        string nupkg = BuildManifestNupkg("1.0.0", Supported, stampAssembly: false);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Incompatibility.Kind.Should().Be(WorkloadIncompatibilityKind.NeedsNewerWorkload);
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromPackage_AssemblyDeclaresANewerContract_IsRefusedAsNeedingANewerCli()
    {
        string nupkg = BuildManifestNupkg("1.0.0", Supported, assemblyContract: NewerContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be(
            "Version 1.0.0 of the Test.Workload workload requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_AssemblyContractDiffersFromThePackage_IsRefusedAsDamaged()
    {
        string nupkg = BuildManifestNupkg("1.0.0", Supported, assemblyContract: NewerContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance, new Version(1, 0), new Version(1, 1)));

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<InvalidWorkloadException>()).Which.Message.Should().Be(
            "Version 1.0.0 of the Test.Workload workload can't be installed: its assembly declares workload contract 1.1, but its package declares 1.0. Pack it again with the Workload SDK, or install another version of the workload.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_EntryAssemblyIsNotAnAssembly_IsRefused()
    {
        string manifest = $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Other.dll", "type": "Test.Type" }
            }
            """;
        string nupkg = BuildNupkg(extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json"), (WriteTempFile("Other.dll", "MZ"), "tools/any/Other.dll")]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<InvalidWorkloadException>()).Which.Message.Should().StartWith(
            "Version 1.0.0 of the Test.Workload workload can't be installed: 'tools/any/Other.dll' isn't a .NET assembly");
    }

    [Fact]
    public async Task InstallFromPackage_SupportedContract_Installs()
    {
        string nupkg = BuildManifestNupkg("1.0.0", Supported);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        new WorkloadMetadataReader().Read(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).ContractVersion.Should().Be(new Version(1, 0));
    }

    [Fact]
    public async Task InstallFromCatalog_UnpinnedNewestIncompatible_InstallsNewestCompatibleVersionAndSaysWhy()
    {
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v2 = Publish("1.1.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be(
            "Installed Test.Workload 1.0.0. The latest version of the Test.Workload workload (1.1.0) requires a newer version of the Azure Functions CLI.");
    }

    [Fact]
    public async Task InstallFromCatalog_UnpinnedNewestHasNoContractVersion_InstallsTheNewestCompatibleVersion()
    {
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v2 = Publish("2.0.0", NoContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be(
            "Installed Test.Workload 1.0.0. The latest version of the Test.Workload workload (2.0.0) was built for an older version of the Azure Functions CLI.");
    }

    [Fact]
    public async Task InstallFromCatalog_NoCompatibleCandidate_ReportsTheNewestRefusalWithoutInstalling()
    {
        ResolvedPackage v1 = Publish("1.0.0", NewerContract);
        ResolvedPackage v2 = Publish("2.0.0", "2.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be(
            "No version of the Test.Workload workload works with this CLI. The latest version (2.0.0) requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        await Catalog.Received(1).DownloadAsync(v1, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Theory]
    [InlineData(NewerContract)]
    [InlineData("2.0")]
    public async Task InstallFromCatalog_PinnedIncompatibleVersion_FailsWithTheReasonAndDoesNotFallBack(string contract)
    {
        ResolvedPackage v2 = Publish("2.0.0", contract);
        Catalog.ResolveVersionAsync("test.workload", v2.Version, null, Arg.Any<CancellationToken>()).Returns(v2);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task FindOlderCompatible_NewestNeedsANewerCli_NamesTheNewestVersionThatWorksAndInstallsNothing()
    {
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v11 = Publish("1.1.0", NewerContract);
        ResolvedPackage v2 = Publish("2.0.0", "2.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v11.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadFallback? fallback = await installer.FindOlderCompatibleAsync(
            "test.workload", newestVersion: null, static _ => true, source: null, includePrerelease: false, exact: true, TestContext.Current.CancellationToken);

        fallback.Should().Be(new WorkloadFallback("Test.Workload", "test.workload", "2.0.0", "1.0.0"));
        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task FindOlderCompatible_NewestWorks_FindsNothingWithoutListingVersions()
    {
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v1);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadFallback? fallback = await installer.FindOlderCompatibleAsync(
            "test.workload", newestVersion: null, static _ => true, source: null, includePrerelease: false, exact: true, TestContext.Current.CancellationToken);

        fallback.Should().BeNull();
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FindOlderCompatible_PointerWhoseRidPackageNeedsANewerCli_OffersTheOlderWorkloadVersion()
    {
        ResolvedPackage older = PublishPointer("4.47.0", Supported);
        ResolvedPackage newest = PublishPointer("4.47.1", NewerContract);
        Catalog.ResolveLatestVersionAsync(PointerId, false, null, true, null, Arg.Any<CancellationToken>()).Returns(newest);
        Catalog.ListVersionsAsync(PointerId, null, Arg.Any<CancellationToken>()).Returns([older.Version, newest.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadFallback? fallback = await installer.FindOlderCompatibleAsync(
            PointerId, newestVersion: null, static _ => true, source: null, includePrerelease: false, exact: true, TestContext.Current.CancellationToken);

        fallback.Should().Be(new WorkloadFallback("Example workload", PointerId, "4.47.1", "4.47.0"));
        Directory.Exists(Paths.GetInstallDirectory(ImplementationId, "4.47.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromCatalog_PointerWhoseRidPackageNeedsANewerCli_InstallsTheOlderVersionAndNamesTheWorkload()
    {
        ResolvedPackage older = PublishPointer("4.47.0", Supported);
        ResolvedPackage newest = PublishPointer("4.47.1", NewerContract);
        Catalog.ResolveLatestVersionAsync(PointerId, false, null, true, null, Arg.Any<CancellationToken>()).Returns(newest);
        Catalog.ListVersionsAsync(PointerId, null, Arg.Any<CancellationToken>()).Returns([older.Version, newest.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            PointerId, version: null, source: null, includePrerelease: false, exact: true, force: false, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.LogicalPackage!.PackageVersion.Should().Be("4.47.0");
        result.SkippedIncompatibleVersion.Should().Be("Installed Example workload 4.47.0. The latest version of the Example workload workload (4.47.1) requires a newer version of the Azure Functions CLI.");
        Directory.Exists(Paths.GetInstallDirectory(ImplementationId, "4.47.1")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallCommand_PointerWhoseRidPackageNeedsANewerCli_AnswerNo_InstallsNeitherPackage()
    {
        ResolvedPackage older = PublishPointer("4.47.0", Supported);
        ResolvedPackage newest = PublishPointer("4.47.1", NewerContract);
        Catalog.ResolveLatestVersionAsync(PointerId, false, null, true, null, Arg.Any<CancellationToken>()).Returns(newest);
        Catalog.ListVersionsAsync(PointerId, null, Arg.Any<CancellationToken>()).Returns([older.Version, newest.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());
        var interaction = new AnsweringNo();
        var catalogOptions = Microsoft.Extensions.Options.Options.Create(new WorkloadCatalogOptions());
        var install = new WorkloadInstallCommand(interaction, installer, Store, new WorkloadUpdateCommand(interaction, installer, Store, catalogOptions), catalogOptions,
            new WorkloadRuntimeIdentifierProvider());
        var root = new RootCommand();
        root.Subcommands.Add(install);

        Func<Task> act = () => root.Parse(["install", PointerId, "--exact"]).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });

        (await act.Should().ThrowAsync<GracefulException>()).Which.Message.Should().Be(WorkloadCompatibilityMessages.Declined);
        interaction.Prompts.Should().Equal("The latest version of the Example workload workload (4.47.1) requires a newer version of the Azure Functions CLI. Would you like to install Example workload 4.47.0 instead?");
        foreach ((string id, string version) in new[] { (PointerId, "4.47.0"), (PointerId, "4.47.1"), (ImplementationId, "4.47.0"), (ImplementationId, "4.47.1") })
        {
            Directory.Exists(Paths.GetInstallDirectory(id, version)).Should().BeFalse($"{id} {version} must not be installed");
        }

        await Store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("1.0.0", "1.5.0")]
    [InlineData("1.5.0", null)]
    public async Task FindUpdateFallback_OnlyOffersVersionsAboveTheInstalledOne(string installed, string? expected)
    {
        WorkloadEntry current = ExistingEntry("test.workload", installed);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v05 = Publish("0.5.0", Supported);
        ResolvedPackage v15 = Publish("1.5.0", Supported);
        ResolvedPackage v19 = Publish("1.9.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse(installed), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v05.Version, v15.Version, v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadFallback? fallback = await installer.FindUpdateFallbackAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false, WorkloadOwnershipKind.Explicit, TestContext.Current.CancellationToken);

        fallback.Should().Be(expected is null ? null : new WorkloadFallback("Test.Workload", "test.workload", "1.9.0", expected));
        await Catalog.DidNotReceive().DownloadAsync(v05, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().MoveExplicitOwnershipAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_OnlyCompatibleCandidateIsInAnOlderMajor_InstallsIt()
    {
        ResolvedPackage v1 = Publish("1.4.0", Supported);
        ResolvedPackage v2 = Publish("2.0.0", NewerContract);
        ResolvedPackage v21 = Publish("2.1.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v21);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version, v21.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.4.0", "an unpinned install has no major-version constraint");
        result.SkippedIncompatibleVersion.Should().Be("Installed Test.Workload 1.4.0. The latest version of the Test.Workload workload (2.1.0) requires a newer version of the Azure Functions CLI.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "2.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallFromPackage_ContentPackageWithoutAContractVersion_StillInstalls()
    {
        string nupkg = BuildContentNupkg(NoContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.Kind.Should().Be(WorkloadKind.Content);
        File.Exists(Path.Combine(Paths.GetInstallDirectory("Test.Workload", "1.0.0"), WorkloadMetadataReader.MetadataFileName)).Should().BeTrue();
    }

    [Fact]
    public async Task InstallFromPackage_ContentPackageWithAnUnlistedContractVersion_IsRefused()
    {
        string nupkg = BuildContentNupkg(NewerContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Reason.Should().Be(WorkloadCompatibilityMessages.NeedsNewerCliReason);
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task Install_ForceWithAnIncompatiblePackage_StillRejectsItAndChangesNothing()
    {
        string local = BuildManifestNupkg("3.0.0", NewerContract);
        ResolvedPackage v2 = Publish("2.0.0", NewerContract);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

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

    [Theory]
    [InlineData(null, true)]
    [InlineData(Supported, false)]
    public async Task InstallFromCatalog_InstalledCopyOfThePinnedVersion_IsReusedOnlyWhenItsAssemblyCarriesTheContract(string? installedAssemblyContract, bool downloads)
    {
        WorkloadEntry installed = ExistingEntry("Test.Workload", "1.0.0");
        Directory.CreateDirectory(Path.Combine(installed.PackageRoot, "tools", "any"));
        File.WriteAllText(Path.Combine(installed.PackageRoot, WorkloadMetadataReader.MetadataFileName), $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" }
            }
            """);
        WriteNuspec(installed.PackageRoot, "Test.Workload", "1.0.0", Supported);
        string installedAssembly = TestWorkloadAssembly.Write(Path.Combine(installed.PackageRoot, "tools", "any", "Test.dll"), installedAssemblyContract);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([installed]);
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", v1.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        await Catalog.Received(downloads ? 1 : 0).DownloadAsync(v1, Arg.Any<CancellationToken>());
        WorkloadAssemblyContract.Read(installedAssembly, WorkloadPackageTypes.Workload).Should().Be(new Version(1, 0), "the copy left installed carries the contract");
    }

    [Fact]
    public async Task InstallFromCatalog_InstalledNewestCopyIsIncompatible_FallsBackWithoutReusingIt()
    {
        WorkloadEntry installed = ExistingEntry("Test.Workload", "2.0.0");
        Directory.CreateDirectory(installed.PackageRoot);
        File.WriteAllText(Path.Combine(installed.PackageRoot, WorkloadMetadataReader.MetadataFileName), $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" }
            }
            """);
        WriteNuspec(installed.PackageRoot, "Test.Workload", "2.0.0", NewerContract);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([installed]);
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v2 = Publish("2.0.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be(
            "Installed Test.Workload 1.0.0. The latest version of the Test.Workload workload (2.0.0) requires a newer version of the Azure Functions CLI.");
        await Catalog.DidNotReceive().DownloadAsync(v2, Arg.Any<CancellationToken>());
        await Store.DidNotReceive().AddOwnershipAsync(
            Arg.Is<WorkloadEntry>(e => e.PackageVersion == "2.0.0"), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }
    [Fact]
    public async Task InstallFromCatalog_NewestUsesAnUnknownSchema_SkipsItUnpinnedAndFailsPinned()
    {
        const string futureSchema = "https://aka.ms/func-workloads/package/v3/schema.json";
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v2 = PublishNupkg("2.0.0", BuildRawManifestNupkg("2.0.0", futureSchema, Supported));
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadInstallResult unpinned = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> pinned = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        unpinned.Entry.PackageVersion.Should().Be("1.0.0");
        unpinned.SkippedIncompatibleVersion.Should().Be("Installed test.workload 1.0.0. The latest version of the test.workload workload (2.0.0) requires a newer version of the Azure Functions CLI.");
        (await pinned.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.InnerException.Should().BeOfType<UnsupportedWorkloadSchemaException>();
    }

    [Fact]
    public async Task InstallOlderCompatible_SkipsVersionsTheCallerExcludes_AndRethrowsWhenNoneFit()
    {
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v15 = Publish("1.5.0", Supported);
        ResolvedPackage v2 = Publish("2.0.0", NewerContract);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v15.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());
        var newestFailure = new IncompatibleWorkloadException("Test.Workload", "2.0.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));

        WorkloadInstallResult result = await installer.InstallOlderCompatibleAsync(
            "test.workload", v2.Version, v => v < v15.Version, newestFailure, source: null, includePrerelease: false, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> none = () => installer.InstallOlderCompatibleAsync(
            "test.workload", v2.Version, static _ => false, newestFailure, source: null, includePrerelease: false, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0", "1.5.0 is newer but outside the caller's range");
        result.SkippedIncompatibleVersion.Should().StartWith("Installed Test.Workload 1.0.0. ");
        (await none.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message.Should().Be(newestFailure.WithNoCompatibleVersion().Message);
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
        ResolvedPackage v2 = Publish("2.0.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, source, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", source, Arg.Any<CancellationToken>()).Returns([NuGetVersion.Parse("1.0.0"), v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false, WorkloadOwnershipKind.Logical,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().Be("Test.Workload 1.0.0 is the latest version that works with this CLI. The latest version of the Test.Workload workload (2.0.0) requires a newer version of the Azure Functions CLI.");
    }

    [Fact]
    public async Task Update_NewestIncompatible_InstallsOlderCompatibleCandidate()
    {
        WorkloadEntry current = ExistingEntry("test.workload", "1.0.0");
        Directory.CreateDirectory(current.PackageRoot);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage v15 = Publish("1.5.0", Supported);
        ResolvedPackage v19 = Publish("1.9.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v15.Version, v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeFalse();
        result.PreviousVersion.Should().Be("1.0.0");
        result.Entry.PackageVersion.Should().Be("1.5.0");
        result.SkippedIncompatibleVersion.Should().Be("Installed Test.Workload 1.5.0. The latest version of the Test.Workload workload (1.9.0) requires a newer version of the Azure Functions CLI.");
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
        ResolvedPackage v15 = Publish("1.5.0", "2.0");
        ResolvedPackage v19 = Publish("1.9.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.0.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v15.Version, v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().Be("Test.Workload 1.0.0 is the latest version that works with this CLI. The latest version of the Test.Workload workload (1.9.0) requires a newer version of the Azure Functions CLI.");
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
        ResolvedPackage v1 = Publish("1.0.0", Supported);
        ResolvedPackage v19 = Publish("1.9.0", NewerContract);
        Catalog.ResolveLatestVersionAsync("test.workload", false, NuGetVersion.Parse("1.5.0"), false, null, Arg.Any<CancellationToken>()).Returns(v19);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, NuGetVersion.Parse("1.5.0"), v19.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: false, allowMajor: false, WorkloadOwnershipKind.Explicit,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeTrue();
        result.Entry.Should().BeSameAs(current);
        result.SkippedIncompatibleVersion.Should().StartWith("Test.Workload 1.5.0 is the latest version that works with this CLI. ");
        await Catalog.DidNotReceive().DownloadAsync(v1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_InstalledPackageWithoutAContractVersion_IsReplacedByTheNewestVersion()
    {
        WorkloadEntry current = ExistingEntry("test.workload", "1.0.0-rc.2");
        Directory.CreateDirectory(current.PackageRoot);
        WriteNuspec(current.PackageRoot, "test.workload", "1.0.0-rc.2", NoContract);
        Store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current]);
        ResolvedPackage stable = Publish("1.0.0", Supported);
        Catalog.ResolveLatestVersionAsync("test.workload", Arg.Any<bool>(), NuGetVersion.Parse("1.0.0-rc.2"), false, null, Arg.Any<CancellationToken>()).Returns(stable);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader());

        WorkloadUpdateResult result = await installer.UpdateAsync(
            "test.workload", targetInstalledVersion: null, source: null, includePrerelease: null, allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.NoUpdateAvailable.Should().BeFalse();
        result.PreviousVersion.Should().Be("1.0.0-rc.2");
        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().BeNull();
    }

    private ResolvedPackage Publish(string version, string contract)
        => PublishNupkg(version, BuildManifestNupkg(version, contract));

    // Publishes a pointer whose RID package for win-x64 has the given contract version; the pointer itself has contract 1.0.
    private ResolvedPackage PublishPointer(string version, string implementationContract)
    {
        string pointer = BuildPointerNupkg(PointerId, version, $$"""{"win-x64":"{{ImplementationId}}"}""");
        string implementation = BuildRidImplementationNupkg(ImplementationId, version, "win-x64", contractVersion: implementationContract);
        ResolvedPackage pointerResolved = NewResolved(PointerId, version);
        ResolvedPackage implementationResolved = NewResolved(ImplementationId, version);
        Catalog.ResolveVersionAsync(PointerId, pointerResolved.Version, null, Arg.Any<CancellationToken>()).Returns(pointerResolved);
        Catalog.ResolveVersionAsync(ImplementationId, implementationResolved.Version, pointerResolved.Source.Source, Arg.Any<CancellationToken>()).Returns(implementationResolved);
        Catalog.DownloadAsync(pointerResolved, Arg.Any<CancellationToken>()).Returns(_ => File.OpenRead(pointer));
        Catalog.DownloadAsync(implementationResolved, Arg.Any<CancellationToken>()).Returns(_ => File.OpenRead(implementation));
        return pointerResolved;
    }

    private ResolvedPackage PublishNupkg(string version, string nupkg)
    {
        ResolvedPackage resolved = NewResolved("test.workload", version);
        Catalog.ResolveVersionAsync("test.workload", resolved.Version, null, Arg.Any<CancellationToken>()).Returns(resolved);
        Catalog.DownloadAsync(resolved, Arg.Any<CancellationToken>()).Returns(_ => File.OpenRead(nupkg));
        return resolved;
    }

    private string BuildManifestNupkg(string version, string contract, bool stampAssembly = true, string? assemblyContract = null)
        => BuildRawManifestNupkg(version, WorkloadManifestSchema.PackageManifestV1Schema, contract, stampAssembly, assemblyContract);

    // A package without a contract version (NoContract) was packed before the SDK wrote one, so its assembly has none either.
    private string BuildRawManifestNupkg(string version, string schema, string contract, bool stampAssembly = true, string? assemblyContract = null)
    {
        string manifest = $$"""
            {
              "$schema": "{{schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" }
            }
            """;
        return BuildNupkg(version: version, extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json")], contractVersion: contract,
            stampAssembly: stampAssembly && contract != NoContract, assemblyContract: assemblyContract);
    }

    // Content packages (host, workers, bundles) carry no contract in their assemblies; the CLI doesn't load their code.
    private string BuildContentNupkg(string contract)
    {
        string manifest = $$"""
            {
              "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
              "kind": "content"
            }
            """;
        return BuildNupkg(version: "1.0.0", tags: "kind:content", extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json")], contractVersion: contract, stampAssembly: false);
    }

    private static void WriteNuspec(string directory, string id, string version, string contract)
        => File.WriteAllText(Path.Combine(directory, $"{id}.nuspec"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{id}</id>
                <version>{version}</version>
                <authors>test</authors>
                <description>For tests.</description>
                <packageTypes><packageType name="{WorkloadPackageTypes.Workload}" version="{contract}" /></packageTypes>
              </metadata>
            </package>
            """);

    // A person at the console who answers n.
    private sealed class AnsweringNo : TestInteractionService
    {
        public override bool IsInteractive => true;

        public List<string> Prompts { get; } = [];

        public override Task<bool> ConfirmAsync(string prompt, bool defaultValue, bool whenInputUnavailable, CancellationToken cancellationToken = default)
        {
            Prompts.Add(prompt);
            return Task.FromResult(false);
        }
    }
}
