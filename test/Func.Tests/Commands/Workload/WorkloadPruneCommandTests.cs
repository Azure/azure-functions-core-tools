// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands.Workload;

public class WorkloadPruneCommandTests
{
    private readonly TestInteractionService _interaction = new();
    private readonly IWorkloadInstaller _installer = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();

    [Fact]
    public void Prune_HasExpectedArgsAndOptions()
    {
        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        cmd.Arguments.Should().ContainSingle(a => a.Name == "id");
        cmd.Options.Should().Contain(o => o.Name == "--exact");
    }

    [Fact]
    public async Task Prune_EmptyStore_HintsAndReturnsZero()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<WorkloadEntry>());

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("HINT:") && l.Contains("No workloads installed"));
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_SingleVersionPerPackage_NoOpHint()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0" },
            new WorkloadEntry { PackageId = "Pkg.B", PackageVersion = "2.0.0" },
        });

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("HINT:") && l.Contains("Nothing to prune"));
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_KeepsHighestVersion_RemovesOlderSideBySide()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0" },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "2.0.0" },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.5.0" },
        });
        _installer.UninstallIfSupersededAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        await _installer.Received(1).UninstallIfSupersededAsync("Pkg.A", "1.5.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
        await _installer.Received(1).UninstallIfSupersededAsync("Pkg.A", "1.0.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().UninstallIfSupersededAsync("Pkg.A", "2.0.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_ScopedById_OnlyTouchesThatPackage()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0" },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "2.0.0" },
            new WorkloadEntry { PackageId = "Pkg.B", PackageVersion = "1.0.0" },
            new WorkloadEntry { PackageId = "Pkg.B", PackageVersion = "2.0.0" },
        });
        _installer.UninstallIfSupersededAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd, "Pkg.A");

        exit.Should().Be(0);
        await _installer.Received(1).UninstallIfSupersededAsync("Pkg.A", "1.0.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().UninstallIfSupersededAsync("Pkg.B", Arg.Any<string>(), WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_ScopedByAlias_MatchesAlias()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0", Aliases = ["a"] },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "2.0.0", Aliases = ["a"] },
        });
        _installer.UninstallIfSupersededAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd, "a");

        exit.Should().Be(0);
        await _installer.Received(1).UninstallIfSupersededAsync("Pkg.A", "1.0.0", WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_AmbiguousExplicitAlias_ThrowsWithoutRemoving()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0", Aliases = ["shared"] },
            new WorkloadEntry { PackageId = "Pkg.B", PackageVersion = "1.0.0", Aliases = ["shared"] },
        ]);
        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);

        GracefulException ex = (await FluentActions.Awaiting(
            () => InvokeAsync(cmd, "shared")).Should().ThrowExactlyAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("matches multiple installed workloads");
        ex.Message.Should().Contain("Pkg.A");
        ex.Message.Should().Contain("Pkg.B");
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_AmbiguousLogicalAlias_ThrowsWithoutRemoving()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry
            {
                PackageId = "Pkg.A.win-x64",
                PackageVersion = "1.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Pkg.A",
                    PackageVersion = "1.0.0",
                    Aliases = ["shared"],
                },
            },
            new WorkloadEntry
            {
                PackageId = "Pkg.B.win-x64",
                PackageVersion = "1.0.0",
                IsImplicitlyInstalled = true,
                LogicalPackage = new LogicalPackage
                {
                    PackageId = "Pkg.B",
                    PackageVersion = "1.0.0",
                    Aliases = ["shared"],
                },
            },
        ]);
        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);

        GracefulException ex = (await FluentActions.Awaiting(
            () => InvokeAsync(cmd, "shared")).Should().ThrowExactlyAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("matches multiple installed workloads");
        ex.Message.Should().Contain("Pkg.A");
        ex.Message.Should().Contain("Pkg.B");
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            Arg.Any<string>(),
            Arg.Any<string>(),
            WorkloadOwnershipKind.Logical,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_Exact_DoesNotMatchAlias()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0", Aliases = ["a"] },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "2.0.0", Aliases = ["a"] },
        });

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd, "a", "--exact");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:") && l.Contains("'a' is not installed"));
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkloadOwnershipKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prune_LogicalPointer_KeepsHighestPointerVersion()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            LogicalEntry("Pkg.Pointer.win-x64", "1.0.0"),
            LogicalEntry("Pkg.Pointer.win-x64", "2.0.0"),
        ]);
        _installer.UninstallIfSupersededAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                WorkloadOwnershipKind.Logical,
                Arg.Any<CancellationToken>())
            .Returns(true);

        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd, "pointer");

        exit.Should().Be(0);
        await _installer.Received(1).UninstallIfSupersededAsync(
            "Pkg.Pointer",
            "1.0.0",
            WorkloadOwnershipKind.Logical,
            Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().UninstallIfSupersededAsync(
            "Pkg.Pointer",
            "2.0.0",
            WorkloadOwnershipKind.Logical,
            Arg.Any<CancellationToken>());

        static WorkloadEntry LogicalEntry(string physicalPackageId, string version) => new()
        {
            PackageId = physicalPackageId,
            PackageVersion = version,
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = "Pkg.Pointer",
                PackageVersion = version,
                Aliases = ["pointer"],
            },
        };
    }

    [Fact]
    public async Task Prune_WhitespaceArg_FailsValidation()
    {
        var cmd = new WorkloadPruneCommand(_interaction, _installer, _store);
        int exit = await InvokeAsync(cmd, "   ");

        exit.Should().NotBe(0);
        await _store.DidNotReceive().GetWorkloadsAsync(Arg.Any<CancellationToken>());
    }

    private static Task<int> InvokeAsync(WorkloadPruneCommand cmd, params string[] args)
    {
        var root = new RootCommand();
        root.Subcommands.Add(cmd);
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return root.Parse(new[] { cmd.Name }.Concat(args).ToArray()).InvokeAsync(config);
    }
}
