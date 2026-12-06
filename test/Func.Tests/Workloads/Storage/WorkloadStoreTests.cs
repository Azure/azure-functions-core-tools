// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Workloads.Storage;

public class WorkloadStoreTests : IDisposable
{
    private readonly string _tempHome;
    private readonly WorkloadPathsOptions _paths;
    private readonly WorkloadStore _store;

    public WorkloadStoreTests()
    {
        _tempHome = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _paths = new WorkloadPathsOptions(_tempHome);
        _store = new WorkloadStore(_paths);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempHome))
        {
            Directory.Delete(_tempHome, recursive: true);
        }
    }

    [Fact]
    public async Task GetWorkloadsAsync_ReturnsEmpty_WhenRegistryMissing()
    {
        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);

        workloads.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveWorkloadAsync_InsertsNewEntry()
    {
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "1.0.0"),
            TestContext.Current.CancellationToken);

        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        var installed = workloads.Should().ContainSingle().Subject;
        installed.PackageId.Should().Be("Azure.Functions.Cli.Workloads.Dotnet");
        installed.PackageVersion.Should().Be("1.0.0");
    }

    [Fact]
    public async Task GetWorkloadsAsync_HydratesPackageRootsFromCurrentPaths_IgnoringSerializedRoots()
    {
        Directory.CreateDirectory(_tempHome);
        await File.WriteAllTextAsync(
            _paths.WorkloadRegistryPath,
            $$"""
            {
              "$schema": "{{WorkloadManifestSchema.RegistryV1Schema}}",
              "workloads": [
                { "packageId": "pkg", "packageVersion": "1.0.0", "packageRoot": "untrusted-root" },
                { "packageId": "pkg", "packageVersion": "2.0.0" },
                { "packageId": "content.pkg", "packageVersion": "1.0.0", "kind": "content", "packageRoot": null }
              ]
            }
            """,
            TestContext.Current.CancellationToken);
        IWorkloadPaths paths = Substitute.For<IWorkloadPaths>();
        paths.WorkloadRegistryPath.Returns(_paths.WorkloadRegistryPath);
        paths.GetInstallDirectory(Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => Path.Combine(_tempHome, "current-home", call.ArgAt<string>(0), call.ArgAt<string>(1)));
        WorkloadStore store = new(paths);

        IReadOnlyList<WorkloadEntry> entries = await store.GetWorkloadsAsync(TestContext.Current.CancellationToken);

        entries.Should().HaveCount(3);
        foreach (WorkloadEntry entry in entries)
        {
            entry.PackageRoot.Should().Be(Path.Combine(_tempHome, "current-home", entry.PackageId, entry.PackageVersion));
            Directory.Exists(entry.PackageRoot).Should().BeFalse();
            paths.Received(1).GetInstallDirectory(entry.PackageId, entry.PackageVersion);
        }
    }

    [Fact]
    public async Task SaveWorkloadAsync_BindsPackageRootWithoutPersistingIt()
    {
        WorkloadEntry entry = new()
        {
            PackageId = "pkg",
            PackageVersion = "1.0.0",
            PackageRoot = "stale-root",
        };

        await _store.SaveWorkloadAsync(entry, TestContext.Current.CancellationToken);

        entry.PackageRoot.Should().Be(_paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(
            _paths.WorkloadRegistryPath, TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("workloads")[0].TryGetProperty("packageRoot", out _).Should().BeFalse();
        (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken))
            .Should().ContainSingle().Which.PackageRoot.Should().Be(entry.PackageRoot);
    }

    [Fact]
    public async Task RemoveOwnershipAsync_FinalOwner_ReturnsRemovedEntryWithPackageRoot()
    {
        await _store.SaveWorkloadAsync(NewEntry("pkg", "1.0.0"), TestContext.Current.CancellationToken);

        WorkloadOwnershipRemovalResult result = await _store.RemoveOwnershipAsync(
            "pkg", "1.0.0", WorkloadOwnershipKind.Explicit, TestContext.Current.CancellationToken);

        result.EntryRemoved.Should().BeTrue();
        result.Entry.Should().NotBeNull();
        result.Entry!.PackageRoot.Should().Be(_paths.GetInstallDirectory("pkg", "1.0.0"));
        (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task SaveWorkloadAsync_PersistsInstallDirectoryAndResolvesPackageRootFromIt()
    {
        string installDirectory = "1.0.0_" + Guid.NewGuid().ToString("N");
        WorkloadEntry entry = new()
        {
            PackageId = "pkg",
            PackageVersion = "1.0.0",
            InstallDirectory = installDirectory,
        };

        await _store.SaveWorkloadAsync(entry, TestContext.Current.CancellationToken);

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(
            _paths.WorkloadRegistryPath, TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("workloads")[0].GetProperty("installDirectory").GetString().Should().Be(installDirectory);
        WorkloadEntry persisted = (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        persisted.InstallDirectory.Should().Be(installDirectory);
        persisted.PackageRoot.Should().Be(
            Path.Combine(Path.GetDirectoryName(_paths.GetInstallDirectory("pkg", "1.0.0"))!, installDirectory));
    }

    [Theory]
    [InlineData("../escaped")]
    [InlineData(@"..\escaped")]
    [InlineData("2.0.0_0123456789abcdef0123456789abcdef")]
    [InlineData("1.0.0_0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("1.0.0_0123456789abcdef")]
    [InlineData("1.0.0_0123456789abcdef0123456789abcdef/..")]
    [InlineData(".staging-0123456789abcdef0123456789abcdef")]
    [InlineData("")]
    public async Task GetWorkloadsAsync_InvalidInstallDirectory_UsesVersionDirectory(string installDirectory)
    {
        Directory.CreateDirectory(_tempHome);
        await File.WriteAllTextAsync(
            _paths.WorkloadRegistryPath,
            $$"""
            {
              "$schema": "{{WorkloadManifestSchema.RegistryV1Schema}}",
              "workloads": [
                { "packageId": "pkg", "packageVersion": "1.0.0", "installDirectory": {{JsonSerializer.Serialize(installDirectory)}} }
              ]
            }
            """,
            TestContext.Current.CancellationToken);

        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);

        entries.Should().ContainSingle().Which.PackageRoot.Should().Be(_paths.GetInstallDirectory("pkg", "1.0.0"));
    }

    [Fact]
    public async Task ConcurrentChangesFromSeparateStores_KeepEveryUpdate()
    {
        const int writers = 16;
        await Task.WhenAll(Enumerable.Range(0, writers).Select(index => Task.Run(
            () => new WorkloadStore(_paths).SaveWorkloadAsync(NewEntry($"pkg{index}", "1.0.0"), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken)));

        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);

        entries.Select(entry => entry.PackageId).Should().BeEquivalentTo(Enumerable.Range(0, writers).Select(index => $"pkg{index}"));
    }

    [Fact]
    public async Task SaveWorkloadAsync_ReaderBrieflyHoldsRegistry_RetriesReplace()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to replace a file another handle has open.");
        await _store.SaveWorkloadAsync(NewEntry("pkg", "1.0.0"), TestContext.Current.CancellationToken);
        FileStream reader = new(_paths.WorkloadRegistryPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        TaskCompletionSource replaceAttempted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkloadStore store = new SignalingSerializeStore(_paths, replaceAttempted);

        Task save = store.SaveWorkloadAsync(NewEntry("pkg", "2.0.0"), TestContext.Current.CancellationToken);
        await replaceAttempted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        save.IsCompleted.Should().BeFalse("the replace must wait while a reader holds the registry");
        await reader.DisposeAsync();
        await save.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken))
            .Select(entry => entry.PackageVersion).Should().BeEquivalentTo(["1.0.0", "2.0.0"]);
    }

    [Fact]
    public async Task SaveWorkloadAsync_KeepsBothVersions_WhenSamePackageIdDifferentVersion()
    {
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "1.0.0"),
            TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "2.0.0"),
            TestContext.Current.CancellationToken);

        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        workloads.Select(w => w.PackageVersion).OrderBy(v => v).Should().Equal(["1.0.0", "2.0.0"]);
    }

    [Fact]
    public async Task SaveWorkloadAsync_ReplacesExistingEntry_WhenSamePackageIdAndVersion()
    {
        await _store.SaveWorkloadAsync(
            NewEntry("pkg", "1.0.0", entryAssembly: "first.dll"),
            TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(
            NewEntry("pkg", "1.0.0", entryAssembly: "second.dll"),
            TestContext.Current.CancellationToken);

        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        workloads.Should().ContainSingle().Which.EntryPoint!.AssemblyPath.Should().Be("second.dll");
    }

    [Fact]
    public async Task SaveWorkloadAsync_MatchesPackageId_CaseInsensitively()
    {
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "1.0.0", entryAssembly: "first.dll"),
            TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(
            NewEntry("azure.functions.cli.workloads.dotnet", "1.0.0", entryAssembly: "lower.dll"),
            TestContext.Current.CancellationToken);

        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        workloads.Should().ContainSingle().Which.EntryPoint!.AssemblyPath.Should().Be("lower.dll");
    }

    [Fact]
    public async Task RemoveWorkloadAsync_ReturnsFalse_WhenEntryAbsent()
    {
        var removed = await _store.RemoveWorkloadAsync(
            "does.not.exist",
            "1.0.0",
            TestContext.Current.CancellationToken);

        removed.Should().BeFalse();
    }

    [Fact]
    public async Task RemoveWorkloadAsync_RemovesSingleVersion_AndKeepsSiblings()
    {
        await _store.SaveWorkloadAsync(NewEntry("pkg", "1.0.0"), TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(NewEntry("pkg", "2.0.0"), TestContext.Current.CancellationToken);

        var removed = await _store.RemoveWorkloadAsync("PKG", "1.0.0", TestContext.Current.CancellationToken);

        removed.Should().BeTrue();
        var workloads = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        workloads.Should().ContainSingle().Which.PackageVersion.Should().Be("2.0.0");
    }

    [Fact]
    public async Task GetWorkloadsAsync_RoundTripsAllFields()
    {
        var entry = new WorkloadEntry
        {
            PackageId = "Azure.Functions.Cli.Workloads.Dotnet",
            PackageVersion = "1.0.0",
            Aliases = ["dotnet", "dotnet-isolated"],
            RuntimeIdentifier = "linux-x64",
            TemplateRoot = "templates/dotnet",
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = "Azure.Functions.Cli.Workloads.Dotnet",
                PackageVersion = "1.0.0",
                Aliases = ["dotnet"],
                DisplayName = "Azure Functions .NET workload",
                Description = "Logical package.",
                Source = "https://example.test/v3/index.json",
            },
            EntryPoint = new EntryPointSpec
            {
                AssemblyPath = "lib/net10.0/Foo.dll",
                Type = "Foo.DotnetWorkload",
            },
        };

        await _store.SaveWorkloadAsync(entry, TestContext.Current.CancellationToken);
        var actual = (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Single();

        actual.PackageId.Should().Be(entry.PackageId);
        actual.PackageVersion.Should().Be(entry.PackageVersion);
        actual.PackageRoot.Should().Be(_paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion));
        actual.Aliases.Should().Equal(entry.Aliases);
        actual.RuntimeIdentifier.Should().Be("linux-x64");
        actual.TemplateRoot.Should().Be("templates/dotnet");
        actual.IsImplicitlyInstalled.Should().BeTrue();
        actual.LogicalPackage!.PackageId.Should().Be(entry.LogicalPackage.PackageId);
        actual.LogicalPackage.Source.Should().Be(entry.LogicalPackage.Source);
        actual.EntryPoint!.AssemblyPath.Should().Be(entry.EntryPoint!.AssemblyPath);
        actual.EntryPoint.Type.Should().Be(entry.EntryPoint.Type);
    }

    [Fact]
    public async Task PersistedJson_UsesFlatArrayShape()
    {
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "1.0.0"),
            TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Dotnet", "2.0.0"),
            TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(
            NewEntry("Azure.Functions.Cli.Workloads.Node", "1.0.0"),
            TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken));
        var workloads = doc.RootElement.GetProperty("workloads");

        workloads.ValueKind.Should().Be(JsonValueKind.Array);
        workloads.GetArrayLength().Should().Be(3);

        // Each entry carries its own packageId / packageVersion now that the
        // outer shape is a list rather than a nested dictionary.
        foreach (var element in workloads.EnumerateArray())
        {
            element.TryGetProperty("packageId", out _).Should().BeTrue();
            element.TryGetProperty("packageVersion", out _).Should().BeTrue();
            element.TryGetProperty("packageRoot", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task PersistedJson_WritesOnlyImplicitOwnership()
    {
        await _store.SaveWorkloadAsync(NewEntry("explicit.pkg", "1.0.0"), TestContext.Current.CancellationToken);
        await _store.SaveWorkloadAsync(NewPointerEntry("implicit.pkg", "1.0.0"), TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(
            _paths.WorkloadRegistryPath,
            TestContext.Current.CancellationToken));
        JsonElement workloads = doc.RootElement.GetProperty("workloads");
        JsonElement explicitEntry = workloads.EnumerateArray().Single(e => e.GetProperty("packageId").GetString() == "explicit.pkg");
        JsonElement implicitEntry = workloads.EnumerateArray().Single(e => e.GetProperty("packageId").GetString() == "implicit.pkg");

        explicitEntry.TryGetProperty("isImplicitlyInstalled", out _).Should().BeFalse();
        implicitEntry.GetProperty("isImplicitlyInstalled").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SaveWorkloadAsync_ThrowsGracefulException_OnMalformedRegistry()
    {
        Directory.CreateDirectory(_tempHome);
        File.WriteAllText(_paths.WorkloadRegistryPath, "{ not valid json");

        var ex = (await FluentActions.Awaiting(() => _store.SaveWorkloadAsync(NewEntry("a", "1.0.0"))).Should().ThrowAsync<GracefulException>()).Which;
        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain(_paths.WorkloadRegistryPath);
    }

    [Fact]
    public async Task SaveWorkloadAsync_LeavesNoTempFile_OnSuccess()
    {
        await _store.SaveWorkloadAsync(NewEntry("a", "1.0.0"), TestContext.Current.CancellationToken);

        var stragglers = Directory.GetFiles(_tempHome, "*.json.tmp");
        stragglers.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveWorkloadAsync_PreservesPreviousRegistry_WhenSerializationFails()
    {
        // Establish a baseline good registry.
        await _store.SaveWorkloadAsync(NewEntry("baseline", "1.0.0"), TestContext.Current.CancellationToken);
        var baselineBytes = File.ReadAllBytes(_paths.WorkloadRegistryPath);

        // Now use a store that throws mid-serialize and assert the original
        // registry is byte-identical and no temp file leaks. This is the only
        // test that actually proves the atomic-rename guarantee.
        var failingStore = new ThrowingSerializeStore(_paths);

        await FluentActions.Awaiting(() => failingStore.SaveWorkloadAsync(NewEntry("would-be-second", "2.0.0"))).Should().ThrowAsync<InvalidOperationException>();

        File.ReadAllBytes(_paths.WorkloadRegistryPath).Should().Equal(baselineBytes);
        Directory.GetFiles(_tempHome, "*.json.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task GetWorkloadsAsync_LegacyEntryDefaultsToExplicitOwnership()
    {
        Directory.CreateDirectory(_tempHome);
        await File.WriteAllTextAsync(
            _paths.WorkloadRegistryPath,
            $$"""
            {
              "$schema": "{{WorkloadManifestSchema.RegistryV1Schema}}",
              "workloads": [
                {
                  "packageId": "legacy.package",
                  "packageVersion": "1.0.0",
                  "installRefCount": 1
                }
              ],
              "metas": []
            }
            """,
            TestContext.Current.CancellationToken);

        WorkloadEntry entry = (await _store.GetWorkloadsAsync(
            TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;

        entry.IsImplicitlyInstalled.Should().BeFalse();
        entry.LogicalPackage.Should().BeNull();
        entry.RuntimeIdentifier.Should().BeNull();
        entry.TemplateRoot.Should().BeNull();
        entry.PackageRoot.Should().Be(_paths.GetInstallDirectory(entry.PackageId, entry.PackageVersion));
    }

    [Fact]
    public async Task GetWorkloadsAsync_ImplicitTrueIsPreserved()
    {
        Directory.CreateDirectory(_tempHome);
        await File.WriteAllTextAsync(
            _paths.WorkloadRegistryPath,
            $$"""
            {
              "$schema": "{{WorkloadManifestSchema.RegistryV1Schema}}",
              "workloads": [
                {
                  "packageId": "pkg.win-x64",
                  "packageVersion": "1.0.0",
                  "runtimeIdentifier": "win-x64",
                  "isImplicitlyInstalled": true,
                  "logicalPackage": {
                    "packageId": "pkg",
                    "packageVersion": "1.0.0"
                  },
                  "installRefCount": 1
                }
              ],
              "metas": []
            }
            """,
            TestContext.Current.CancellationToken);

        WorkloadEntry entry = (await _store.GetWorkloadsAsync(
            TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;

        entry.IsImplicitlyInstalled.Should().BeTrue();
        entry.LogicalPackage.Should().NotBeNull();
    }

    [Fact]
    public async Task AddOwnershipAsync_ThrowsWhenRowAlreadyHasDifferentLogicalOwner()
    {
        await _store.SaveWorkloadAsync(NewPointerEntry("pkg.win-x64", "1.0.0"), TestContext.Current.CancellationToken);
        WorkloadEntry conflicting = new()
        {
            PackageId = "pkg.win-x64",
            PackageVersion = "1.0.0",
            Kind = WorkloadKind.Content,
            RuntimeIdentifier = "win-x64",
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage { PackageId = "other.pkg", PackageVersion = "1.0.0" },
            InstallRefCount = 1,
        };

        await FluentActions.Awaiting(() => _store.AddOwnershipAsync(conflicting, WorkloadOwnershipKind.Logical))
            .Should().ThrowExactlyAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnershipChanges_PreserveTemplateRootAndBindPackageRoot(bool logicalOwnership)
    {
        WorkloadOwnershipKind ownership = logicalOwnership ? WorkloadOwnershipKind.Logical : WorkloadOwnershipKind.Explicit;
        LogicalPackage logical = new() { PackageId = "pkg", PackageVersion = "1.0.0" };
        WorkloadEntry original = new()
        {
            PackageId = "pkg.win-x64",
            PackageVersion = "1.0.0",
            TemplateRoot = "templates/original",
            IsImplicitlyInstalled = ownership == WorkloadOwnershipKind.Explicit,
            LogicalPackage = ownership == WorkloadOwnershipKind.Explicit ? logical : null,
        };
        WorkloadOwnershipKind originalOwnership = ownership == WorkloadOwnershipKind.Explicit
            ? WorkloadOwnershipKind.Logical : WorkloadOwnershipKind.Explicit;
        WorkloadEntry added = await _store.AddOwnershipAsync(
            original,
            originalOwnership,
            TestContext.Current.CancellationToken);
        added.TemplateRoot.Should().Be(original.TemplateRoot);
        WorkloadEntry incoming = new()
        {
            PackageId = original.PackageId,
            PackageVersion = original.PackageVersion,
            TemplateRoot = "templates/replaced",
            LogicalPackage = logical,
            IsImplicitlyInstalled = ownership == WorkloadOwnershipKind.Logical,
        };

        WorkloadEntry merged = await _store.AddOwnershipAsync(
            incoming,
            ownership,
            TestContext.Current.CancellationToken);
        WorkloadOwnershipRemovalResult removal = await _store.RemoveOwnershipAsync(
            original.PackageId, original.PackageVersion, ownership, TestContext.Current.CancellationToken);

        merged.TemplateRoot.Should().Be(incoming.TemplateRoot);
        merged.InstallRefCount.Should().Be(2);
        removal.Entry!.TemplateRoot.Should().Be(incoming.TemplateRoot);
        (await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken))
            .Should().ContainSingle().Which.TemplateRoot.Should().Be(incoming.TemplateRoot);
        merged.PackageRoot.Should().Be(_paths.GetInstallDirectory(incoming.PackageId, incoming.PackageVersion));
        removal.Entry!.PackageRoot.Should().Be(merged.PackageRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnershipMoves_PreserveTemplateRootsAndBindPackageRoots(bool logicalOwnership)
    {
        WorkloadOwnershipKind ownership = logicalOwnership ? WorkloadOwnershipKind.Logical : WorkloadOwnershipKind.Explicit;
        LogicalPackage logical = new() { PackageId = "pkg", PackageVersion = "1.0.0" };
        WorkloadEntry original = new()
        {
            PackageId = "pkg.win-x64",
            PackageVersion = "1.0.0",
            TemplateRoot = "templates/old",
            LogicalPackage = logical,
            InstallRefCount = 2,
        };
        WorkloadEntry incoming = new()
        {
            PackageId = original.PackageId,
            PackageVersion = "2.0.0",
            TemplateRoot = "templates/new",
            LogicalPackage = ownership == WorkloadOwnershipKind.Logical ? logical : null,
            IsImplicitlyInstalled = ownership == WorkloadOwnershipKind.Logical,
        };
        await _store.SaveWorkloadAsync(original, TestContext.Current.CancellationToken);

        WorkloadOwnershipMoveResult moved = ownership == WorkloadOwnershipKind.Logical
            ? await _store.MoveLogicalOwnershipAsync(
                original.PackageId, original.PackageVersion, incoming, TestContext.Current.CancellationToken)
            : await _store.MoveExplicitOwnershipAsync(
                original.PackageId, original.PackageVersion, incoming, TestContext.Current.CancellationToken);

        moved.Entry.TemplateRoot.Should().Be(incoming.TemplateRoot);
        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        entries.Should().ContainSingle(e => e.PackageVersion == "1.0.0").Which.TemplateRoot.Should().Be(original.TemplateRoot);
        entries.Should().ContainSingle(e => e.PackageVersion == "2.0.0").Which.TemplateRoot.Should().Be(incoming.TemplateRoot);
        moved.Entry.PackageRoot.Should().Be(_paths.GetInstallDirectory(incoming.PackageId, incoming.PackageVersion));
        entries.Should().ContainSingle(e => e.PackageVersion == "1.0.0").Which.PackageRoot.Should().Be(
            _paths.GetInstallDirectory(original.PackageId, original.PackageVersion));
        entries.Should().ContainSingle(e => e.PackageVersion == "2.0.0").Which.PackageRoot.Should().Be(moved.Entry.PackageRoot);
    }

    [Fact]
    public async Task AddOwnershipAsync_AttachesLogicalOwnershipIdempotently()
    {
        await _store.SaveWorkloadAsync(NewEntry("pkg.win-x64", "1.0.0"), TestContext.Current.CancellationToken);
        WorkloadEntry pointerEntry = NewPointerEntry("pkg.win-x64", "1.0.0");

        WorkloadEntry first = await _store.AddOwnershipAsync(
            pointerEntry, WorkloadOwnershipKind.Logical, TestContext.Current.CancellationToken);
        WorkloadEntry second = await _store.AddOwnershipAsync(
            pointerEntry, WorkloadOwnershipKind.Logical, TestContext.Current.CancellationToken);

        first.IsImplicitlyInstalled.Should().BeFalse();
        first.LogicalPackage.Should().NotBeNull();
        first.InstallRefCount.Should().Be(2);
        second.InstallRefCount.Should().Be(2);
    }

    [Fact]
    public async Task AddOwnershipAsync_CountsLogicalOwnerAttachedWhileAddingExplicitOwnership()
    {
        await _store.SaveWorkloadAsync(NewEntry("pkg.win-x64", "1.0.0"), TestContext.Current.CancellationToken);

        WorkloadEntry merged = await _store.AddOwnershipAsync(
            NewPointerEntry("pkg.win-x64", "1.0.0"), WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken);

        merged.IsImplicitlyInstalled.Should().BeFalse();
        merged.LogicalPackage.Should().NotBeNull();
        merged.InstallRefCount.Should().Be(2);
    }

    [Fact]
    public async Task RemoveOwnershipAsync_RemovesOnlyExplicitOwner()
    {
        WorkloadEntry pointerEntry = NewPointerEntry("pkg.win-x64", "1.0.0");
        WorkloadEntry entry = new()
        {
            PackageId = pointerEntry.PackageId,
            PackageVersion = pointerEntry.PackageVersion,
            Kind = pointerEntry.Kind,
            RuntimeIdentifier = pointerEntry.RuntimeIdentifier,
            LogicalPackage = pointerEntry.LogicalPackage,
            InstallRefCount = 2,
        };
        await _store.SaveWorkloadAsync(entry, TestContext.Current.CancellationToken);

        WorkloadOwnershipRemovalResult result = await _store.RemoveOwnershipAsync(
            entry.PackageId, entry.PackageVersion, WorkloadOwnershipKind.Explicit,
            TestContext.Current.CancellationToken);

        result.OwnershipRemoved.Should().BeTrue();
        result.EntryRemoved.Should().BeFalse();
        result.Entry!.IsImplicitlyInstalled.Should().BeTrue();
        result.Entry.LogicalPackage.Should().NotBeNull();
        result.Entry.InstallRefCount.Should().Be(1);
    }

    [Fact]
    public async Task MoveLogicalOwnershipAsync_RetainsExplicitOldRow()
    {
        WorkloadEntry oldEntry = new()
        {
            PackageId = "pkg.win-x64",
            PackageVersion = "1.0.0",
            RuntimeIdentifier = "win-x64",
            LogicalPackage = NewPointerEntry("pkg.win-x64", "1.0.0").LogicalPackage,
            InstallRefCount = 2,
        };
        await _store.SaveWorkloadAsync(oldEntry, TestContext.Current.CancellationToken);

        WorkloadOwnershipMoveResult result = await _store.MoveLogicalOwnershipAsync(
            oldEntry.PackageId, oldEntry.PackageVersion, NewPointerEntry("pkg.win-x64", "2.0.0"),
            TestContext.Current.CancellationToken);

        result.PreviousEntryRemoved.Should().BeFalse();
        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        WorkloadEntry retained = entries.Should().ContainSingle(e => e.PackageVersion == "1.0.0").Subject;
        retained.IsImplicitlyInstalled.Should().BeFalse();
        retained.LogicalPackage.Should().BeNull();
        retained.InstallRefCount.Should().Be(1);
        entries.Should().ContainSingle(e => e.PackageVersion == "2.0.0");
    }

    [Fact]
    public async Task MoveLogicalOwnershipAsync_RemovesOldRow_WhenLogicalOwnershipIsFinalOwner()
    {
        WorkloadEntry oldEntry = NewPointerEntry("pkg.win-x64", "1.0.0");
        await _store.SaveWorkloadAsync(oldEntry, TestContext.Current.CancellationToken);

        WorkloadOwnershipMoveResult result = await _store.MoveLogicalOwnershipAsync(
            oldEntry.PackageId, oldEntry.PackageVersion, NewPointerEntry("pkg.win-x64", "2.0.0"),
            TestContext.Current.CancellationToken);

        result.PreviousEntryRemoved.Should().BeTrue();
        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        WorkloadEntry moved = entries.Should().ContainSingle().Subject;
        moved.PackageVersion.Should().Be("2.0.0");
        moved.IsImplicitlyInstalled.Should().BeTrue();
        moved.LogicalPackage.Should().NotBeNull();
        moved.InstallRefCount.Should().Be(1);
    }

    [Fact]
    public async Task MoveExplicitOwnershipAsync_RetainsLogicalOldRow()
    {
        WorkloadEntry oldEntry = new()
        {
            PackageId = "pkg.win-x64",
            PackageVersion = "1.0.0",
            RuntimeIdentifier = "win-x64",
            LogicalPackage = NewPointerEntry("pkg.win-x64", "1.0.0").LogicalPackage,
            InstallRefCount = 2,
        };
        await _store.SaveWorkloadAsync(oldEntry, TestContext.Current.CancellationToken);

        WorkloadOwnershipMoveResult result = await _store.MoveExplicitOwnershipAsync(
            oldEntry.PackageId, oldEntry.PackageVersion, NewEntry("pkg.win-x64", "2.0.0"),
            TestContext.Current.CancellationToken);

        result.PreviousEntryRemoved.Should().BeFalse();
        IReadOnlyList<WorkloadEntry> entries = await _store.GetWorkloadsAsync(TestContext.Current.CancellationToken);
        WorkloadEntry retained = entries.Should().ContainSingle(e => e.PackageVersion == "1.0.0").Subject;
        retained.IsImplicitlyInstalled.Should().BeTrue();
        retained.LogicalPackage.Should().NotBeNull();
        retained.InstallRefCount.Should().Be(1);
        WorkloadEntry moved = entries.Should().ContainSingle(e => e.PackageVersion == "2.0.0").Subject;
        moved.IsImplicitlyInstalled.Should().BeFalse();
        moved.InstallRefCount.Should().Be(1);
    }

    [Fact]
    public async Task MoveLogicalOwnershipAsync_WritesRegistryOnce()
    {
        var store = new CountingSerializeStore(_paths);
        WorkloadEntry oldEntry = NewPointerEntry("pkg.win-x64", "1.0.0");
        await store.SaveWorkloadAsync(oldEntry, TestContext.Current.CancellationToken);
        store.ResetSerializeCount();

        await store.MoveLogicalOwnershipAsync(
            oldEntry.PackageId, oldEntry.PackageVersion, NewPointerEntry("pkg.win-x64", "2.0.0"),
            TestContext.Current.CancellationToken);

        store.SerializeCount.Should().Be(1);
    }

    [Fact]
    public void WorkloadKindJsonConverter_RoundTripsRidPointerWireValue()
    {
        string json = JsonSerializer.Serialize(
            new WorkloadMetadata
            {
                Schema = WorkloadManifestSchema.PackageManifestV1Schema,
                Kind = WorkloadKind.RidPointer,
                Packages = new Dictionary<string, string> { ["win-x64"] = "pkg.win-x64" },
            },
            WorkloadJsonContext.Default.WorkloadMetadata);

        json.Should().Contain("\"kind\":\"rid-pointer\"");
        WorkloadMetadata actual = JsonSerializer.Deserialize(json, WorkloadJsonContext.Default.WorkloadMetadata)!;
        actual.Kind.Should().Be(WorkloadKind.RidPointer);
    }

    private static WorkloadEntry NewEntry(string packageId, string version, string entryAssembly = "x.dll")
        => new()
        {
            PackageId = packageId,
            PackageVersion = version,
            EntryPoint = new EntryPointSpec { AssemblyPath = entryAssembly, Type = "X" },
        };

    private static WorkloadEntry NewPointerEntry(string packageId, string version)
        => new()
        {
            PackageId = packageId,
            PackageVersion = version,
            Kind = WorkloadKind.Content,
            RuntimeIdentifier = "win-x64",
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = "pkg",
                PackageVersion = version,
                Aliases = ["pkg"],
                DisplayName = "Package",
                Description = "Logical package.",
                Source = "https://example.test/v3/index.json",
            },
            InstallRefCount = 1,
        };

    private sealed class ThrowingSerializeStore(IWorkloadPaths paths) : WorkloadStore(paths)
    {
        internal override Task SerializeAsync(Stream stream, WorkloadRegistry registry, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }

    private sealed class SignalingSerializeStore(IWorkloadPaths paths, TaskCompletionSource serialized) : WorkloadStore(paths)
    {
        internal override async Task SerializeAsync(Stream stream, WorkloadRegistry registry, CancellationToken cancellationToken)
        {
            await base.SerializeAsync(stream, registry, cancellationToken);
            serialized.TrySetResult();
        }
    }

    private sealed class CountingSerializeStore(IWorkloadPaths paths) : WorkloadStore(paths)
    {
        public int SerializeCount { get; private set; }

        public void ResetSerializeCount()
            => SerializeCount = 0;

        internal override Task SerializeAsync(Stream stream, WorkloadRegistry registry, CancellationToken cancellationToken)
        {
            SerializeCount++;
            return base.SerializeAsync(stream, registry, cancellationToken);
        }
    }
}
