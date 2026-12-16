// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands.Workload;

public class WorkloadListCommandTests
{
    private readonly TestInteractionService _interaction = new();

    [Fact]
    public async Task EmptyList_WritesNoWorkloadsHint_ReturnsZero()
    {
        var cmd = new WorkloadListCommand(_interaction, Provider(), Substitute.For<IWorkloadStore>());
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("HINT: No workloads installed.");
        _interaction.Lines.Should().NotContain(l => l.StartsWith("TABLE:"));
    }

    [Fact]
    public async Task DefaultView_RendersCompactThreeColumnTable()
    {
        var workloads = new[]
        {
            NewInfo(
                displayName: ".NET", description: "C# / F# workload.",
                packageId: "Azure.Functions.Cli.Workloads.Dotnet",
                packageVersion: "1.0.0",
                aliases: ["dotnet", "dotnet-isolated"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("TABLE: [Aliases, Display Name, Version]");
        _interaction.Lines.Should().Contain("  ROW: [dotnet, dotnet-isolated, .NET, 1.0.0]");
    }

    [Fact]
    public async Task DefaultView_SortsByDisplayName()
    {
        var workloads = new[]
        {
            NewInfo("Python", "Pkg.Python", "1.0.0", ["python"]),
            NewInfo("Node.js", "Pkg.Node", "1.0.0", ["node"]),
            NewInfo(".NET", "Pkg.Dotnet", "1.0.0", ["dotnet"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd);

        var rows = _interaction.Lines.Where(l => l.StartsWith("  ROW:")).ToList();
        rows.Count.Should().Be(3);
        rows[0].Should().Contain(".NET");
        rows[1].Should().Contain("Node.js");
        rows[2].Should().Contain("Python");
    }

    [Fact]
    public async Task MissingAliases_RendersEmptyAliasCell()
    {
        var workloads = new[]
        {
            NewInfo(
                displayName: "Test Workload",
                packageId: "Azure.Functions.Cli.Workloads.Custom",
                packageVersion: "0.1.0",
                aliases: []),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd);

        string rowLine = _interaction.Lines.Single(l => l.StartsWith("  ROW:"));
        rowLine.Should().StartWith("  ROW: [, ");
        rowLine.Should().NotContain(", -, ");
    }

    [Fact]
    public async Task MissingDisplayName_FallsBackToPackageId()
    {
        WorkloadInfo[] workloads =
        [
            TestWorkloads.CreateContentInfo(
                packageId: "Azure.Functions.Cli.Workloads.Host",
                version: "4.0.0"),
        ];

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        int exit = await InvokeAsync(cmd);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("  ROW: [, Azure.Functions.Cli.Workloads.Host, 4.0.0]");
    }

    [Fact]
    public async Task Verbose_RendersCardWithFields()
    {
        var workloads = new[]
        {
            NewInfo(
                displayName: ".NET Development Stack", description: "C# / F# workload.",
                packageId: "Azure.Functions.Cli.Workloads.Dotnet",
                packageVersion: "1.0.0",
                aliases: ["dotnet"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        int exit = await InvokeAsync(cmd, includeRootVerbose: true, "--verbose");

        exit.Should().Be(0);
        _interaction.Lines.Should().NotContain(l => l.StartsWith("TABLE:"));
        _interaction.Lines.Should().Contain(".NET Development Stack");
        _interaction.Lines.Should().Contain(l => l.StartsWith("Version:") && l.EndsWith("1.0.0"));
        _interaction.Lines.Should().Contain(l => l.StartsWith("Package ID:") && l.EndsWith("Azure.Functions.Cli.Workloads.Dotnet"));
        _interaction.Lines.Should().Contain(l => l.StartsWith("Alias:") && l.EndsWith("dotnet"));
        _interaction.Lines.Should().Contain(l => l.StartsWith("Description:") && l.EndsWith("C# / F# workload."));
    }

    [Fact]
    public async Task Verbose_RendersFullDescriptionOnItsOwnLine()
    {
        string longDescription = new string('x', 200);
        var workloads = new[]
        {
            NewInfo(
                displayName: "Long", description: longDescription,
                packageId: "Pkg.Long",
                packageVersion: "1.0.0",
                aliases: ["long"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd, includeRootVerbose: true, "--verbose");

        // Card now puts description inline next to its label, so the full
        // string lands at the end of that line verbatim.
        _interaction.Lines.Should().Contain(l => l.StartsWith("Description:") && l.EndsWith(longDescription));
    }

    [Fact]
    public async Task Verbose_MultipleAliases_UsesPluralLabel()
    {
        var workloads = new[]
        {
            NewInfo(
                displayName: ".NET Development Stack",
                packageId: "Pkg.Dotnet",
                packageVersion: "1.0.0",
                aliases: ["dotnet", "dotnet-isolated"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd, includeRootVerbose: true, "--verbose");

        _interaction.Lines.Should().Contain(l => l.StartsWith("Aliases:") && l.EndsWith("dotnet, dotnet-isolated"));
    }

    [Fact]
    public async Task DefaultView_WritesSummaryFooter()
    {
        var workloads = new[]
        {
            NewInfo("A", "Pkg.A", "1.0.0", ["a"]),
            NewInfo("B", "Pkg.B", "1.0.0", ["b"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd);

        _interaction.Lines.Should().Contain("HINT: 2 workloads installed.");
    }

    [Fact]
    public async Task SingleEntry_SummaryUsesSingular()
    {
        var workloads = new[]
        {
            NewInfo("Only", "Pkg.Only", "1.0.0", ["only"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        await InvokeAsync(cmd);

        _interaction.Lines.Should().Contain("HINT: 1 workload installed.");
    }

    [Fact]
    public async Task List_Json_EmitsLoadedRowsAsJson()
    {
        var workloads = new[]
        {
            NewInfo(
                displayName: ".NET", description: "C#",
                packageId: "Azure.Functions.Cli.Workloads.Dotnet",
                packageVersion: "1.0.0",
                aliases: ["dotnet"]),
        };

        var cmd = new WorkloadListCommand(_interaction, Provider(workloads), Substitute.For<IWorkloadStore>());
        int exit = await InvokeAsync(cmd, "--format", "json");

        exit.Should().Be(0);
        _interaction.Lines.Should().NotContain(l => l.StartsWith("TABLE:"));
        string jsonLine = _interaction.Lines.Single(l => l.StartsWith("JSON:"));
        jsonLine.Should().Contain("\"packageId\":\"Azure.Functions.Cli.Workloads.Dotnet\"");
        jsonLine.Should().Contain("\"packageVersion\":\"1.0.0\"");
        // Loaded view omits the Loaded flag (null on the row, so JSON drops it).
        jsonLine.Should().NotContain("\"loaded\"");
    }

    [Fact]
    public async Task List_AllVersions_RendersGroupedOutputWithLoadedMarker()
    {
        var loaded = new[]
        {
            NewInfo(
                displayName: ".NET", description: "C#",
                packageId: "Pkg.A",
                packageVersion: "2.0.0",
                aliases: ["a"]),
        };

        var entries = new[]
        {
            new WorkloadEntry
            {
                PackageId = "Pkg.A",
                PackageVersion = "1.0.0",
                Aliases = ["a"],
            },
            new WorkloadEntry
            {
                PackageId = "Pkg.A",
                PackageVersion = "2.0.0",
                Aliases = ["a"],
            },
        };

        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(entries);

        var cmd = new WorkloadListCommand(_interaction, Provider(loaded), store);
        int exit = await InvokeAsync(cmd, "--all-versions");

        exit.Should().Be(0);
        _interaction.Lines.Should().NotContain(l => l.StartsWith("TABLE:"));
        // Header shows display name + alias in parentheses.
        _interaction.Lines.Should().Contain(".NET (a)");
        // Highest version first, marked as loaded.
        int loadedIndex = _interaction.Lines.ToList().FindIndex(l => l.Contains("2.0.0"));
        int olderIndex = _interaction.Lines.ToList().FindIndex(l => l.Contains("1.0.0"));
        (loadedIndex < olderIndex).Should().BeTrue();
        _interaction.Lines[loadedIndex].Should().Contain("(loaded)");
        _interaction.Lines[olderIndex].Should().NotContain("(loaded)");
        _interaction.Lines.Should().Contain("HINT: 1 workload, 2 versions installed.");
    }

    [Fact]
    public async Task List_AllVersions_Json_IncludesLoadedFlag()
    {
        var loaded = new[]
        {
            NewInfo(".NET", "Pkg.A", "2.0.0", ["a"]),
        };

        var entries = new[]
        {
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "1.0.0", Aliases = ["a"] },
            new WorkloadEntry { PackageId = "Pkg.A", PackageVersion = "2.0.0", Aliases = ["a"] },
        };

        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(entries);

        var cmd = new WorkloadListCommand(_interaction, Provider(loaded), store);
        await InvokeAsync(cmd, "--all-versions", "--format", "json");

        string jsonLine = _interaction.Lines.Single(l => l.StartsWith("JSON:"));
        jsonLine.Should().Contain("\"loaded\":true");
        jsonLine.Should().Contain("\"loaded\":false");
    }

    [Fact]
    public async Task List_Json_ProjectsLogicalAndPhysicalPointerDetails()
    {
        RuntimeWorkloadInfo loaded = NewInfo(
            "Physical implementation",
            "Pkg.Pointer.win-x64",
            "2.0.0",
            ["pointer"]);
        var entry = new WorkloadEntry
        {
            PackageId = "Pkg.Pointer.win-x64",
            PackageVersion = "2.0.0",
            Aliases = ["pointer"],
            RuntimeIdentifier = "win-x64",
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = "Pkg.Pointer",
                PackageVersion = "2.0.0",
                Aliases = ["pointer"],
                DisplayName = "Pointer workload",
                Description = "RID-selected workload",
            },
            InstallRefCount = 1,
        };
        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);

        var cmd = new WorkloadListCommand(_interaction, Provider(loaded), store);
        await InvokeAsync(cmd, "--format", "json");

        string jsonLine = _interaction.Lines.Single(line => line.StartsWith("JSON:", StringComparison.Ordinal));
        jsonLine.Should().Contain("\"packageId\":\"Pkg.Pointer\"");
        jsonLine.Should().Contain("\"physicalPackageId\":\"Pkg.Pointer.win-x64\"");
        jsonLine.Should().Contain("\"runtimeIdentifier\":\"win-x64\"");
        jsonLine.Should().Contain("\"ownership\":\"logical:Pkg.Pointer\"");
        jsonLine.Should().Contain("\"isExplicitlyInstalled\":false");
    }

    [Fact]
    public async Task List_SkippedIncompatibleWorkload_IsShownWithItsReason()
    {
        var entry = new WorkloadEntry { PackageId = "Pkg.Node", PackageVersion = "2.0.0", Aliases = ["node"], InstallRefCount = 1 };
        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([entry]);
        var incompatible = new IncompatibleWorkloads([new IncompatibleWorkload("Pkg.Node", "2.0.0", "requires a newer version of the Azure Functions CLI")]);

        var cmd = new WorkloadListCommand(_interaction, Provider(), store, incompatible);
        await InvokeAsync(cmd);
        await InvokeAsync(cmd, "--format", "json");

        _interaction.Lines.Should().Contain(l => l.StartsWith("  ROW:", StringComparison.Ordinal) && l.Contains("2.0.0 (incompatible)", StringComparison.Ordinal));
        _interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        _interaction.Lines.Should().Contain(l => l.StartsWith("JSON:", StringComparison.Ordinal) && l.Contains("\"incompatibleReason\":\"requires a newer version of the Azure Functions CLI", StringComparison.Ordinal));
    }

    [Fact]
    public async Task List_AllVersions_VersionSkippedAfterItWasRegistered_IsNotLoaded()
    {
        // A binary mismatch in Configure skips a version whose WorkloadInfo is already registered.
        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([new WorkloadEntry { PackageId = "Pkg.Node", PackageVersion = "2.0.0", Aliases = ["node"], InstallRefCount = 1 }]);
        var incompatible = new IncompatibleWorkloads([new IncompatibleWorkload("Pkg.Node", "2.0.0", "was built for a different Azure Functions CLI")]);
        var cmd = new WorkloadListCommand(_interaction, Provider([NewInfo("Node", "Pkg.Node", "2.0.0", ["node"])]), store, incompatible);

        await InvokeAsync(cmd, "--all-versions");

        _interaction.Lines.Should().ContainSingle(l => l.Contains("2.0.0", StringComparison.Ordinal) && !l.StartsWith("HINT:", StringComparison.Ordinal))
            .Which.Should().Contain("(incompatible)").And.NotContain("(loaded)");

        await InvokeAsync(cmd, "--all-versions", "--format", "json");

        string jsonLine = _interaction.Lines.Single(l => l.StartsWith("JSON:", StringComparison.Ordinal));
        jsonLine.Should().Contain("\"loaded\":false").And.Contain("\"incompatibleReason\":\"was built for a different Azure Functions CLI\"").And.NotContain("\"loaded\":true");
    }

    [Fact]
    public async Task List_SkippedVersionReplacedByOlderOne_ExplainsWhyAndCountsOneWorkload()
    {
        var store = Substitute.For<IWorkloadStore>();
        store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry { PackageId = "Pkg.Node", PackageVersion = "1.0.0", Aliases = ["node"], InstallRefCount = 1 },
            new WorkloadEntry { PackageId = "Pkg.Node", PackageVersion = "2.0.0", Aliases = ["node"], InstallRefCount = 1 },
        ]);
        var incompatible = new IncompatibleWorkloads([new IncompatibleWorkload("Pkg.Node", "2.0.0", "requires a newer version of the Azure Functions CLI")]);

        var cmd = new WorkloadListCommand(_interaction, Provider([NewInfo("Node", "Pkg.Node", "1.0.0", ["node"])]), store, incompatible);
        await InvokeAsync(cmd);

        _interaction.Lines.Should().Contain("HINT: Pkg.Node 2.0.0 is not used: requires a newer version of the Azure Functions CLI. Using 1.0.0 instead. Run 'func workload uninstall Pkg.Node --version 2.0.0' to remove it.");
        _interaction.Lines.Should().Contain("HINT: 1 workload, 2 versions installed.");
    }

    [Fact]
    public async Task List_HasFormatAndAllVersionsOptions()
    {
        var cmd = new WorkloadListCommand(_interaction, Provider(), Substitute.For<IWorkloadStore>());
        cmd.Options.Should().Contain(o => o.Name == "--format");
        cmd.Options.Should().NotContain(o => o.Name == "--json");
        cmd.Options.Should().Contain(o => o.Name == "--all-versions");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task List_FormatDefault_IsCaseInsensitiveAndRendersTable()
    {
        var cmd = new WorkloadListCommand(_interaction, Provider(NewInfo("Python", "Pkg.Python", "1.0.0", ["python"])), Substitute.For<IWorkloadStore>());

        int exit = await InvokeAsync(cmd, "--format", "DEFAULT");

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.StartsWith("TABLE:"));
        _interaction.Lines.Should().NotContain(l => l.StartsWith("JSON:"));
    }

    [Fact]
    public void List_InvalidFormat_IsRejectedByParser()
    {
        var cmd = new WorkloadListCommand(_interaction, Provider(), Substitute.For<IWorkloadStore>());
        var root = new RootCommand();
        root.Subcommands.Add(cmd);

        ParseResult result = root.Parse(["list", "--format", "yaml"]);

        result.Errors.Should().ContainSingle();
        result.Errors[0].Message.Should().Contain("yaml");
    }

    private static IWorkloadProvider Provider(params WorkloadInfo[] workloads)
    {
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetWorkloads().Returns(workloads);
        provider.GetRuntimeWorkloads().Returns([.. workloads.OfType<RuntimeWorkloadInfo>()]);
        provider.GetRuntimeWorkloadsByPackageId(Arg.Any<string>())
            .Returns(callInfo => GetWorkloadsByPackageId<RuntimeWorkloadInfo>(workloads, callInfo.Arg<string>()));
        provider.GetContentWorkloads().Returns([.. workloads.OfType<ContentWorkloadInfo>()]);
        provider.GetContentWorkloadsByPackageId(Arg.Any<string>())
            .Returns(callInfo => GetWorkloadsByPackageId<ContentWorkloadInfo>(workloads, callInfo.Arg<string>()));
        return provider;
    }

    private static IReadOnlyList<TWorkload> GetWorkloadsByPackageId<TWorkload>(IReadOnlyList<WorkloadInfo> workloads, string packageId)
        where TWorkload : WorkloadInfo
        => [.. workloads
            .OfType<TWorkload>()
            .Where(w => string.Equals(w.PackageId, packageId, StringComparison.OrdinalIgnoreCase))];

    private static RuntimeWorkloadInfo NewInfo(string displayName, string packageId, string packageVersion, IReadOnlyList<string> aliases, string description = "A workload for tests.")
        => TestWorkloads.CreateInfo(packageId, packageVersion) with { Aliases = aliases, DisplayName = displayName, Description = description };

    private static Task<int> InvokeAsync(WorkloadListCommand cmd, params string[] args)
        => InvokeAsync(cmd, includeRootVerbose: false, args);

    private static Task<int> InvokeAsync(WorkloadListCommand cmd, bool includeRootVerbose, params string[] args)
    {
        var root = new RootCommand();
        if (includeRootVerbose)
        {
            // Mirror FuncRootCommand's recursive --verbose so the list
            // command can pick it up via parent traversal.
            root.Options.Add(new Option<bool>("--verbose") { Recursive = true });
        }

        root.Subcommands.Add(cmd);
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return root.Parse(new[] { cmd.Name }.Concat(args).ToArray()).InvokeAsync(config);
    }

}
