// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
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
    private static readonly WorkloadCompatibilityChecker _currentCli = new(AssemblyCliVersionProvider.Instance);
    private readonly string _root = Directory.CreateTempSubdirectory("workload-lifecycle-").FullName;
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();
    private readonly IWorkloadMetadataReader _metadataReader = Substitute.For<IWorkloadMetadataReader>();
    private readonly IWorkloadPaths _paths;
    private readonly WorkloadDeploymentService _deploymentService;

    public WorkloadDeploymentServiceTests()
    {
        _paths = new WorkloadPathsOptions(Path.Combine(_root, ".azure-functions"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _deploymentService = NewDeployment(_store, _metadataReader);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private WorkloadDeploymentService NewDeployment(IWorkloadStore store, IWorkloadMetadataReader metadataReader, WorkloadCompatibilityChecker? compatibility = null)
    {
        FileWorkloadRegistryLock registryLock = new(_paths);
        return new(_paths, store, metadataReader, compatibility ?? _currentCli, registryLock, new WorkloadDirectoryReplacer(_paths, registryLock));
    }

    [Fact]
    public async Task TryReuseExplicitAsync_InstalledPayload_ReturnsExistingEntry()
    {
        WorkloadEntry entry = Entry("example.workload", "1.0.0", explicitlyInstalled: true);
        entry.PackageRoot = Path.Combine(_root, "reused-payload");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);
        Directory.CreateDirectory(entry.PackageRoot);
        _metadataReader.Read(entry.PackageRoot).Returns(Metadata("win-x64"));

        WorkloadInstallResult? result = await _deploymentService.TryReuseExplicitAsync(
            entry.PackageId, entry.PackageVersion, cancellationToken: TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result!.AlreadyInstalled.Should().BeTrue();
        result.Entry.Should().BeSameAs(entry);
        _metadataReader.Received(1).Read(entry.PackageRoot);
    }

    [Fact]
    public async Task TryReuseExplicitAsync_InstalledCopyNeedsNewerCli_ThrowsWithoutChangingOwnership()
    {
        WorkloadEntry entry = Entry("example.workload", "2.0.0", explicitlyInstalled: true);
        entry.PackageRoot = Path.Combine(_root, "incompatible-payload");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);
        Directory.CreateDirectory(entry.PackageRoot);
        _metadataReader.Read(entry.PackageRoot).Returns(RequiringMetadata(new Version(1, 1)));

        Func<Task> act = () => DeploymentFor().TryReuseExplicitAsync(entry.PackageId, entry.PackageVersion, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Reason.Should().Be("requires a newer version of the Azure Functions CLI");
        await _store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        Directory.Exists(entry.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task TryReuseImplementationAsync_InstalledCopyNeedsNewerCli_ThrowsBeforeAttachingOwnership()
    {
        WorkloadEntry reusable = Entry("example.workload.win-x64", "2.0.0", runtimeIdentifier: "win-x64");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([reusable]);
        Directory.CreateDirectory(reusable.PackageRoot);
        _metadataReader.Read(reusable.PackageRoot).Returns(RequiringMetadata(new Version(1, 1), "win-x64"));

        Func<Task> act = () => DeploymentFor().TryReuseImplementationAsync(
            reusable.PackageId, reusable.PackageVersion, "win-x64", Logical("example.pointer", "2.0.0"), cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await _store.DidNotReceive().AddOwnershipAsync(Arg.Any<WorkloadEntry>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
        await _store.DidNotReceive().MoveLogicalOwnershipAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallAsync_ExistingCopyNeedsNewerCli_IsReplacedByTheCompatiblePackageInsteadOfReused()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService current = NewDeployment(store, new WorkloadMetadataReader(), Checker());
        WorkloadMetadata incompatible = new()
        {
            Schema = WorkloadManifestSchema.PackageManifestV1Schema,
            EntryPoint = new EntryPointSpec { AssemblyPath = "Example.dll", Type = "Example.Workload" },
            ContractVersion = new Version(1, 1),
        };
        WorkloadDeploymentService newerCli = NewDeployment(store, new WorkloadMetadataReader(), Checker(new Version(1, 1)));
        await newerCli.InstallAsync(Package("1.0.0", incompatible), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);

        WorkloadInstallResult result = await current.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);

        result.AlreadyInstalled.Should().BeFalse();
        new WorkloadMetadataReader().Read(_paths.GetInstallDirectory("example.workload", "1.0.0")).ContractVersion.Should().Be(new Version(1, 0));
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
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([current, reusable]);
        current.PackageRoot = Path.Combine(_root, "old-payload");
        reusable.PackageRoot = Path.Combine(_root, "reusable-payload");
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
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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

        string installPath = _paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion);
        string[] extracted = [.. Directory.EnumerateFiles(installPath, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(installPath, path).Replace('\\', '/'))];
        extracted.Should().BeEquivalentTo(payload.Concat(["workload.json", "example.workload.nuspec", "Example.dll"]));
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
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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
        string replacementPath = _paths.GetInstallDirectory(persisted.PackageId, persisted.PackageVersion);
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
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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
        Directory.EnumerateDirectories(Path.GetDirectoryName(initialPath)!, "*" + WorkloadDirectoryReplacer.StagingSeparator + "*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deployment_InvalidTemplateRoot_DoesNotMutateRegistry(bool update)
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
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
        entry.PackageRoot = Path.Combine(_root, "removed-payload");
        string installPath = entry.PackageRoot;
        Directory.CreateDirectory(installPath);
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
    public async Task UninstallIfSupersededAsync_NewerVersionRemovedSinceScan_KeepsVersion()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        foreach (string version in new[] { "1.0.0", "2.0.0" })
        {
            await deployment.InstallAsync(
                Package(version, TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
                logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        }

        // Prune picked 1.0.0 because 2.0.0 was installed; another process then uninstalled 2.0.0.
        (await deployment.UninstallAsync("example.workload", "2.0.0", WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken)).Should().BeTrue();

        bool removed = await deployment.UninstallIfSupersededAsync(
            "example.workload", "1.0.0", WorkloadOwnershipKind.Explicit, TestContext.Current.CancellationToken);

        removed.Should().BeFalse();
        (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.PackageVersion.Should().Be("1.0.0");
        File.ReadAllText(Path.Combine(_paths.GetInstallDirectory("example.workload", "1.0.0"), "templates", "template.txt"))
            .Should().Be("1.0.0");
    }

    [Theory]
    [InlineData(false, "2.0.0", true, true)]
    [InlineData(false, "2.0.0", false, false)]
    [InlineData(false, "0.9.0", true, false)]
    [InlineData(true, "2.0.0", false, true)]
    [InlineData(true, "1.0.0-preview", false, false)]
    public async Task UninstallIfSupersededAsync_RemovesOnlyWhenNewerVersionHasSameOwnership(
        bool logical, string otherVersion, bool otherExplicit, bool expectRemoved)
    {
        WorkloadOwnershipKind ownership = logical ? WorkloadOwnershipKind.Logical : WorkloadOwnershipKind.Explicit;
        WorkloadEntry candidate = ownership == WorkloadOwnershipKind.Logical
            ? Entry("example.workload.win-x64", "5.0.0", logicalPackage: Logical("example.pointer", "1.0.0"))
            : Entry("example.workload", "1.0.0", explicitlyInstalled: true);
        WorkloadEntry other = ownership == WorkloadOwnershipKind.Logical
            ? Entry("example.workload.win-x64", "3.0.0", logicalPackage: Logical("example.pointer", otherVersion))
            : Entry("example.workload", otherVersion, explicitlyInstalled: otherExplicit);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([candidate, other]);
        _store.RemoveOwnershipAsync(Arg.Any<string>(), Arg.Any<string>(), ownership, Arg.Any<CancellationToken>())
            .Returns(new WorkloadOwnershipRemovalResult(OwnershipRemoved: true, EntryRemoved: false, Entry: null));
        string packageId = ownership == WorkloadOwnershipKind.Logical ? "example.pointer" : "example.workload";

        bool removed = await _deploymentService.UninstallIfSupersededAsync(
            packageId, "1.0.0", ownership, TestContext.Current.CancellationToken);

        removed.Should().Be(expectRemoved);
        await _store.Received(expectRemoved ? 1 : 0).RemoveOwnershipAsync(
            candidate.PackageId, candidate.PackageVersion, ownership, Arg.Any<CancellationToken>());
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
            ContractVersion = new Version(1, 0),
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
        if (metadata?.ContractVersion is Version contractVersion)
        {
            builder.PackageTypes.Add(new NuGet.Packaging.Core.PackageType(WorkloadPackageTypes.Workload, contractVersion));
        }

        builder.Files.Add(new PhysicalPackageFile { SourcePath = manifestPath, TargetPath = "workload.json" });
        if (metadata is { Kind: WorkloadKind.Workload, EntryPoint: { } entryPoint })
        {
            // The Workload SDK writes the package's contract into the entry assembly.
            string assemblyPath = TestWorkloadAssembly.Write(Path.Combine(_root, $"assembly-{Guid.NewGuid():N}.dll"), metadata.ContractVersion?.ToString(),
                metadata.RuntimeIdentifier is null ? WorkloadPackageTypes.Workload : WorkloadPackageTypes.RuntimeIdentifierPackage);
            builder.Files.Add(new PhysicalPackageFile { SourcePath = assemblyPath, TargetPath = entryPoint.AssemblyPath });
        }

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
            ContractVersion = new Version(1, 0),
        };

    private static WorkloadMetadata RequiringMetadata(Version contractVersion, string? runtimeIdentifier = null)
        => new()
        {
            Schema = WorkloadManifestSchema.PackageManifestV1Schema,
            Kind = WorkloadKind.Workload,
            RuntimeIdentifier = runtimeIdentifier,
            ContractVersion = contractVersion,
        };

    private WorkloadDeploymentService DeploymentFor() => NewDeployment(_store, _metadataReader, Checker());

    private static WorkloadCompatibilityChecker Checker(Version? maximum = null)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns("5.0.0");
        return new WorkloadCompatibilityChecker(provider, WorkloadContract.Minimum, maximum ?? WorkloadContract.Maximum);
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstallWhileInstalledAssemblyIsLoaded_ReplacesSamePath()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates/initial"), includeTemplates: true),
            _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string installPath = installed.Entry.PackageRoot;
        string packageDirectory = Path.GetDirectoryName(installPath)!;
        string loadedAssemblyPath = Path.Combine(installPath, "Loaded.dll");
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
            result.Entry.PackageRoot.Should().Be(installPath, "a replacement keeps the version directory path");
            File.ReadAllText(Path.Combine(installPath, "templates", "reinstalled", "template.txt")).Should().Be("1.0.0");
            File.Exists(loadedAssemblyPath).Should().BeFalse("the loaded payload was moved aside, not merged");
            WorkloadEntry persisted = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
            persisted.TemplateRoot.Should().Be("templates/reinstalled");
            Directory.EnumerateFiles(packageDirectory).Should().BeEmpty("the replacement marker is removed after the commit");
        }
        finally
        {
            unloaded = Unload(loadContext);
        }

        // Unloading finishes on the finalizer thread, which can lag behind under parallel test load; the timeout is a liveness
        // guard. Only Windows needs it, because Unix deletes files that are still open.
        long start = Stopwatch.GetTimestamp();
        while (unloaded.IsAlive && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(10))
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        if (OperatingSystem.IsWindows())
        {
            unloaded.IsAlive.Should().BeFalse("the assembly must be unloaded before checking deferred cleanup");
        }

        (await deployment.UninstallAsync("example.workload", "1.0.0", WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken)).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(packageDirectory).Should().BeEmpty("a later change deletes the aside directory once nothing holds it open");
    }

    [Fact]
    public async Task InstallAsync_FileOpenWithoutDeleteSharing_FailsWithoutChanges()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks renaming a directory that contains an open file.");
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        byte[] registryBefore = await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken);
        string templatePath = Path.Combine(installed.Entry.PackageRoot, "templates", "template.txt");
        using FileStream editor = new(templatePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        Func<Task> act = () => deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: true, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<WorkloadBusyException>()).WithMessage("*another program has one of its files open*");
        (await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken)).Should().Equal(registryBefore);
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed.Entry.PackageRoot)!).Should().Equal(installed.Entry.PackageRoot);
    }

    [Fact]
    public async Task UninstallAsync_FileOpenWithoutDeleteSharing_KeepsWorkloadInstalled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks renaming a directory that contains an open file.");
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        string templatePath = Path.Combine(installed.Entry.PackageRoot, "templates", "template.txt");

        using (new FileStream(templatePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Func<Task> act = () => deployment.UninstallAsync(
                "example.workload", "1.0.0", WorkloadOwnershipKind.Explicit, TestContext.Current.CancellationToken);

            (await act.Should().ThrowExactlyAsync<WorkloadBusyException>()).WithMessage("*another program has one of its files open*");
            (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
                .Which.Should().BeEquivalentTo(installed.Entry);
            File.ReadAllText(templatePath).Should().Be("1.0.0");
        }

        (await deployment.UninstallAsync("example.workload", "1.0.0", WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken)).Should().BeTrue("running the command again after closing the file succeeds");
        (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed.Entry.PackageRoot)!).Should().BeEmpty();
    }

    [Theory]
    [InlineData("install")]
    [InlineData("update")]
    [InlineData("uninstall")]
    public async Task Mutation_RegistryLockedByAnotherProcess_LeavesInstallUnchanged(string operation)
    {
        WorkloadStore store = new(_paths);
        WorkloadInstallResult installed = await NewDeployment(store, new WorkloadMetadataReader()).InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        string packageDirectory = Path.GetDirectoryName(installed.Entry.PackageRoot)!;
        byte[] registryBefore = await File.ReadAllBytesAsync(_paths.WorkloadRegistryPath, TestContext.Current.CancellationToken);
        FileWorkloadRegistryLock busyLock = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));
        WorkloadDeploymentService blocked = new(_paths, new WorkloadStore(_paths, busyLock), new WorkloadMetadataReader(), _currentCli, busyLock,
            new WorkloadDirectoryReplacer(_paths, busyLock));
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
        await NewDeployment(store, new WorkloadMetadataReader()).InstallAsync(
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
            () => NewDeployment(new WorkloadStore(_paths), new WorkloadMetadataReader()).InstallAsync(
                package, _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                cancellationToken: TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken)));

        WorkloadEntry persisted = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        persisted.TemplateRoot.Should().BeOneOf("templates/first", "templates/second");
        File.ReadAllText(Path.Combine(persisted.PackageRoot, persisted.TemplateRoot!, "template.txt")).Should().Be("1.0.0");
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(persisted.PackageRoot)!).Should().Equal(persisted.PackageRoot);
    }

    [Fact]
    public async Task InstallAsync_ReplacementInterruptedAfterMoveAside_RestoresPreviousPayload()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);

        // A process that exits right after renaming the install aside leaves only the marker and the aside directory.
        new WorkloadDirectoryReplacer(_paths, new FileWorkloadRegistryLock(_paths)).MoveAside(installed.Entry.PackageRoot);
        Directory.Exists(installed.Entry.PackageRoot).Should().BeFalse();

        WorkloadInstallResult result = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);

        result.AlreadyInstalled.Should().BeTrue("recovery restores the registered payload before the change reads it");
        File.ReadAllText(Path.Combine(installed.Entry.PackageRoot, "templates", "template.txt")).Should().Be("1.0.0");
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed.Entry.PackageRoot)!).Should().Equal(installed.Entry.PackageRoot);
    }

    [Fact]
    public async Task InstallAsync_ForcedReinstall_DeletesOnlyGeneratedLeftovers()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string packageDirectory = Path.GetDirectoryName(installed.Entry.PackageRoot)!;
        CreateDirectoryWithFile(packageDirectory, "1.0.0" + WorkloadDirectoryReplacer.AsideSeparator + Guid.NewGuid().ToString("N"));
        string staleStaging = CreateDirectoryWithFile(packageDirectory, "1.0.0" + WorkloadDirectoryReplacer.StagingSeparator + Guid.NewGuid().ToString("N"));
        Directory.SetLastWriteTimeUtc(staleStaging, DateTime.UtcNow.AddDays(-2));
        string userStaging = CreateDirectoryWithFile(packageDirectory, "1.0.0.staging-user");
        Directory.SetLastWriteTimeUtc(userStaging, DateTime.UtcNow.AddDays(-2));

        // A valid prerelease version whose name looks like the old staging naming.
        string installedPrerelease = CreateDirectoryWithFile(packageDirectory, "1.0.0-preview.staging-" + Guid.NewGuid().ToString("N"));
        Directory.SetLastWriteTimeUtc(installedPrerelease, DateTime.UtcNow.AddDays(-2));
        string[] kept =
        [
            installed.Entry.PackageRoot,
            CreateDirectoryWithFile(packageDirectory, "notes"),
            CreateDirectoryWithFile(packageDirectory, "1.0.0" + WorkloadDirectoryReplacer.StagingSeparator + Guid.NewGuid().ToString("N")),
            CreateDirectoryWithFile(packageDirectory, "1.0.0.old_user-backup"),
            CreateDirectoryWithFile(packageDirectory, "1.0.0.old-0123456789abcdef0123456789abcdef"),
            userStaging,
            installedPrerelease,
        ];

        await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.EnumerateDirectories(packageDirectory).Should().BeEquivalentTo(kept);
        Directory.EnumerateFiles(packageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_RetryWhileRollbackStillBlocked_KeepsPreviousPayloadRecoverable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks renaming a directory that contains an open file.");
        WorkloadDeploymentService deployment = NewDeployment(new WorkloadStore(_paths), new WorkloadMetadataReader());
        WorkloadInstallResult installed = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string installPath = installed.Entry.PackageRoot;
        File.WriteAllText(Path.Combine(installPath, "previous.txt"), "previous");

        // A failed replacement whose rollback couldn't move the unregistered payload away.
        WorkloadDirectoryReplacer replacer = new(_paths, new FileWorkloadRegistryLock(_paths));
        string asidePath = replacer.MoveAside(installPath)!;
        string blocked = Path.Combine(CreateDirectoryWithFile(Path.GetDirectoryName(installPath)!, "1.0.0"), "file.txt");
        replacer.RecordRollback(installPath, asidePath);
        string markerPath = Path.Combine(Path.GetDirectoryName(installPath)!, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0");
        string marker = File.ReadAllText(markerPath);

        using (new FileStream(blocked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Func<Task> retry = () => deployment.InstallAsync(
                Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
                cancellationToken: TestContext.Current.CancellationToken);

            await retry.Should().ThrowExactlyAsync<WorkloadBusyException>();
            File.ReadAllText(markerPath).Should().Be(marker, "the retry must not replace the record of the previous payload");
            Directory.Exists(asidePath).Should().BeTrue();
        }

        WorkloadInstallResult result = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.AlreadyInstalled.Should().BeTrue();
        File.ReadAllText(Path.Combine(installPath, "previous.txt")).Should().Be("previous", "recovery finishes the rollback once the file is closed");
    }

    [Fact]
    public async Task InstallAsync_PayloadMoveFails_RestoresPreviousPayloadWithoutCopying()
    {
        WorkloadStore store = new(_paths);
        WorkloadInstallResult installed = await NewDeployment(store, new WorkloadMetadataReader()).InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        string installPath = installed.Entry.PackageRoot;
        File.WriteAllText(Path.Combine(installPath, "previous.txt"), "previous");
        FileWorkloadRegistryLock registryLock = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, store, new WorkloadMetadataReader(), _currentCli, registryLock,
            new FlakyMoveReplacer(_paths, registryLock, failures: int.MaxValue, new IOException("rename failed")));

        Func<Task> act = () => deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: true,
            cancellationToken: TestContext.Current.CancellationToken);

        // A file-by-file fallback could leave a partial payload that recovery would keep in place of the previous one.
        await act.Should().ThrowExactlyAsync<IOException>();
        File.ReadAllText(Path.Combine(installPath, "previous.txt")).Should().Be("previous");
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installPath)!).Should().Equal(installPath);
    }

    [Fact]
    public async Task InstallAsync_PayloadMoveBrieflyBlocked_Retries()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows reports a briefly held file as a sharing violation on rename.");
        FileWorkloadRegistryLock registryLock = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, new WorkloadStore(_paths), new WorkloadMetadataReader(), _currentCli, registryLock,
            new FlakyMoveReplacer(_paths, registryLock, failures: 3, new IOException("in use", unchecked((int)0x80070020))));

        WorkloadInstallResult result = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(result.Entry.PackageRoot).Should().BeTrue();
    }

    [Fact]
    public async Task InstallAsync_PayloadMoveFailsAfterAnotherWriterCreatedVersion_KeepsTheirDirectory()
    {
        string installPath = _paths.GetInstallDirectory("example.workload", "1.0.0");
        FileWorkloadRegistryLock registryLock = new(_paths);
        WorkloadDeploymentService deployment = new(_paths, new WorkloadStore(_paths), new WorkloadMetadataReader(), _currentCli, registryLock,
            new FlakyMoveReplacer(_paths, registryLock, failures: int.MaxValue, new IOException("rename failed"),
                beforeFailure: () => CreateDirectoryWithFile(Path.GetDirectoryName(installPath)!, "1.0.0")));

        Func<Task> act = () => deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        // An older CLI ignores the lock; a directory this change didn't place must not be removed by its rollback.
        await act.Should().ThrowExactlyAsync<IOException>();
        File.ReadAllText(Path.Combine(installPath, "file.txt")).Should().Be("1.0.0");
    }

    private sealed class FlakyMoveReplacer(IWorkloadPaths paths, IWorkloadRegistryLock registryLock, int failures, IOException failure,
        Action? beforeFailure = null) : WorkloadDirectoryReplacer(paths, registryLock)
    {
        private int _remaining = failures;

        internal override void MoveDirectory(string source, string destination)
        {
            if (source.Contains(StagingSeparator, StringComparison.Ordinal) && _remaining-- > 0)
            {
                beforeFailure?.Invoke();
                throw failure;
            }

            base.MoveDirectory(source, destination);
        }
    }

    [Fact]
    public async Task Mutation_DeletesLeftoversInOtherPackages()
    {
        WorkloadDeploymentService deployment = NewDeployment(new WorkloadStore(_paths), new WorkloadMetadataReader());

        // An uninstall whose assembly was still loaded leaves its directory renamed aside in that package.
        string otherPackage = Path.GetDirectoryName(_paths.GetInstallDirectory("other.workload", "2.0.0"))!;
        string leftover = CreateDirectoryWithFile(otherPackage, "2.0.0" + WorkloadDirectoryReplacer.AsideSeparator + Guid.NewGuid().ToString("N"));

        await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Directory.Exists(leftover).Should().BeFalse("any later workload change deletes leftovers, not only changes to that package");
    }

    [Fact]
    public async Task UpdateAsync_StoreFails_RestoresTargetAndRemovesNewPayload()
    {
        WorkloadStore store = new(_paths);
        WorkloadDeploymentService deployment = NewDeployment(store, new WorkloadMetadataReader());
        WorkloadInstallResult current = await deployment.InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);
        WorkloadInstallResult target = await deployment.InstallAsync(
            Package("2.0.0", TemplateMetadata("templates"), includeTemplates: true), _root, WorkloadOwnershipKind.Explicit,
            logicalPackage: null, force: false, cancellationToken: TestContext.Current.CancellationToken);
        IWorkloadStore failing = Substitute.For<IWorkloadStore>();
        failing.MoveExplicitOwnershipAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("disk full"));
        WorkloadDeploymentService failingDeployment = NewDeployment(failing, new WorkloadMetadataReader());

        Func<Task> act = () => failingDeployment.UpdateAsync(current.Entry, Package("2.0.0", TemplateMetadata(null)), _root,
            WorkloadOwnershipKind.Explicit, logicalPackage: null, cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IOException>();
        File.ReadAllText(Path.Combine(target.Entry.PackageRoot, "templates", "template.txt")).Should().Be("2.0.0");
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(current.Entry.PackageRoot)!)
            .Should().BeEquivalentTo([current.Entry.PackageRoot, target.Entry.PackageRoot]);
    }

    [Fact]
    public async Task InstallAsync_StoreFailsAfterPlacingANewDirectory_RemovesItAndDeletesTheStartupCheckMarker()
    {
        // The registry lists this version but its folder is gone, so the install places a new copy with nothing moved aside.
        IWorkloadStore failing = Substitute.For<IWorkloadStore>();
        failing.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        failing.SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("disk full"));
        string marker = Path.Combine(_paths.Home, WorkloadCheckMarker.FileName);
        Directory.CreateDirectory(_paths.Home);
        File.WriteAllText(marker, "written by a check that read the new copy");

        Func<Task> act = () => NewDeployment(failing, new WorkloadMetadataReader()).InstallAsync(
            Package("1.0.0", TemplateMetadata(null)), _root, WorkloadOwnershipKind.Explicit, logicalPackage: null, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IOException>();
        Directory.Exists(_paths.GetInstallDirectory("example.workload", "1.0.0")).Should().BeFalse();
        File.Exists(marker).Should().BeFalse("the folder a startup check may have read is gone again, while workloads.json is unchanged");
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
}
