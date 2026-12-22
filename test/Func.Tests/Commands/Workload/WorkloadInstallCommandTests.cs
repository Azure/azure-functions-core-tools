// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Commands.Workload;

public class WorkloadInstallCommandTests
{
    private readonly TestInteractionService _interaction = new();
    private readonly IWorkloadInstaller _installer = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkloadCatalog _catalog = Substitute.For<IWorkloadCatalog>();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();

    private static readonly Microsoft.Extensions.Options.IOptions<WorkloadCatalogOptions> _testCatalogOptions
        = Microsoft.Extensions.Options.Options.Create(new WorkloadCatalogOptions());

    // Real command (not a substitute) — install confirms-yes by Parse+Invoke
    // through this instance, so the same _installer / _store mocks back it.
    private WorkloadUpdateCommand UpdateCommand() => new(_interaction, _installer, _store, _testCatalogOptions);

    private WorkloadPackageSource NewPackageSource() =>
        new(_catalog, Substitute.For<IWorkloadPackageInspector>(), _testCatalogOptions, new BundleVersionChannelPolicy());

    private WorkloadInstallCommand NewInstall() =>
        new(_interaction, _installer, NewPackageSource(), _store, UpdateCommand(), _testCatalogOptions,
            new WorkloadRuntimeIdentifierProvider());

    [Fact]
    public void Install_HasExpectedArgsAndOptions()
    {
        var cmd = NewInstall();
        cmd.Arguments.Should().ContainSingle(a => a.Name == "id");
        cmd.Options.Should().Contain(o => o.Name == "--force");
        cmd.Options.Should().Contain(o => o.Name == "--version");
        cmd.Options.Should().Contain(o => o.Name == "--source");
        cmd.Options.Should().Contain(o => o.Name == "--prerelease");
    }

    [Fact]
    public async Task Install_PackageId_RoutesToCatalogInstaller()
    {
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload", null, null, (bool?)null, false, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_AllOptionsForwarded()
    {
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(
            cmd,
            "Test.Workload",
            "--version", "2.0.0-beta.1",
            "--source", "https://example/v3/index.json",
            "--prerelease",
            "--exact",
            "--force");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload",
            Arg.Is<NuGetVersion>(v => v != null && v.ToNormalizedString() == "2.0.0-beta.1"),
            "https://example/v3/index.json",
            true,
            true,
            true,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_AlreadyInstalledExplicitDualOwnedPackage_UpdatesPhysicalIdentity()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.0.0",
                Aliases = ["implementation"],
                RuntimeIdentifier = "win-x64",
                IsImplicitlyInstalled = false,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Test.Workload",
                    PackageVersion = "1.0.0",
                    Aliases = ["test"],
                },
                InstallRefCount = 2,
            },
        ]);
        _installer.UpdateAsync(
                "Test.Workload.win-x64",
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadUpdateResult(
                new WorkloadEntry { PackageId = "Test.Workload.win-x64", PackageVersion = "1.1.0" },
                "1.0.0",
                NoUpdateAvailable: false));
        _installer.UpdateAsync(
                "Test.Workload",
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                WorkloadOwnershipKind.Logical,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadUpdateResult(
                new WorkloadEntry
                {
                    PackageId = "Test.Workload.win-x64",
                    PackageVersion = "1.1.0",
                    IsImplicitlyInstalled = true,
                    LogicalPackage = new LogicalPackage
                    {
                        PackageId = "Test.Workload",
                        PackageVersion = "1.1.0",
                        Aliases = ["test"],
                    },
                },
                "1.0.0",
                NoUpdateAvailable: false));
        var interaction = new InteractiveTestInteractionService();
        var update = new WorkloadUpdateCommand(interaction, _installer, _store, _testCatalogOptions);
        var cmd = new WorkloadInstallCommand(
            interaction, _installer, NewPackageSource(), _store, update, _testCatalogOptions, new WorkloadRuntimeIdentifierProvider());

        int exit = await InvokeAsync(cmd, "Test.Workload.win-x64", "--exact");

        exit.Should().Be(0);
        await _installer.Received(1).UpdateAsync(
            "Test.Workload.win-x64",
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool?>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().UpdateAsync(
            "Test.Workload",
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool?>(),
            Arg.Any<bool>(),
            WorkloadOwnershipKind.Logical,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_AmbiguousInstalledLogicalAlias_ThrowsBeforeInstalling()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "First.Workload.win-x64",
                PackageVersion = "1.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "First.Workload",
                    PackageVersion = "1.0.0",
                    Aliases = ["shared"],
                },
            },
            new WorkloadEntry
            {
                PackageId = "Second.Workload.win-x64",
                PackageVersion = "1.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Second.Workload",
                    PackageVersion = "1.0.0",
                    Aliases = ["shared"],
                },
            },
        ]);
        var cmd = NewInstall();

        GracefulException ex = (await FluentActions.Awaiting(
            () => InvokeAsync(cmd, "shared")).Should().ThrowExactlyAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("matches multiple installed workloads");
        ex.Message.Should().Contain("First.Workload");
        ex.Message.Should().Contain("Second.Workload");
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_AmbiguousInstalledExplicitAlias_ThrowsBeforeInstalling()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "First.Workload",
                PackageVersion = "1.0.0",
                Aliases = ["shared"],
                IsImplicitlyInstalled = false,
            },
            new WorkloadEntry
            {
                PackageId = "Second.Workload",
                PackageVersion = "1.0.0",
                Aliases = ["shared"],
                IsImplicitlyInstalled = false,
            },
        ]);
        var cmd = NewInstall();

        GracefulException ex = (await FluentActions.Awaiting(
            () => InvokeAsync(cmd, "shared")).Should().ThrowExactlyAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("matches multiple installed workloads");
        ex.Message.Should().Contain("First.Workload");
        ex.Message.Should().Contain("Second.Workload");
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_ShortAliases_VAndF_Forward()
    {
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload", "-v", "1.2.3", "-f");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload",
            Arg.Is<NuGetVersion>(v => v != null && v.ToNormalizedString() == "1.2.3"),
            null,
            (bool?)null,
            false,
            true,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_ExactShortAlias_E_Forwards()
    {
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "test.workload", "-e");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "test.workload", null, null, (bool?)null, true, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_LocalFolderSource_TreatedAsCatalogSource()
    {
        // --source can be a folder path; the catalog (LocalFolderSourceClient)
        // handles it. The CLI does not special-case paths.
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload", "--source", "/tmp/local-feed");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload", null, "/tmp/local-feed", (bool?)null, false, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Install_InvalidVersion_FailsValidation()
    {
        var cmd = NewInstall();
        var root = new RootCommand();
        root.Subcommands.Add(cmd);

        ParseResult parse = root.Parse([cmd.Name, "Test.Workload", "--version", "not-semver"]);

        parse.Errors.Should().NotBeEmpty();
        parse.Errors.Should().Contain(e => e.Message.Contains("not a valid semver"));
    }

    [Fact]
    public void Install_MissingPackageArg_FailsValidation()
    {
        var cmd = NewInstall();
        var root = new RootCommand();
        root.Subcommands.Add(cmd);

        ParseResult parse = root.Parse([cmd.Name]);

        parse.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Install_WhitespaceArg_FailsValidation()
    {
        var cmd = NewInstall();
        var root = new RootCommand();
        root.Subcommands.Add(cmd);

        ParseResult parse = root.Parse([cmd.Name, "   "]);

        parse.Errors.Should().NotBeEmpty();
        parse.Errors.Should().Contain(e => e.Message.Contains("workload id is required"));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_WritesIdempotentMessage()
    {
        StubCatalogResult(alreadyInstalled: true);

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:")
                && l.Contains("already installed")
                && l.Contains("test.workload"));
    }

    [Fact]
    public async Task Install_ContentKind_MessageMentionsContentPath()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry
                {
                    PackageId = "test.content",
                    PackageVersion = "1.0.0",
                    Kind = WorkloadKind.Content,
                    Source = "https://api.nuget.org/v3/index.json",
                },
                AlreadyInstalled: false));

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "test.content");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("SUCCESS:")
                && l.Contains("content at")
                && l.Contains("api.nuget.org"));
    }

    [Fact]
    public async Task Install_AmbiguousAlias_GracefulException()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new AmbiguousPackageMatchException(
                "myalias", new[] { "Pkg.A", "Pkg.B" }));

        var cmd = NewInstall();
        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(cmd, "myalias")).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("myalias");
        ex.Message.Should().Contain("--exact");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task Install_PackageNotFound_GracefulException()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new WorkloadPackageNotFoundException("not on any source"));

        var cmd = NewInstall();
        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(cmd, "Test.Workload")).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("not on any source");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task Install_InvalidWorkload_GracefulException()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new InvalidWorkloadException("bad package"));

        var cmd = NewInstall();
        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(cmd, "Test.Workload")).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Be("bad package");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task Install_BrokenInstall_SurfacesInstallerMessageAsUserError()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException(
                "Workload 'x' version '1' is already installed at '/p' but is missing from the registry."));

        var cmd = NewInstall();
        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(cmd, "Test.Workload")).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("missing from the registry");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task Install_UnexpectedException_PropagatesUnchanged()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new NullReferenceException("oops"));

        var cmd = NewInstall();
        await FluentActions.Awaiting(() => InvokeAsync(cmd, "Test.Workload")).Should().ThrowAsync<NullReferenceException>();
    }

    [Fact]
    public async Task Install_LocalNupkgPath_RoutesToLocalInstaller()
    {
        string tempPkg = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.nupkg");
        await File.WriteAllBytesAsync(tempPkg, [0x50, 0x4B], TestContext.Current.CancellationToken);
        try
        {
            _installer.InstallFromPackageAsync(tempPkg, Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
                .Returns(new WorkloadInstallResult(
                    new WorkloadEntry
                    {
                        PackageId = "test.workload",
                        PackageVersion = "1.0.0",
                        EntryPoint = new EntryPointSpec { AssemblyPath = "x.dll", Type = "T" },
                    },
                    AlreadyInstalled: false));

            var cmd = NewInstall();
            int exit = await InvokeAsync(cmd, tempPkg);

            exit.Should().Be(0);
            await _installer.Received(1).InstallFromPackageAsync(
                tempPkg, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
            await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
                default!, default, default, default, default, default, default,
                cancellationToken: TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(tempPkg);
        }
    }

    [Fact]
    public async Task Install_MissingLocalNupkgPath_RoutesToLocalInstallerAndReportsMissingFile()
    {
        // A .nupkg path that does not exist must still route to the local
        // installer so the user gets a clear "does not exist" error instead
        // of an obscure catalog-resolution failure (#5479).
        string missingPkg = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}-missing.nupkg");

        _installer.InstallFromPackageAsync(missingPkg, Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Throws(new FileNotFoundException($"Package file '{missingPkg}' does not exist.", missingPkg));

        var cmd = NewInstall();
        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(cmd, missingPkg)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("does not exist");
        ex.IsUserError.Should().BeTrue();
        await _installer.Received(1).InstallFromPackageAsync(
            missingPkg, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Install_AlreadyInstalled_NonInteractive_ReturnsOneAndDoesNotInstall()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry
            {
                PackageId = "Test.Workload",
                PackageVersion = "1.0.0",
                Aliases = ["test"],
            },
        });

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload");

        exit.Should().Be(1);
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
            Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:") && l.Contains("azfunc workload update Test.Workload"));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_AliasMatch_NonInteractive_HintsCanonicalId()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry
            {
                PackageId = "Test.Workload",
                PackageVersion = "1.2.3",
                Aliases = ["different-first-alias", "alias1"],
            },
        });

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "alias1");

        exit.Should().Be(1);
        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:")
            && l.Contains("alias1")
            && l.Contains("1.2.3")
            && l.Contains("azfunc workload update Test.Workload"));
    }

    [Fact]
    public async Task Install_AlreadyInstalledLogicalAlias_HintsPointerIdentity()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.2.3",
                RuntimeIdentifier = "win-x64",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Test.Workload",
                    PackageVersion = "1.2.3",
                    Aliases = ["test"],
                },
            },
        ]);

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "test");

        exit.Should().Be(1);
        _interaction.Lines.Should().Contain(line =>
            line.StartsWith("HINT:", StringComparison.Ordinal)
            && line.Contains("azfunc workload update Test.Workload", StringComparison.Ordinal)
            && line.Contains("1.2.3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_AliasMatch_NonInteractive_HintsCanonicalIdWhenNoAlias()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry
            {
                PackageId = "Test.Workload",
                PackageVersion = "1.2.3",
                Aliases = [],
            },
        });

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload");

        exit.Should().Be(1);
        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:") && l.Contains("Test.Workload") && l.Contains("1.2.3"));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_ExactSkipsAliasMatch_ProceedsToInstall()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry
            {
                PackageId = "Test.Workload",
                PackageVersion = "1.0.0",
                Aliases = ["alias1"],
            },
        });
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "alias1", "--exact");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "alias1", null, null, (bool?)null, true, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_PhysicalPackageWithOnlyLogicalOwnership_AddsExplicitOwnership()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Test.Workload",
                    PackageVersion = "1.0.0",
                    Aliases = ["test"],
                },
            },
        ]);
        StubCatalogResult(packageId: "Test.Workload.win-x64");

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload.win-x64", "--exact");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload.win-x64",
            null,
            null,
            (bool?)null,
            true,
            false,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_OlderThanInstalledVersion_RequiresUninstallBeforeInstalling()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "0.8.0", Aliases = ["test"] },
            new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "1.0.0", Aliases = ["test"] },
        ]);
        StubCatalogAlias("test.workload", "0.9.0");

        var cmd = NewInstall();
        GracefulException error = (await FluentActions.Awaiting(() => InvokeAsync(cmd, "test", "--version", "0.9.0"))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("azfunc workload uninstall Test.Workload --version 1.0.0 --exact")
            .And.Contain("then install 0.9.0")
            .And.Contain("If other versions remain installed, retry with --force")
            .And.NotContain("0.8.0")
            .And.NotContain("azfunc workload update");
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Install_OlderPhysicalPackageWithNewerLogicalOwnedCopy_RequiresUninstallBeforeInstalling(bool exact)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "2.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage { PackageId = "Test.Workload", PackageVersion = "0.9.0" },
            },
        ]);
        var version = NuGetVersion.Parse("1.0.0");
        _catalog.ResolveVersionAsync("Test.Workload.win-x64", version, null, Arg.Any<CancellationToken>())
            .Returns(new ResolvedPackage("Test.Workload.win-x64", version, new PackageSource("https://example.test/v3/index.json")));
        StubCatalogAlias("Test.Workload.win-x64", "1.0.0");
        string[] args = exact
            ? ["Test.Workload.win-x64", "--exact", "--version", "1.0.0"]
            : ["test", "--version", "1.0.0"];

        GracefulException error = (await FluentActions.Awaiting(() => InvokeAsync(NewInstall(), args))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("azfunc workload uninstall Test.Workload --version 0.9.0 --exact")
            .And.Contain("then install 1.0.0")
            .And.NotContain("azfunc workload uninstall Test.Workload.win-x64");
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("test", false)]
    [InlineData("Test.Workload.win-x64", true)]
    public async Task Install_OlderVersionNotInCatalog_ReportsMissingVersionInsteadOfUninstall(string identifier, bool exact)
    {
        const string version = "0.0.1-nope";
        const string source = "https://example.test/v3/index.json";
        var requestedVersion = NuGetVersion.Parse(version);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.0.0-rc.1",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage { PackageId = "Test.Workload", PackageVersion = "1.0.0-rc.1", Aliases = ["test"] },
            },
        ]);
        _catalog.SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>()).Returns([]);
        _catalog.ResolveVersionAsync(identifier, requestedVersion, source, Arg.Any<CancellationToken>()).Returns((ResolvedPackage?)null);
        string[] args = exact
            ? [identifier, "--version", version, "--source", source, "--exact"]
            : [identifier, "--version", version, "--source", source];

        GracefulException error = (await FluentActions.Awaiting(() => InvokeAsync(NewInstall(), args))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain($"Version '{version}' was not found").And.NotContain("uninstall");
        await _catalog.Received(1).ResolveVersionAsync(identifier, requestedVersion, source, Arg.Any<CancellationToken>());
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Install_OlderRequestResolvesToDifferentPackage_DoesNotRequireUninstall()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "2.0.0", Aliases = ["test"] }]);
        StubCatalogAlias("Other.Workload", "1.0.0");
        StubCatalogResult(packageId: "Other.Workload");

        int exit = await InvokeAsync(NewInstall(), "test", "--version", "1.0.0");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(line => line.Contains("Installed workload 'Other.Workload' version '1.0.0'"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Install_AliasResolvesToAnOlderVersionOfInstalledPackage_RequiresUninstall(bool logicalTarget, bool aliasAlreadyInstalled)
    {
        var target = new WorkloadEntry
        {
            PackageId = logicalTarget ? "Other.Workload.win-x64" : "Other.Workload",
            PackageVersion = "3.0.0",
            IsImplicitlyInstalled = logicalTarget,
            LogicalPackage = logicalTarget ? new LogicalPackage { PackageId = "Other.Workload", PackageVersion = "3.0.0" } : null,
        };
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            aliasAlreadyInstalled
                ? [new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "2.0.0", Aliases = ["test"] }, target]
                : [target]);
        StubCatalogAlias("other.workload", "1.0.0");
        StubCatalogResult(packageId: "Other.Workload");

        GracefulException error = (await FluentActions.Awaiting(
                () => InvokeAsync(NewInstall(), "test", "--version", "1.0.0"))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("azfunc workload uninstall Other.Workload --version 3.0.0 --exact")
            .And.NotContain("azfunc workload uninstall Test.Workload");
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Install_AliasWithNoNewerInstalledWorkload_DoesNotResolveBeforeInstalling()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadEntry { PackageId = "Other.Workload", PackageVersion = "0.8.0" }]);
        StubCatalogResult();

        int exit = await InvokeAsync(NewInstall(), "test", "--version", "1.0.0");

        exit.Should().Be(0);
        await _catalog.DidNotReceive().SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>());
        await _installer.Received(1).InstallFromCatalogAsync(
            "test", NuGetVersion.Parse("1.0.0"), null, (bool?)null, false, false,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_OlderVersionMissingRidImplementation_ReportsMissingImplementationInsteadOfUninstall()
    {
        var version = NuGetVersion.Parse("1.0.0");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "2.0.0" }]);
        var target = new ResolvedPackage("Test.Workload", version, new PackageSource("https://example.test/v3/index.json"));
        _catalog.ResolveVersionAsync("Test.Workload", version, null, Arg.Any<CancellationToken>()).Returns(target);
        _installer.EnsureCatalogTargetAvailableAsync(target, true, Arg.Any<CancellationToken>())
            .ThrowsAsync(new WorkloadPackageNotFoundException("No implementation for win-arm64."));

        GracefulException error = (await FluentActions.Awaiting(
                () => InvokeAsync(NewInstall(), "Test.Workload", "--exact", "--version", "1.0.0", "--allow-untrusted"))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Be("No implementation for win-arm64.");
        await _installer.DidNotReceiveWithAnyArgs().InstallFromCatalogAsync(
            default!, default, default, default, default, default, default, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Install_OlderVersionWithUnknownRid_ReportsGracefulErrorInsteadOfStackTrace()
    {
        var version = NuGetVersion.Parse("1.0.0");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadEntry { PackageId = "Test.Workload", PackageVersion = "2.0.0" }]);
        var target = new ResolvedPackage("Test.Workload", version, new PackageSource("https://example.test/v3/index.json"));
        _catalog.ResolveVersionAsync("Test.Workload", version, null, Arg.Any<CancellationToken>()).Returns(target);
        _installer.EnsureCatalogTargetAvailableAsync(target, true, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("Unable to determine the current runtime identifier."));

        GracefulException error = (await FluentActions.Awaiting(
                () => InvokeAsync(NewInstall(), "Test.Workload", "--exact", "--version", "1.0.0", "--allow-untrusted"))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Be("Unable to determine the current runtime identifier.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Install_OlderVersionWithForce_WarnsHowToRemoveAllBlockingOwners(bool logicalInstall)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "2.0.0",
                LogicalPackage = new LogicalPackage { PackageId = "Test.Workload", PackageVersion = "2.0.0" },
            },
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.1.0",
            },
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "1.2.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage { PackageId = "Test.Workload", PackageVersion = "1.2.0" },
            },
            new WorkloadEntry
            {
                PackageId = "Test.Workload.win-x64",
                PackageVersion = "3.0.0",
                RuntimeIdentifier = "other-runtime",
            },
        ]);
        var version = NuGetVersion.Parse("1.0.0");
        _installer.InstallFromCatalogAsync(
                "test", version, null, null, false, true, Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry
                {
                    PackageId = "Test.Workload.win-x64",
                    PackageVersion = "1.0.0",
                    Kind = WorkloadKind.Workload,
                    LogicalPackage = logicalInstall ? new LogicalPackage { PackageId = "Test.Workload", PackageVersion = "1.0.0" } : null,
                },
                AlreadyInstalled: false));

        int exit = await InvokeAsync(NewInstall(), "test", "--version", "1.0.0", "--force");

        exit.Should().Be(0);
        _interaction.Lines.Should().ContainSingle(l => l.StartsWith("WARNING:")
            && l.Contains("won't load 1.0.0 while a newer compatible version is installed")
            && l.Contains("azfunc workload uninstall Test.Workload --version 2.0.0 --exact")
            && l.Contains("azfunc workload uninstall Test.Workload.win-x64 --version 2.0.0 --exact")
            && l.Contains("azfunc workload uninstall Test.Workload.win-x64 --version 1.1.0 --exact")
            && l.Contains("azfunc workload uninstall Test.Workload --version 1.2.0 --exact")
            && !l.Contains("azfunc workload uninstall Test.Workload.win-x64 --version 1.2.0 --exact")
            && !l.Contains("3.0.0"));
        _interaction.Lines.Should().NotContain(l => l.Contains("azfunc workload update"));
        await _installer.DidNotReceiveWithAnyArgs().FindNewerVersionAsync(default!, default!, default, default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Install_NewerCatalogVersionAvailable_WritesHint()
    {
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry { PackageId = "test.workload", PackageVersion = "1.0.0" },
                AlreadyInstalled: false));
        _installer.FindNewerVersionAsync("test.workload", NuGetVersion.Parse("1.0.0"), null, null, Arg.Any<CancellationToken>())
            .Returns("2.0.0");

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload", "--version", "1.0.0");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("HINT:")
            && l.Contains("newer version of 'test.workload' is available: 2.0.0"));
        _interaction.Lines.Should().NotContain(l => l.Contains("azfunc workload update"));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_ForceSkipsPromptAndInstalls()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry
            {
                PackageId = "Test.Workload",
                PackageVersion = "1.0.0",
                Aliases = ["test"],
            },
        });
        StubCatalogResult();

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload", "--force");

        exit.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            "Test.Workload", null, null, (bool?)null, false, true, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
        await _store.DidNotReceive().GetWorkloadsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_PassesProgressReporter_AndRendersDescriptionUpdates()
    {
        // Drive the captured IProgress<...> as if the installer were emitting
        // real phase reports; we should see the descriptions land on the
        // recording progress context so the user sees them as bar labels.
        IProgress<WorkloadInstallProgress>? captured = null;
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Do<IProgress<WorkloadInstallProgress>?>(p => captured = p),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                captured?.Report(new WorkloadInstallProgress(WorkloadInstallPhase.Resolving, "Resolving workload 'Test.Workload'"));
                captured?.Report(new WorkloadInstallProgress(WorkloadInstallPhase.Downloading, "Downloading 'test.workload' 1.0.0"));
                captured?.Report(new WorkloadInstallProgress(WorkloadInstallPhase.Extracting, "Extracting workload 'test.workload' 1.0.0"));
                captured?.Report(new WorkloadInstallProgress(WorkloadInstallPhase.Registering, "Registering workload 'test.workload' 1.0.0"));
                return new WorkloadInstallResult(
                    new WorkloadEntry
                    {
                        PackageId = "test.workload",
                        PackageVersion = "1.0.0",
                        EntryPoint = new EntryPointSpec { AssemblyPath = "x.dll", Type = "T" },
                    },
                    AlreadyInstalled: false);
            });

        var cmd = NewInstall();
        int exit = await InvokeAsync(cmd, "Test.Workload");

        exit.Should().Be(0);
        captured.Should().NotBeNull();
        _interaction.Lines.Should().Contain(l => l.StartsWith("PROGRESS:", StringComparison.Ordinal) && l.Contains("Installing workload 'Test.Workload'", StringComparison.Ordinal));
        _interaction.Lines.Should().Contain(l => l == "PROGRESS: Resolving workload 'Test.Workload'");
        _interaction.Lines.Should().Contain(l => l == "PROGRESS: Downloading 'test.workload' 1.0.0");
        _interaction.Lines.Should().Contain(l => l == "PROGRESS: Extracting workload 'test.workload' 1.0.0");
        _interaction.Lines.Should().Contain(l => l == "PROGRESS: Registering workload 'test.workload' 1.0.0");
    }

    private void StubCatalogAlias(string packageId, string version) =>
        _catalog.SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>())
            .Returns([new CatalogSearchResult(
                packageId, NuGetVersion.Parse(version), null, null, ["test"], new PackageSource("https://example.test/v3/index.json"))]);

    private void StubCatalogResult(bool alreadyInstalled = false, string packageId = "test.workload") =>
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry
                {
                    PackageId = packageId,
                    PackageVersion = "1.0.0",
                    EntryPoint = new EntryPointSpec { AssemblyPath = "x.dll", Type = "T" },
                },
                alreadyInstalled));

    private static Task<int> InvokeAsync(WorkloadInstallCommand cmd, params string[] args)
    {
        var root = new RootCommand();
        root.Subcommands.Add(cmd);
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return root.Parse(new[] { cmd.Name }.Concat(args).ToArray()).InvokeAsync(config);
    }

    private sealed class InteractiveTestInteractionService : TestInteractionService
    {
        public override bool IsInteractive => true;
    }
}

// Separate fixture so the IsInteractive override doesn't bleed into the
// other tests that rely on the default (non-interactive) behavior.
public class WorkloadInstallNextStepsHintTests
{
    private readonly InteractiveTestInteractionService _interaction = new();
    private readonly IWorkloadInstaller _installer = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkloadPackageSource _packageSource = Substitute.For<IWorkloadPackageSource>();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();

    private static readonly Microsoft.Extensions.Options.IOptions<WorkloadCatalogOptions> _testCatalogOptions
        = Microsoft.Extensions.Options.Options.Create(new WorkloadCatalogOptions());

    private WorkloadInstallCommand NewInstall() => new(
        _interaction, _installer, _packageSource, _store, new WorkloadUpdateCommand(_interaction, _installer, _store, _testCatalogOptions),
        _testCatalogOptions, new WorkloadRuntimeIdentifierProvider());

    [Theory]
    [InlineData("Contoso.DevKit", "go")]
    [InlineData("Azure.Functions.Cli.Workloads.Python", "node")]
    public async Task Install_KnownFeaturePackage_PrintsSetupHint(string packageId, string expectedFeature)
    {
        StubInstall(packageId, stack: expectedFeature);

        await InvokeAsync(NewInstall(), packageId);

        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal)
            && l.Contains("Next steps:", StringComparison.Ordinal)
            && l.Contains($"azfunc setup --features {expectedFeature}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_BundlePackage_SuggestsRuntimeFeature()
    {
        StubInstall(IInstalledBundleWorkloads.BundleWorkloadPackageId);

        await InvokeAsync(NewInstall(), IInstalledBundleWorkloads.BundleWorkloadPackageId);

        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal)
            && l.Contains("azfunc setup --features runtime", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_HostPackage_SuggestsHostFeature()
    {
        const string hostPackageId = "Azure.Functions.Cli.Workloads.Host.osx-arm64";
        StubInstall(hostPackageId, rid: "osx-arm64");

        await InvokeAsync(NewInstall(), hostPackageId);

        _interaction.Lines.Should().Contain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal)
            && l.Contains("azfunc setup --features host", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_UnknownPackage_DoesNotPrintHint()
    {
        StubInstall("Third.Party.Workload");

        await InvokeAsync(NewInstall(), "Third.Party.Workload");

        _interaction.Lines.Should().NotContain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal) && l.Contains("Next steps:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_AlreadyInstalled_DoesNotPrintHint()
    {
        StubInstall("Azure.Functions.Cli.Workloads.Workers.go", alreadyInstalled: true);

        await InvokeAsync(NewInstall(), "Azure.Functions.Cli.Workloads.Workers.go");

        _interaction.Lines.Should().NotContain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal) && l.Contains("Next steps:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Install_NonInteractive_DoesNotPrintHint()
    {
        var nonInteractive = new TestInteractionService();
        StubInstall("Azure.Functions.Cli.Workloads.Workers.go");
        var cmd = new WorkloadInstallCommand(
            nonInteractive, _installer, _packageSource, _store, new WorkloadUpdateCommand(nonInteractive, _installer, _store, _testCatalogOptions),
            _testCatalogOptions, new WorkloadRuntimeIdentifierProvider());

        await InvokeAsync(cmd, "Azure.Functions.Cli.Workloads.Workers.go");

        nonInteractive.Lines.Should().NotContain(l =>
            l.StartsWith("HINT:", StringComparison.Ordinal) && l.Contains("Next steps:", StringComparison.Ordinal));
    }

    private void StubInstall(string packageId, bool alreadyInstalled = false, string? stack = null, string? rid = null) =>
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry
                {
                    PackageId = packageId,
                    PackageVersion = "1.0.0",
                    Stack = stack is null ? null : new(stack, "custom-runtime", "Custom title"),
                    RuntimeIdentifier = rid,
                    EntryPoint = new EntryPointSpec { AssemblyPath = "x.dll", Type = "T" },
                },
                alreadyInstalled));

    private static Task<int> InvokeAsync(WorkloadInstallCommand cmd, params string[] args)
    {
        var root = new RootCommand();
        root.Subcommands.Add(cmd);
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return root.Parse(new[] { cmd.Name }.Concat(args).ToArray()).InvokeAsync(config);
    }

    private sealed class InteractiveTestInteractionService : TestInteractionService
    {
        public override bool IsInteractive => true;
    }
}
