// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Packaging;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class WorkloadDeploymentServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("workload-lifecycle-").FullName;
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();
    private readonly IWorkloadMetadataReader _metadataReader = Substitute.For<IWorkloadMetadataReader>();
    private readonly IWorkloadPaths _paths;
    private readonly WorkloadDeploymentService _deploymentService;

    public WorkloadDeploymentServiceTests()
    {
        _paths = new WorkloadPathsOptions(Path.Combine(_root, ".azure-functions"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _deploymentService = new WorkloadDeploymentService(_paths, _store, _metadataReader, new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TryReuseExplicitAsync_InstalledPayload_ReturnsExistingEntry()
    {
        WorkloadEntry entry = Entry("example.workload", "1.0.0", explicitlyInstalled: true);
        entry.PackageRoot = Path.Combine(_root, "reused-payload");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);
        Directory.CreateDirectory(entry.PackageRoot);

        WorkloadInstallResult? result = await _deploymentService.TryReuseExplicitAsync(
            entry.PackageId, entry.PackageVersion, cancellationToken: TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result!.AlreadyInstalled.Should().BeTrue();
        result.Entry.Should().BeSameAs(entry);
        _metadataReader.DidNotReceiveWithAnyArgs().Read(default!);
    }

    [Fact]
    public async Task TryReuseExplicitAsync_MissingPackageRoot_Throws()
    {
        WorkloadEntry entry = Entry("example.workload", "1.0.0", explicitlyInstalled: true);
        entry.PackageRoot = string.Empty;
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);

        await FluentActions.Awaiting(() => _deploymentService.TryReuseExplicitAsync(entry.PackageId, entry.PackageVersion))
            .Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage($"Workload '{entry.PackageId}' version '{entry.PackageVersion}' has no package root.");
    }

    [Fact]
    public async Task TryReuseImplementationForUpdateAsync_MovesOwnershipAndDeletesOrphanedPayload()
    {
        LogicalPackage oldLogical = Logical("example.pointer", "1.0.0");
        LogicalPackage newLogical = Logical("example.pointer", "2.0.0");
        WorkloadEntry current = Entry("example.workload.win-x64", "1.0.0", logicalPackage: oldLogical);
        WorkloadEntry reusable = Entry("example.workload.win-x64", "2.0.0", runtimeIdentifier: "win-x64");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current, reusable], [reusable]);
        string currentPath = current.PackageRoot;
        string reusablePath = reusable.PackageRoot;
        Directory.CreateDirectory(currentPath);
        Directory.CreateDirectory(reusablePath);
        _metadataReader.Read(reusablePath).Returns(Metadata("win-x64"));
        _store.MoveLogicalOwnershipAsync(
                current.PackageId, current.PackageVersion, Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>())
            .Returns(call => new WorkloadOwnershipMoveResult(call.Arg<WorkloadEntry>(), PreviousEntryRemoved: true));

        WorkloadInstallResult? result =
            await _deploymentService.TryReuseImplementationForUpdateAsync(
                current, reusable.PackageId, reusable.PackageVersion, "win-x64", newLogical,
                TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result!.AlreadyInstalled.Should().BeFalse();
        result.Entry.LogicalPackage.Should().BeSameAs(newLogical);
        Directory.Exists(currentPath).Should().BeFalse();
        Directory.Exists(reusablePath).Should().BeTrue();
    }

    [Fact]
    public async Task TryReuseImplementationForUpdateAsync_LogicalOwnerReinstalledAfterRead_RetiresCurrentPayload()
    {
        LogicalPackage oldLogical = Logical("example.pointer", "1.0.0");
        LogicalPackage newLogical = Logical("example.pointer", "2.0.0");
        WorkloadEntry current = Entry("example.workload.win-x64", "1.0.0", logicalPackage: oldLogical);
        WorkloadEntry reusable = Entry("example.workload.win-x64", "2.0.0", runtimeIdentifier: "win-x64");

        // The caller read the owner while it was in a unique directory; another process has since moved it back.
        WorkloadEntry staleCurrent = Entry("example.workload.win-x64", "1.0.0", logicalPackage: oldLogical);
        staleCurrent.PackageRoot = current.PackageRoot + "_0123abcd";
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current, reusable], [reusable]);
        Directory.CreateDirectory(current.PackageRoot);
        Directory.CreateDirectory(reusable.PackageRoot);
        _metadataReader.Read(reusable.PackageRoot).Returns(Metadata("win-x64"));
        _store.MoveLogicalOwnershipAsync(
                current.PackageId, current.PackageVersion, Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>())
            .Returns(call => new WorkloadOwnershipMoveResult(call.Arg<WorkloadEntry>(), PreviousEntryRemoved: true));

        WorkloadInstallResult? result = await _deploymentService.TryReuseImplementationForUpdateAsync(
            staleCurrent, reusable.PackageId, reusable.PackageVersion, "win-x64", newLogical, TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        Directory.Exists(current.PackageRoot).Should().BeFalse("the owner's current payload is retired, not only the stale path");
        Directory.Exists(reusable.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task TryReuseImplementationAsync_AttachingOwnership_PreservesAllEntryFields()
    {
        LogicalPackage logicalPackage = Logical("example.pointer", "1.0.0");
        WorkloadEntry existing = CompleteEntry();
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([existing]);
        string installPath = existing.PackageRoot;
        Directory.CreateDirectory(installPath);
        _metadataReader.Read(installPath).Returns(Metadata(existing.RuntimeIdentifier!));
        _store.AddOwnershipAsync(Arg.Any<WorkloadEntry>(), WorkloadOwnershipKind.Logical, Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<WorkloadEntry>());

        WorkloadInstallResult? result = await _deploymentService.TryReuseImplementationAsync(
            existing.PackageId, existing.PackageVersion, existing.RuntimeIdentifier!, logicalPackage,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result!.Entry.Should().BeEquivalentTo(CompleteEntry(logicalPackage));
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstall_PreservesIncomingFieldsAndExistingOwnership()
    {
        LogicalPackage logicalPackage = Logical("example.pointer", "1.0.0");
        WorkloadEntry existing = CompleteEntry(logicalPackage);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([existing]);
        EntryPointSpec entryPoint = new() { AssemblyPath = "New.dll", Type = "New.Type" };
        WorkloadMetadata metadata = new()
        {
            Schema = WorkloadManifestSchema.PackageManifestV1Schema,
            Kind = WorkloadKind.Workload,
            EntryPoint = entryPoint,
            RuntimeIdentifier = "win-x64",
            TemplateRoot = "templates/new",
            DisplayName = "New display name",
            Description = "New description.",
        };
        _metadataReader.Read(Arg.Any<string>()).Returns(metadata);
        const string packageId = "example.workload.win-x64";
        const string version = "1.0.0";
        const string source = "https://new.example.test/v3/index.json";
        WorkloadPackageIdentity identity = new(
            packageId, version, [WorkloadPackageTypes.RuntimeIdentifierPackage], ["new-alias"], ["win-x64"], "Nuspec title", "Nuspec description");
        InspectedWorkloadPackage package = new(
            BuildPackage(packageId, version), identity, metadata, WorkloadPackageRole.RuntimeIdentifierImplementation);

        WorkloadInstallResult result = await _deploymentService.InstallAsync(
            package, source, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        WorkloadEntry expected = new()
        {
            PackageId = packageId,
            PackageVersion = version,
            PackageRoot = _paths.GetInstallDirectory(packageId, version),
            Kind = WorkloadKind.Workload,
            Aliases = ["new-alias"],
            DisplayName = metadata.DisplayName,
            Description = metadata.Description,
            Source = source,
            RuntimeIdentifier = metadata.RuntimeIdentifier,
            TemplateRoot = metadata.TemplateRoot,
            IsImplicitlyInstalled = false,
            LogicalPackage = logicalPackage,
            InstallRefCount = existing.InstallRefCount + 1,
            EntryPoint = entryPoint,
        };
        result.Entry.Should().BeEquivalentTo(expected);
        await _store.Received(1).SaveWorkloadAsync(result.Entry, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallAsync_ExistingEntryMissingPackageRoot_Throws()
    {
        WorkloadEntry existing = CompleteEntry();
        existing.PackageRoot = string.Empty;
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([existing]);
        const string packageId = "example.workload.win-x64";
        const string version = "1.0.0";
        WorkloadMetadata metadata = Metadata("win-x64");
        WorkloadPackageIdentity identity = new(
            packageId, version, [WorkloadPackageTypes.RuntimeIdentifierPackage], ["example"], ["win-x64"], null, null);
        InspectedWorkloadPackage package = new(
            BuildPackage(packageId, version), identity, metadata, WorkloadPackageRole.RuntimeIdentifierImplementation);

        await FluentActions.Awaiting(() => _deploymentService.InstallAsync(
                package, "https://example.test/v3/index.json", WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false))
            .Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage($"Workload '{packageId}' version '{version}' has no package root.");
    }

    [Fact]
    public async Task TryReuseImplementationAsync_InvalidInstalledMetadata_DoesNotReuse()
    {
        WorkloadEntry reusable = Entry("example.workload.win-x64", "1.0.0", runtimeIdentifier: "win-x64");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([reusable]);
        string installPath = reusable.PackageRoot;
        Directory.CreateDirectory(installPath);
        _metadataReader.Read(installPath).Throws(new InvalidWorkloadException("invalid manifest"));

        WorkloadInstallResult? result = await _deploymentService.TryReuseImplementationAsync(
            reusable.PackageId, reusable.PackageVersion, "win-x64", Logical("example.pointer", "1.0.0"),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deployment_ReplacementExtractsAllPayloadExceptNuGetBookkeeping(bool update)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)),
            _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        InspectedWorkloadPackage package = Package(update ? "2.0.0" : "1.0.0", TemplateMetadata(null));
        string[] excluded =
        [
            "[Content_Types].xml", ".signature.p7s",
            "_rels/custom.xml", "_RELS/nested/relationships.xml", @"_rels\nested\windows.xml",
            "payload/../_rels/normalized.xml",
            "package/services/metadata/core-properties/extra.PSMDCP",
        ];
        string[] payload =
        [
            "README.md", "LICENSE", "extra.NUSPEC", "content/templates/function.txt", "build/custom.targets",
            "assets/library.nuspec", "assets/[Content_Types].xml", "assets/.signature.p7s",
            "assets/_rels/data.xml", "_rels-other/data.xml", "other.psmdcp",
            "package/services/metadata/core-properties/readme.txt",
        ];
        using (ZipArchive archive = ZipFile.Open(package.Path, ZipArchiveMode.Update))
        {
            archive.CreateEntry("empty/");
            archive.CreateEntry(@"windows-empty\");
            archive.CreateEntry("empty-parent/child/");
            archive.CreateEntry("content/");
            foreach (string path in excluded.Concat(payload))
            {
                using StreamWriter writer = new(archive.CreateEntry(path).Open());
                writer.Write(path);
            }
        }

        WorkloadEntry entry = update
            ? await deployment.UpdateAsync(
                installed.Entry, package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null,
                cancellationToken: TestContext.Current.CancellationToken)
            : (await deployment.InstallAsync(
                package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                cancellationToken: TestContext.Current.CancellationToken)).Entry;

        string installPath = entry.PackageRoot;
        Directory.Exists(installed.Entry.PackageRoot).Should().BeFalse();
        string[] extracted = [.. Directory.EnumerateFiles(installPath, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(installPath, path).Replace('\\', '/'))];
        extracted.Should().BeEquivalentTo(payload.Concat(["workload.json", "example.workload.nuspec"]));
        foreach (string path in payload)
        {
            File.ReadAllText(Path.Combine(installPath, path)).Should().Be(path);
        }

        Directory.Exists(Path.Combine(installPath, "_rels")).Should().BeFalse();
        Directory.Exists(Path.Combine(installPath, "empty")).Should().BeFalse();
        Directory.Exists(Path.Combine(installPath, "windows-empty")).Should().BeFalse();
        Directory.Exists(Path.Combine(installPath, "empty-parent")).Should().BeFalse();
        entry.TemplateRoot.Should().BeNull();
    }

    [Theory]
    [InlineData(false, "templates/initial", "templates/updated")]
    [InlineData(true, "templates/initial", "templates/reinstalled")]
    [InlineData(false, "templates/initial", null)]
    [InlineData(true, "templates/initial", null)]
    [InlineData(false, null, "templates/updated")]
    [InlineData(true, null, "templates/reinstalled")]
    public async Task Deployment_PersistsTemplateRootOnInstallAndReplacement(bool reinstall, string? initialRoot, string? newRoot)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadMetadata initialMetadata = TemplateMetadata(initialRoot);
        InspectedWorkloadPackage initial = Package("1.0.0", initialMetadata, includeTemplates: true);
        WorkloadInstallResult installed = await deployment.InstallAsync(
            initial, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken))
            .Should().ContainSingle().Which.TemplateRoot.Should().Be(initialRoot);
        string initialPath = _paths.GetInstallDirectory(initial.Identity.PackageId, initial.Identity.Version);
        if (initialRoot is not null)
        {
            File.ReadAllText(Path.Combine(initialPath, initialRoot, "template.txt")).Should().Be("1.0.0");
        }

        WorkloadMetadata newMetadata = TemplateMetadata(newRoot);
        InspectedWorkloadPackage replacement = Package(reinstall ? "1.0.0" : "2.0.0", newMetadata, includeTemplates: true);

        if (reinstall)
        {
            await deployment.InstallAsync(
                replacement, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            await deployment.UpdateAsync(
                installed.Entry, replacement, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        WorkloadEntry persisted = (await store.GetWorkloadsAsync(
            TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        persisted.TemplateRoot.Should().Be(newRoot);
        persisted.PackageVersion.Should().Be(replacement.Identity.Version);
        string replacementPath = persisted.PackageRoot;
        Directory.Exists(initialPath).Should().BeFalse();
        if (newRoot is not null)
        {
            File.ReadAllText(Path.Combine(replacementPath, newRoot, "template.txt")).Should().Be(replacement.Identity.Version);
        }

        if (initialRoot is not null)
        {
            Directory.Exists(Path.Combine(replacementPath, initialRoot)).Should().BeFalse();
        }
    }

    [Theory]
    [InlineData(false, "templates/../../escaped.txt")]
    [InlineData(true, "templates/../../escaped.txt")]
    [InlineData(false, @"templates\..\..\escaped.txt")]
    [InlineData(true, @"templates\..\..\escaped.txt")]
    [InlineData(false, "docs/../../escaped.txt")]
    [InlineData(true, "docs/../../escaped.txt")]
    [InlineData(false, "_rels/../../escaped.txt")]
    [InlineData(true, "_rels/../../escaped.txt")]
    public async Task Deployment_PackageEntryEscapesStaging_LeavesExistingInstallIntact(bool update, string entryPath)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true),
            _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        byte[] before = await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken);
        InspectedWorkloadPackage package = Package(update ? "2.0.0" : "1.0.0", TemplateMetadata("templates"));
        using (ZipArchive archive = ZipFile.Open(package.Path, ZipArchiveMode.Update))
        {
            using StreamWriter writer = new(archive.CreateEntry(entryPath).Open());
            writer.Write("escaped");
        }

        Func<Task> action = update
            ? () => deployment.UpdateAsync(installed.Entry, package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null)
            : () => deployment.InstallAsync(package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true);

        await action.Should().ThrowExactlyAsync<InvalidWorkloadException>().WithMessage("*outside*install directory*");
        (await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken)).Should().Equal(before);
        string initialPath = _paths.GetInstallDirectory(installed.Entry.PackageId, installed.Entry.PackageVersion);
        File.ReadAllText(Path.Combine(initialPath, "templates", "template.txt")).Should().Be("1.0.0");
        Directory.EnumerateFiles(_paths.WorkloadsRoot, "escaped.txt", SearchOption.AllDirectories).Should().BeEmpty();
        Directory.EnumerateDirectories(Path.GetDirectoryName(initialPath)!, "*.staging-*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deployment_InvalidTemplateRoot_DoesNotMutateRegistry(bool update)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        InspectedWorkloadPackage initial = Package("1.0.0", TemplateMetadata("templates"));
        WorkloadInstallResult installed = await deployment.InstallAsync(
            initial, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        byte[] before = await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken);
        InspectedWorkloadPackage invalid = Package("2.0.0", TemplateMetadata("../templates"));

        Func<Task> action = update
            ? () => deployment.UpdateAsync(installed.Entry, invalid, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null)
            : () => deployment.InstallAsync(invalid, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false);

        await action.Should().ThrowExactlyAsync<InvalidWorkloadException>().WithMessage("*templateRoot*");
        (await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken)).Should().Equal(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deployment_ChangedTemplateRootSinceInspection_DoesNotMutateRegistry(bool update)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/original")),
            _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        byte[] before = await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken);
        InspectedWorkloadPackage package = Package("2.0.0", TemplateMetadata("templates/actual"));
        InspectedWorkloadPackage changed = package with { Metadata = TemplateMetadata("templates/inspected") };
        Func<Task> action = update
            ? () => deployment.UpdateAsync(installed.Entry, changed, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null)
            : () => deployment.InstallAsync(changed, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false);

        await action.Should().ThrowExactlyAsync<InvalidWorkloadException>().WithMessage("*changed*");

        (await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken)).Should().Equal(before);
        Directory.Exists(_paths.GetInstallDirectory(package.Identity.PackageId, package.Identity.Version)).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("templates/stale")]
    public async Task InstallAsync_DifferentRegistryTemplateRoot_ReusesInstalledPayload(string? registeredRoot)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        InspectedWorkloadPackage package = Package("1.0.0", TemplateMetadata("templates/current"));
        await deployment.InstallAsync(
            package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        await store.SaveWorkloadAsync(new WorkloadEntry
        {
            PackageId = package.Identity.PackageId,
            PackageVersion = package.Identity.Version,
            TemplateRoot = registeredRoot,
        }, TestContext.Current.CancellationToken);
        byte[] before = await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken);
        string payloadPath = Path.Combine(_paths.GetInstallDirectory(package.Identity.PackageId, package.Identity.Version), "existing-payload.txt");
        File.WriteAllText(payloadPath, "preserve");

        WorkloadInstallResult result = await deployment.InstallAsync(
            package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.AlreadyInstalled.Should().BeTrue();
        (await File.ReadAllBytesAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken)).Should().Equal(before);
        File.ReadAllText(payloadPath).Should().Be("preserve");
    }

    [Fact]
    public async Task TryReuseImplementationAsync_MissingPackageRoot_Throws()
    {
        WorkloadEntry reusable = Entry("example.workload.win-x64", "1.0.0", runtimeIdentifier: "win-x64");
        reusable.PackageRoot = string.Empty;
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([reusable]);

        await FluentActions.Awaiting(() => _deploymentService.TryReuseImplementationAsync(
                reusable.PackageId, reusable.PackageVersion, reusable.RuntimeIdentifier!, Logical("example.pointer", "1.0.0")))
            .Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage($"Workload '{reusable.PackageId}' version '{reusable.PackageVersion}' has no package root.");
    }

    [Fact]
    public async Task GetUpdateTargetAsync_LogicalOwnership_SelectsHighestLogicalVersion()
    {
        WorkloadEntry older = Entry("example.workload.win-x64", "7.0.0", logicalPackage: Logical("example.pointer", "1.0.0"));
        WorkloadEntry newer = Entry("example.workload.win-x64", "3.0.0", logicalPackage: Logical("example.pointer", "2.0.0"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([older, newer]);

        WorkloadEntry result =
            await _deploymentService.GetUpdateTargetAsync(
                "example.pointer", targetInstalledVersion: null, WorkloadOwnershipKind.Logical,
                cancellationToken: TestContext.Current.CancellationToken);

        result.Should().BeSameAs(newer);
    }

    [Fact]
    public async Task UninstallAsync_FinalOwnershipRemoved_DeletesPayload()
    {
        WorkloadEntry entry = Entry("example.workload", "1.0.0", explicitlyInstalled: true);
        string installPath = entry.PackageRoot;
        Directory.CreateDirectory(installPath);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _store.RemoveOwnershipAsync(
                entry.PackageId, entry.PackageVersion, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>())
            .Returns(new WorkloadOwnershipRemovalResult(OwnershipRemoved: true, EntryRemoved: true, Entry: entry));

        bool removed = await _deploymentService.UninstallAsync(
            entry.PackageId, entry.PackageVersion, WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken);

        removed.Should().BeTrue();
        Directory.Exists(installPath).Should().BeFalse();
    }

    [Fact]
    public async Task UninstallAsync_RemovedEntryMissing_Throws()
    {
        _store.RemoveOwnershipAsync("pkg", "1.0.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>())
            .Returns(new WorkloadOwnershipRemovalResult(true, true, null));

        await FluentActions.Awaiting(() => _deploymentService.UninstallAsync("pkg", "1.0.0", WorkloadOwnershipKind.Explicit))
            .Should().ThrowExactlyAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task UninstallAsync_RemovedEntryHasNoPackageRoot_Throws()
    {
        WorkloadEntry entry = Entry("pkg", "1.0.0", explicitlyInstalled: true);
        entry.PackageRoot = string.Empty;
        _store.RemoveOwnershipAsync(entry.PackageId, entry.PackageVersion, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>())
            .Returns(new WorkloadOwnershipRemovalResult(true, true, entry));

        await FluentActions.Awaiting(() => _deploymentService.UninstallAsync(entry.PackageId, entry.PackageVersion, WorkloadOwnershipKind.Explicit))
            .Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage($"Workload '{entry.PackageId}' version '{entry.PackageVersion}' has no package root.");
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstallWhileInstalledAssemblyIsLoaded_CommitsNewDirectory()
    {
        string home = Directory.CreateTempSubdirectory("workload-loaded-").FullName;
        WorkloadPathsOptions paths = new(Path.Combine(home, ".azure-functions"));
        WorkloadStore store = new(paths);
        WorkloadDeploymentService deployment = new(paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/initial"), includeTemplates: true),
            _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string previousPath = installed.Entry.PackageRoot;
        string packageDirectory = Path.GetDirectoryName(previousPath)!;
        string loadedAssemblyPath = Path.Combine(previousPath, "Loaded.dll");
        File.Copy(typeof(NuGetVersion).Assembly.Location, loadedAssemblyPath);
        StrongBox<AssemblyLoadContext?> loadContext = new(LoadAssembly(loadedAssemblyPath));
        WeakReference unloaded;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                FluentActions.Invoking(() => File.Delete(loadedAssemblyPath))
                    .Should().Throw<UnauthorizedAccessException>("the reinstall must run while Windows holds the assembly lock");
            }

            WorkloadInstallResult result = await deployment.InstallAsync(
                Package("1.0.0", TemplateMetadata("templates/reinstalled"), includeTemplates: true),
                _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                cancellationToken: TestContext.Current.CancellationToken);

            result.AlreadyInstalled.Should().BeFalse();
            result.Entry.PackageRoot.Should().NotBe(previousPath);
            WorkloadInstallDirectory.IsValidFor("1.0.0", Path.GetFileName(result.Entry.PackageRoot)).Should().BeTrue();
            File.ReadAllText(Path.Combine(result.Entry.PackageRoot, "templates", "reinstalled", "template.txt")).Should().Be("1.0.0");
            WorkloadEntry persisted = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
            persisted.PackageRoot.Should().Be(result.Entry.PackageRoot);
            persisted.TemplateRoot.Should().Be("templates/reinstalled");
            Directory.Exists(previousPath).Should().BeFalse("the unreferenced previous install is moved aside even while loaded");
        }
        finally
        {
            unloaded = Unload(loadContext);
        }

        for (int attempt = 0; unloaded.IsAlive && attempt < 10; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        unloaded.IsAlive.Should().BeFalse("the assembly must be unloaded before checking deferred cleanup");
        (await deployment.UninstallAsync("example.workload", "1.0.0", WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken)).Should().BeTrue();
        Directory.EnumerateDirectories(packageDirectory).Should().BeEmpty("a later change deletes trash once nothing holds it open");
        Directory.Delete(home, recursive: true);
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstall_RetiresOnlyDirectoriesItOwns()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string packageDirectory = Path.GetDirectoryName(installed.Entry.PackageRoot)!;
        string staleStaging = CreateDirectoryWithFile(packageDirectory, WorkloadInstallDirectory.CreateStagingName());
        Directory.SetLastWriteTimeUtc(staleStaging, DateTime.UtcNow.AddDays(-2));
        string userStaging = CreateDirectoryWithFile(packageDirectory, ".staging-user-data");
        Directory.SetLastWriteTimeUtc(userStaging, DateTime.UtcNow.AddDays(-2));
        string leftoverUnique = CreateDirectoryWithFile(packageDirectory, WorkloadInstallDirectory.CreateUniqueName("1.0.0"));
        File.WriteAllText(FileWorkloadUsageLeases.GetLeasePath(leftoverUnique), string.Empty);
        CreateDirectoryWithFile(packageDirectory, WorkloadInstallDirectory.CreateTrashName());
        string[] kept =
        [
            CreateDirectoryWithFile(packageDirectory, ".staging-active"),
            CreateDirectoryWithFile(packageDirectory, "notes"),
            CreateDirectoryWithFile(packageDirectory, "1.0.0_backup"),

            // Generated name shapes without the CLI's ownership proof may be user content.
            userStaging,
            CreateDirectoryWithFile(packageDirectory, ".trash-user-data"),
            CreateDirectoryWithFile(packageDirectory, "2.0.0_1234abcd"),

            // Unregistered version directories may be an older CLI's install in progress.
            CreateDirectoryWithFile(packageDirectory, "2.0.0"),
        ];

        WorkloadInstallResult result = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(installed.Entry.PackageRoot).Should().BeFalse("the registry recorded the replaced install, so it is retired");
        Directory.EnumerateDirectories(packageDirectory).Should().BeEquivalentTo([.. kept, result.Entry.PackageRoot]);
        Directory.EnumerateFiles(packageDirectory).Should().BeEquivalentTo(
            [FileWorkloadUsageLeases.GetLeasePath(result.Entry.PackageRoot), FileWorkloadUsageLeases.GetLeasePath(installed.Entry.PackageRoot)]);
    }

    [Fact]
    public async Task UpdateAsync_TargetVersionAlreadyInstalled_RetiresItsPreviousPayload()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult current = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        WorkloadInstallResult target = await deployment.InstallAsync(
            Package("1.1.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        WorkloadEntry updated = await deployment.UpdateAsync(
            current.Entry, Package("1.1.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null,
            cancellationToken: TestContext.Current.CancellationToken);

        updated.PackageRoot.Should().NotBe(target.Entry.PackageRoot);
        Directory.EnumerateDirectories(Path.GetDirectoryName(updated.PackageRoot)!).Should().Equal(updated.PackageRoot);
    }

    [Fact]
    public async Task Uninstall_AfterLeasedVersionDirectoryWasReleased_RetiresIt()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string versionDirectory = installed.Entry.PackageRoot;
        FileWorkloadUsageLeases otherProcess = new();
        (await otherProcess.AcquireAsync(versionDirectory, TestContext.Current.CancellationToken)).Should().BeTrue();
        WorkloadInstallResult replaced = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Directory.Exists(versionDirectory).Should().BeTrue("another process still uses it");
        otherProcess.Dispose();

        (await deployment.UninstallAsync(replaced.Entry.PackageId, replaced.Entry.PackageVersion, WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken)).Should().BeTrue();

        Directory.EnumerateDirectories(Path.GetDirectoryName(versionDirectory)!).Should().BeEmpty(
            "the deferred retirement is recorded, so a later change reclaims the released directory");
        Directory.EnumerateFiles(Path.GetDirectoryName(versionDirectory)!, WorkloadInstallDirectory.RetireMarkerPrefix + "*").Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstallWhileAnotherProcessLeasesInstall_KeepsItUntilReleased()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/initial"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        string previousPath = installed.Entry.PackageRoot;

        // A separate lease holder stands in for another process, such as a running 'func start'.
        FileWorkloadUsageLeases otherProcess = new();
        (await otherProcess.AcquireAsync(previousPath, TestContext.Current.CancellationToken)).Should().BeTrue();

        WorkloadInstallResult first = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/first"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken);
        WorkloadInstallResult second = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/second"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken);

        File.ReadAllText(Path.Combine(previousPath, "templates", "initial", "template.txt")).Should().Be("1.0.0");
        first.Entry.PackageRoot.Should().NotBe(previousPath);
        second.Entry.PackageRoot.Should().NotBe(previousPath, "a leased version directory is not reused");
        Directory.Exists(first.Entry.PackageRoot).Should().BeFalse("an unleased replaced install is still retired");

        otherProcess.Dispose();
        await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/third"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken);

        WorkloadEntry persisted = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        persisted.PackageRoot.Should().Be(previousPath, "the released version directory is retired and then reused");
        File.ReadAllText(Path.Combine(persisted.PackageRoot, "templates", "third", "template.txt")).Should().Be("1.0.0");
        Directory.EnumerateDirectories(Path.GetDirectoryName(previousPath)!).Should().Equal(previousPath);
    }

    [Fact]
    public async Task UpdateAsync_ThisProcessLeasesReplacedInstall_RetiresIt()
    {
        WorkloadStore store = new(_paths);
        FileWorkloadUsageLeases leases = new();
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), leases);
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        (await leases.AcquireAsync(installed.Entry.PackageRoot, TestContext.Current.CancellationToken)).Should().BeTrue();

        WorkloadEntry updated = await deployment.UpdateAsync(
            installed.Entry, Package("2.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(installed.Entry.PackageRoot).Should().BeFalse("the process changing a workload stops using the version it replaces");
        Directory.Exists(updated.PackageRoot).Should().BeTrue();
        leases.Dispose();
    }

    [Theory]
    [InlineData("install")]
    [InlineData("update")]
    [InlineData("uninstall")]
    public async Task Mutation_RegistryLockedByAnotherProcess_LeavesInstallUnchanged(string operation)
    {
        WorkloadStore store = new(_paths);
        WorkloadInstallResult installed = await new WorkloadDeploymentService(
                _paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases())
            .InstallAsync(
                Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
                logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        string packageDirectory = Path.GetDirectoryName(installed.Entry.PackageRoot)!;
        byte[] registryBefore = await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken);
        FileWorkloadRegistryLock busyLock = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));
        WorkloadDeploymentService blocked = new(_paths, new WorkloadStore(_paths, busyLock), new WorkloadMetadataReader(), busyLock, new FileWorkloadUsageLeases());
        using FileStream held = new(_paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Func<Task> act = operation switch
        {
            "install" => () => blocked.InstallAsync(
                Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
                logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken),
            "update" => () => blocked.UpdateAsync(
                installed.Entry, Package("2.0.0", TemplateMetadata("templates"), includeTemplates: true), _root,
                WorkloadOwnershipKind.Explicit, logicalPackage: null, cancellationToken: TestContext.Current.CancellationToken),
            _ => () => blocked.UninstallAsync(
                installed.Entry.PackageId, installed.Entry.PackageVersion, WorkloadOwnershipKind.Explicit,
                TestContext.Current.CancellationToken),
        };

        await act.Should().ThrowExactlyAsync<WorkloadBusyException>();

        (await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken)).Should().Equal(registryBefore);
        Directory.EnumerateDirectories(packageDirectory).Should().Equal(installed.Entry.PackageRoot);
        File.ReadAllText(Path.Combine(installed.Entry.PackageRoot, "templates", "template.txt")).Should().Be("1.0.0");
    }

    [Fact]
    public async Task InstallAsync_ConcurrentForcedReinstalls_CommitOneCompleteInstall()
    {
        WorkloadStore store = new(_paths);
        await new WorkloadDeploymentService(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases()).InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/initial"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        InspectedWorkloadPackage[] packages = [.. new[] { "templates/first", "templates/second" }.Select(templateRoot =>
        {
            InspectedWorkloadPackage package = Package("1.0.0", TemplateMetadata(templateRoot), includeTemplates: true);
            string copy = Path.Combine(_root, $"{Guid.NewGuid():N}.nupkg");
            File.Copy(package.Path, copy);
            return package with { Path = copy };
        })];

        // Separate services and stores on worker threads model two CLI processes sharing the workload home.
        await Task.WhenAll(packages.Select(package => Task.Run(
            () => new WorkloadDeploymentService(
                    _paths, new WorkloadStore(_paths), new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases())
                .InstallAsync(
                    package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                    cancellationToken: TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken)));

        WorkloadEntry persisted = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        persisted.TemplateRoot.Should().BeOneOf("templates/first", "templates/second");
        File.ReadAllText(Path.Combine(persisted.PackageRoot, persisted.TemplateRoot!, "template.txt")).Should().Be("1.0.0");
        Directory.EnumerateDirectories(Path.GetDirectoryName(persisted.PackageRoot)!).Should().Equal(persisted.PackageRoot);
    }

    [Fact]
    public async Task Cleanup_EntryLostInstallDirectoryToOlderCli_KeepsUniquePayloadUntilReinstalled()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        WorkloadInstallResult forced = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);
        string uniquePath = forced.Entry.PackageRoot;

        // An older CLI that doesn't know installDirectory drops it when it saves the registry.
        JsonNode registry = JsonNode.Parse(await File.ReadAllTextAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken))!;
        registry["workloads"]![0]!.AsObject().Remove("installDirectory").Should().BeTrue();
        await File.WriteAllTextAsync(_paths.WorkloadRegistryPath, registry.ToJsonString(), TestContext.Current.CancellationToken);
        (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.PackageRoot.Should().NotBe(uniquePath, "the test must reproduce the dropped field");

        await deployment.InstallAsync(
            Package("2.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(uniquePath).Should().BeTrue("the payload of an entry that resolves to a missing directory is kept");

        WorkloadInstallResult repaired = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(uniquePath).Should().BeFalse("once a reinstall repairs the entry, the old payload is reclaimed");
        Directory.Exists(repaired.Entry.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task InstallAsync_PlacementFailsPartway_RemovesPartialDirectory()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks moving a directory that contains an open file.");
        WorkloadStore store = new(_paths);
        WorkloadMetadataReader realReader = new();
        WorkloadInstallResult installed = await new WorkloadDeploymentService(
                _paths, store, realReader, new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases())
            .InstallAsync(
                Package("1.0.0", TemplateMetadata("templates/initial"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
                logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        byte[] registryBefore = await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken);
        List<FileStream> openFiles = [];
        IWorkloadMetadataReader lockingReader = Substitute.For<IWorkloadMetadataReader>();
        lockingReader.Read(Arg.Any<string>()).Returns(call =>
        {
            string path = call.Arg<string>();
            if (Path.GetFileName(path).StartsWith(WorkloadInstallDirectory.StagingPrefix, StringComparison.Ordinal))
            {
                // Holding a staged file open makes the directory move fall back to copying, and the copy then fails.
                openFiles.Add(new FileStream(Path.Combine(path, "templates", "reinstalled", "template.txt"), FileMode.Open, FileAccess.Read, FileShare.None));
            }

            return realReader.Read(path);
        });
        WorkloadDeploymentService deployment = new(_paths, store, lockingReader, new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        try
        {
            Func<Task> act = () => deployment.InstallAsync(
                Package("1.0.0", TemplateMetadata("templates/reinstalled"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
                logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<IOException>();
        }
        finally
        {
            openFiles.ForEach(file => file.Dispose());
        }

        (await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken)).Should().Equal(registryBefore);
        Directory.EnumerateDirectories(Path.GetDirectoryName(installed.Entry.PackageRoot)!)
            .Where(directory => !Path.GetFileName(directory).StartsWith(WorkloadInstallDirectory.StagingPrefix, StringComparison.Ordinal))
            .Should().Equal(installed.Entry.PackageRoot);
    }

    [Fact]
    public async Task UpdateAsync_SourceReinstalledAfterTargetWasRead_RetiresCurrentSourcePayload()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        WorkloadEntry staleSource = (await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken)).Entry;

        // Another process force-reinstalls the source after the update read it, moving it back to the version directory.
        WorkloadEntry currentSource = (await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken)).Entry;
        currentSource.PackageRoot.Should().NotBe(staleSource.PackageRoot);

        WorkloadEntry updated = await deployment.UpdateAsync(
            staleSource, Package("2.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.EnumerateDirectories(Path.GetDirectoryName(updated.PackageRoot)!).Should().Equal(updated.PackageRoot);
    }

    [Fact]
    public async Task InstallAsync_VersionDirectory_KeepsOwnershipMarkerUntilCommitSucceeds()
    {
        bool markerDuringCommit = false;
        string markerPath = string.Empty;
        ObservingStore store = new(_paths, () => markerDuringCommit = File.Exists(markerPath));
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        markerPath = Path.Combine(Path.GetDirectoryName(_paths.GetInstallDirectory("example.workload", "1.0.0"))!, WorkloadInstallDirectory.RetireMarkerPrefix + "1.0.0");

        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        markerDuringCommit.Should().BeTrue("a crash before the registry write must leave ownership proof for later cleanup");
        File.Exists(markerPath).Should().BeFalse("the committed directory is registered, so it no longer needs the marker");
        Directory.Exists(installed.Entry.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task InstallAsync_VersionDirectoryCommitFails_RemovesDirectoryAndMarker()
    {
        ObservingStore store = new(_paths, () => throw new IOException("disk full"));
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        string versionDirectory = _paths.GetInstallDirectory("example.workload", "1.0.0");

        Func<Task> act = () => deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IOException>();
        Directory.Exists(versionDirectory).Should().BeFalse();
        File.Exists(Path.Combine(Path.GetDirectoryName(versionDirectory)!, WorkloadInstallDirectory.RetireMarkerPrefix + "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallAsync_MarkedVersionDirectory_ReusesIt()
    {
        WorkloadDeploymentService deployment = new(_paths, new WorkloadStore(_paths), new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        string versionDirectory = _paths.GetInstallDirectory("example.workload", "1.0.0");
        string packageDirectory = Path.GetDirectoryName(versionDirectory)!;
        CreateDirectoryWithFile(packageDirectory, "1.0.0");
        File.WriteAllText(Path.Combine(packageDirectory, WorkloadInstallDirectory.RetireMarkerPrefix + "1.0.0"), string.Empty);

        WorkloadInstallResult result = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageRoot.Should().Be(versionDirectory);
        File.Exists(Path.Combine(versionDirectory, "file.txt")).Should().BeFalse("the marked leftover was replaced");
    }

    [Fact]
    public async Task UpdateAsync_VersionDirectory_MarkedForRetirementBeforeCommit()
    {
        bool observe = false;
        bool markerDuringCommit = false;
        string markerPath = string.Empty;
        ObservingStore store = new(_paths, () => markerDuringCommit |= observe && File.Exists(markerPath));
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult current = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        markerPath = Path.Combine(Path.GetDirectoryName(current.Entry.PackageRoot)!, WorkloadInstallDirectory.RetireMarkerPrefix + "1.0.0");
        observe = true;

        await deployment.UpdateAsync(current.Entry, Package("1.1.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, cancellationToken: TestContext.Current.CancellationToken);

        markerDuringCommit.Should().BeTrue("a crash after the registry write must leave ownership proof for the replaced directory");
        Directory.Exists(current.Entry.PackageRoot).Should().BeFalse();
        File.Exists(markerPath).Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_CommitFails_LeavesRegisteredDirectoryUnmarked()
    {
        bool fail = false;
        ObservingStore store = new(_paths, () =>
        {
            if (fail)
            {
                throw new IOException("disk full");
            }
        });
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), new FileWorkloadRegistryLock(_paths), new FileWorkloadUsageLeases());
        WorkloadInstallResult current = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        fail = true;

        Func<Task> act = () => deployment.UpdateAsync(current.Entry, Package("1.1.0", TemplateMetadata(null)), _root,
            WorkloadOwnershipKind.Explicit, logicalPackage: null, cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IOException>();
        Directory.Exists(current.Entry.PackageRoot).Should().BeTrue("the registry still references it");
        Directory.EnumerateFiles(Path.GetDirectoryName(current.Entry.PackageRoot)!, WorkloadInstallDirectory.RetireMarkerPrefix + "*")
            .Should().BeEmpty("a marker on a still-registered directory would let cleanup reclaim it");
    }

    private sealed class ObservingStore(IWorkloadPaths paths, Action onSerialize) : WorkloadStore(paths)
    {
        internal override Task SerializeAsync(Stream stream, WorkloadRegistry registry, CancellationToken cancellationToken)
        {
            onSerialize();
            return base.SerializeAsync(stream, registry, cancellationToken);
        }
    }

    private static string CreateDirectoryWithFile(string parent, string name)
    {
        string path = Path.Combine(parent, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "file.txt"), name);
        return path;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AssemblyLoadContext LoadAssembly(string assemblyPath)
    {
        AssemblyLoadContext context = new("loaded-workload", isCollectible: true);
        context.LoadFromAssemblyPath(assemblyPath);
        return context;
    }

    // Runs outside the async state machine so no hidden local keeps the context alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Unload(StrongBox<AssemblyLoadContext?> loadContext)
    {
        WeakReference unloaded = new(loadContext.Value);
        loadContext.Value!.Unload();
        loadContext.Value = null;
        return unloaded;
    }

    private WorkloadEntry Entry(string packageId, string version, bool explicitlyInstalled = false,
        string? runtimeIdentifier = null, LogicalPackage? logicalPackage = null)
        => new()
        {
            PackageId = packageId,
            PackageVersion = version,
            PackageRoot = _paths.GetInstallDirectory(packageId, version),
            IsImplicitlyInstalled = !explicitlyInstalled,
            InstallRefCount = 1,
            RuntimeIdentifier = runtimeIdentifier,
            LogicalPackage = logicalPackage,
        };

    private WorkloadEntry CompleteEntry(LogicalPackage? logicalPackage = null)
        => new()
        {
            PackageId = "example.workload.win-x64",
            PackageVersion = "1.0.0",
            PackageRoot = Path.Combine(_root, "existing-package-root"),
            Kind = WorkloadKind.Workload,
            Aliases = ["example", "sample"],
            DisplayName = "Existing display name",
            Description = "Existing description.",
            Source = "https://old.example.test/v3/index.json",
            RuntimeIdentifier = "win-x64",
            TemplateRoot = "templates/existing",
            IsImplicitlyInstalled = true,
            LogicalPackage = logicalPackage,
            InstallRefCount = 2,
            EntryPoint = new EntryPointSpec { AssemblyPath = "Existing.dll", Type = "Existing.Type" },
        };

    private static LogicalPackage Logical(string packageId, string version)
        => new()
        {
            PackageId = packageId,
            PackageVersion = version,
            Aliases = ["pointer"],
            DisplayName = "Pointer display name",
            Description = "Pointer description.",
            Source = "https://pointer.example.test/v3/index.json",
        };

    private static WorkloadMetadata TemplateMetadata(string? templateRoot)
        => new()
        {
            Schema = WorkloadManifestSchema.PackageManifestV1Schema,
            EntryPoint = new EntryPointSpec { AssemblyPath = "Example.dll", Type = "Example.Workload" },
            TemplateRoot = templateRoot,
        };

    private InspectedWorkloadPackage Package(string version, WorkloadMetadata metadata, bool includeTemplates = false)
        => new(
            BuildPackage("example.workload", version, metadata, includeTemplates),
            new WorkloadPackageIdentity("example.workload", version, [WorkloadPackageTypes.Workload], [], [], null, null),
            metadata,
            WorkloadPackageRole.Ordinary);

    private string BuildPackage(string packageId, string version, WorkloadMetadata? metadata = null, bool includeTemplates = false)
    {
        string manifestPath = Path.Combine(_root, $"workload-{Guid.NewGuid():N}.json");
        File.WriteAllText(manifestPath, metadata is null ? "{}" : JsonSerializer.Serialize(metadata, WorkloadJsonContext.Default.WorkloadMetadata));
        var builder = new PackageBuilder
        {
            Id = packageId,
            Version = NuGetVersion.Parse(version),
            Description = "Test package.",
        };
        builder.Authors.Add("test");
        builder.Files.Add(new PhysicalPackageFile { SourcePath = manifestPath, TargetPath = "workload.json" });
        if (includeTemplates && metadata?.TemplateRoot is string templateRoot)
        {
            string templatePath = Path.Combine(_root, $"template-{Guid.NewGuid():N}.txt");
            File.WriteAllText(templatePath, version);
            builder.Files.Add(new PhysicalPackageFile { SourcePath = templatePath, TargetPath = $"{templateRoot}/template.txt" });
        }

        string packagePath = Path.Combine(_root, $"{packageId}.{version}.nupkg");
        using FileStream stream = File.Create(packagePath);
        builder.Save(stream);
        return packagePath;
    }

    private static WorkloadMetadata Metadata(string runtimeIdentifier)
        => new()
        {
            Schema = WorkloadManifestSchema.PackageManifestV1Schema,
            Kind = WorkloadKind.Workload,
            RuntimeIdentifier = runtimeIdentifier,
        };
}
