// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Commands.Workload;

/// <summary>
/// The question asked before installing older versions because the newest ones need a newer CLI.
/// </summary>
public class WorkloadFallbackPromptTests
{
    private const string PythonPrompt = "The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 instead?";
    private const string PythonNote = "Installed Python 1.4.0. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI.";
    private const string BothPrompt = "The latest versions of the Python (2.0.0) and Node.js (5.0.0) workloads require a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 and Node.js 4.2.0 instead?";

    private static readonly WorkloadFallback _python = new("Python", "Contoso.Python", "2.0.0", "1.4.0");
    private static readonly WorkloadFallback _node = new("Node.js", "Contoso.Node", "5.0.0", "4.2.0");

    private static readonly Microsoft.Extensions.Options.IOptions<WorkloadCatalogOptions> _catalogOptions
        = Microsoft.Extensions.Options.Options.Create(new WorkloadCatalogOptions());

    private readonly IWorkloadInstaller _installer = Substitute.For<IWorkloadInstaller>();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();

    public static TheoryData<string, ConsoleKey[], bool, bool> ConsoleAnswers => new()
    {
        { "y", [ConsoleKey.Y, ConsoleKey.Enter], true, true },
        { "Enter", [ConsoleKey.Enter], true, true },
        { "n", [ConsoleKey.N, ConsoleKey.Enter], true, false },
        { "unreadable answer", [], true, true },
        { "redirected console", [], false, true },
    };

    [Theory]
    [MemberData(nameof(ConsoleAnswers))]
    public async Task ConfirmAsync_OnlyNoDeclines(string answer, ConsoleKey[] keys, bool interactive, bool expected)
    {
        using var stdout = new BufferedConsole(interactive, ansi: false);
        using var stderr = new BufferedConsole(false, ansi: false);
        stdout.Profile.Width = 400;
        foreach (ConsoleKey key in keys)
        {
            stdout.Enqueue(key, key == ConsoleKey.Enter ? '\0' : char.ToLowerInvariant((char)key));
        }

        var service = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);

        bool result = await WorkloadFallbackPrompt.ConfirmAsync(service, [_python], CancellationToken.None);

        result.Should().Be(expected, answer);
        if (interactive)
        {
            stdout.Output.Should().Contain(PythonPrompt);
        }
        else
        {
            stdout.Reads.Should().Be(0);
            stdout.Output.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ConfirmAsync_NothingToAsk_DoesNotAsk()
    {
        var interaction = new PromptInteraction(interactive: true);

        (await WorkloadFallbackPrompt.ConfirmAsync(interaction, [], CancellationToken.None)).Should().BeTrue();

        interaction.Prompts.Should().BeEmpty();
    }

    [Fact]
    public void IsInstalled_MatchesExplicitAndLogicalPackagesAtThatVersion()
    {
        WorkloadEntry explicitEntry = new() { PackageId = "contoso.python", PackageVersion = "1.4.0" };
        WorkloadEntry logicalEntry = new()
        {
            PackageId = "Contoso.Python.win-x64",
            PackageVersion = "1.4.0",
            LogicalPackage = new LogicalPackage { PackageId = "Contoso.Python", PackageVersion = "1.4.0" },
        };
        WorkloadEntry otherVersion = new() { PackageId = "Contoso.Python", PackageVersion = "1.3.0" };

        WorkloadFallbackPrompt.IsInstalled([explicitEntry], _python).Should().BeTrue();
        WorkloadFallbackPrompt.IsInstalled([logicalEntry], _python).Should().BeTrue();
        WorkloadFallbackPrompt.IsInstalled([otherVersion], _python).Should().BeFalse();
    }

    [Theory]
    [InlineData("y")]
    [InlineData("Enter")]
    [InlineData("unreadable answer")]
    public async Task Install_AnswerOtherThanNo_InstallsTheOlderVersionAndShowsTheNote(string answer)
    {
        var interaction = new PromptInteraction(interactive: true, Answer(answer));
        StubInstallFallback();

        int exit = await InvokeAsync(NewInstall(interaction), "python");

        exit.Should().Be(0);
        interaction.Prompts.Should().Equal(PythonPrompt);
        interaction.Defaults.Should().Equal(true);
        interaction.Lines.Should().Contain($"WARNING: {PythonNote}");
        interaction.Lines.Should().NotContain(l => l.StartsWith("SUCCESS:", StringComparison.Ordinal), "the note says what was installed");
        await _installer.Received(1).InstallFromCatalogAsync(
            "python", null, null, Arg.Any<bool?>(), false, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Install_AnswerNo_InstallsNothingAndFails()
    {
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        StubInstallFallback();

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(NewInstall(interaction), "python")).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be("Nothing was installed. Update the Azure Functions CLI, then run the command again.");
        ex.IsUserError.Should().BeTrue();
        CallsTo(nameof(IWorkloadInstaller.InstallFromCatalogAsync)).Should().Be(0);
    }

    [Fact]
    public async Task Install_NoPersonAtTheConsole_DoesNotCheckOrAskAndShowsTheNote()
    {
        var interaction = new PromptInteraction(interactive: false);
        StubInstallFallback();

        int exit = await InvokeAsync(NewInstall(interaction), "python");

        exit.Should().Be(0);
        interaction.Prompts.Should().BeEmpty();
        CallsTo(nameof(IWorkloadInstaller.FindOlderCompatibleAsync)).Should().Be(0);
        interaction.Lines.Should().Contain($"WARNING: {PythonNote}");
    }

    [Fact]
    public async Task Install_OlderVersionAlreadyInstalled_ShowsTheNoteWithoutAsking()
    {
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        StubInstallFallback();
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([new WorkloadEntry { PackageId = "Contoso.Python", PackageVersion = "1.4.0" }]);

        int exit = await InvokeAsync(NewInstall(interaction), "Contoso.Python", "--force");

        exit.Should().Be(0);
        interaction.Prompts.Should().BeEmpty();
    }

    [Fact]
    public async Task Install_PinnedVersion_DoesNotAsk()
    {
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        StubInstallFallback();

        await InvokeAsync(NewInstall(interaction), "python", "--version", "1.4.0");

        interaction.Prompts.Should().BeEmpty();
        CallsTo(nameof(IWorkloadInstaller.FindOlderCompatibleAsync)).Should().Be(0);
    }

    [Fact]
    public async Task Install_UpdateInsteadThenNo_ReachesTheCommandErrorHandlerAndUpdatesNothing()
    {
        Queue<bool> answers = new([true, false]);
        var interaction = new PromptInteraction(interactive: true, _ => Task.FromResult(answers.Dequeue()));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([new WorkloadEntry { PackageId = "Contoso.Python", PackageVersion = "1.3.0" }]);
        _installer.FindUpdateFallbackAsync("Contoso.Python", null, null, Arg.Any<bool?>(), false, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>()).Returns(_python);

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(NewInstall(interaction), "Contoso.Python")).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be(WorkloadCompatibilityMessages.Declined);
        ex.IsUserError.Should().BeTrue();
        interaction.Prompts.Should().Equal("'Contoso.Python' is already installed at 1.3.0. Update instead?", PythonPrompt);
        CallsTo(nameof(IWorkloadInstaller.UpdateAsync)).Should().Be(0);
        CallsTo(nameof(IWorkloadInstaller.InstallFromCatalogAsync)).Should().Be(0);
    }

    [Fact]
    public async Task Update_AnswerNo_ReachesTheCommandErrorHandlerAndUpdatesNothing()
    {
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([new WorkloadEntry { PackageId = "Contoso.Python", PackageVersion = "1.3.0" }]);
        _installer.FindUpdateFallbackAsync("Contoso.Python", null, null, Arg.Any<bool?>(), false, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>()).Returns(_python);

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(new WorkloadUpdateCommand(interaction, _installer, _store, _catalogOptions), "Contoso.Python")).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be(WorkloadCompatibilityMessages.Declined);
        interaction.Prompts.Should().Equal(PythonPrompt);
        CallsTo(nameof(IWorkloadInstaller.UpdateAsync)).Should().Be(0);
    }

    [Fact]
    public async Task UpdateAll_SeveralWorkloadsNeedANewerCli_AsksOnceAndOnNoUpdatesNothing()
    {
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadEntry { PackageId = "Contoso.Python", PackageVersion = "1.3.0" },
            new WorkloadEntry { PackageId = "Contoso.Node", PackageVersion = "4.1.0" },
        ]);
        _installer.FindUpdateFallbackAsync("Contoso.Python", null, null, Arg.Any<bool?>(), false, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>()).Returns(_python);
        _installer.FindUpdateFallbackAsync("Contoso.Node", null, null, Arg.Any<bool?>(), false, WorkloadOwnershipKind.Explicit, Arg.Any<CancellationToken>()).Returns(_node);

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(new WorkloadUpdateCommand(interaction, _installer, _store, _catalogOptions), "--all")).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be(WorkloadCompatibilityMessages.Declined);
        interaction.Prompts.Should().Equal(BothPrompt);
        CallsTo(nameof(IWorkloadInstaller.UpdateAsync)).Should().Be(0);
    }

    [Fact]
    public async Task Update_NewestCompatibleVersionAlreadyInstalled_ShowsTheNoteWithoutAsking()
    {
        const string note = "Python 1.4.0 is the latest version that works with this CLI. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI.";
        var interaction = new PromptInteraction(interactive: true, Answer("n"));
        WorkloadEntry installed = new() { PackageId = "Contoso.Python", PackageVersion = "1.4.0" };
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([installed]);
        _installer.UpdateAsync("Contoso.Python", null, null, Arg.Any<bool?>(), false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), false, Arg.Any<CancellationToken>())
            .Returns(new WorkloadUpdateResult(installed, "1.4.0", NoUpdateAvailable: true, SkippedIncompatibleVersion: note));

        int exit = await InvokeAsync(new WorkloadUpdateCommand(interaction, _installer, _store, _catalogOptions), "Contoso.Python");

        exit.Should().Be(0);
        interaction.Prompts.Should().BeEmpty();
        interaction.Lines.Should().Contain($"WARNING: {note}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setup_PersonAtTheConsole_AsksOnceForEveryWorkload(bool yes)
    {
        var interaction = new PromptInteraction(interactive: true, Answer(yes ? "y" : "n"));
        SetupFixture fixture = new(interaction);
        fixture.Installer.FindFallbackAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), Arg.Any<CancellationToken>()).Returns(_python, _node);

        SetupRunResult result = await fixture.Runner().RunAsync(SetupOptions(), CancellationToken.None);

        interaction.Prompts.Should().Equal(BothPrompt);
        result.ExitCode.Should().Be(yes ? 0 : 1);
        int installs = fixture.Installer.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ISetupDependencyInstaller.EnsureDependencyAsync));
        installs.Should().Be(yes ? 2 : 0);
        if (!yes)
        {
            interaction.Lines.Should().Contain(l => l.Contains(WorkloadCompatibilityMessages.Declined, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("--non-interactive", true, false, false, false, true)]
    [InlineData("--yes", false, true, false, false, true)]
    [InlineData("--format json", false, false, true, false, true)]
    [InlineData("--check", false, false, false, true, true)]
    [InlineData("redirected console", false, false, false, false, false)]
    public async Task Setup_NoPersonToAsk_NeverChecksOrAsks(string reason, bool nonInteractive, bool assumeYes, bool json, bool check, bool interactive)
    {
        var interaction = new PromptInteraction(interactive, Answer("n"));
        SetupFixture fixture = new(interaction);
        fixture.Installer.FindFallbackAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), Arg.Any<CancellationToken>()).Returns(_python, _node);

        await fixture.Runner().RunAsync(SetupOptions(nonInteractive, assumeYes, json, check), CancellationToken.None);

        interaction.Prompts.Should().BeEmpty(reason);
        fixture.Installer.ReceivedCalls().Should().NotContain(c => c.GetMethodInfo().Name == nameof(ISetupDependencyInstaller.FindFallbackAsync), reason);
    }

    private static Func<bool, Task<bool>> Answer(string answer) => answer switch
    {
        "y" => _ => Task.FromResult(true),
        "n" => _ => Task.FromResult(false),
        "Enter" => defaultValue => Task.FromResult(defaultValue),
        "unreadable answer" => _ => throw new InvalidOperationException("Failed to read input in non-interactive mode."),
        _ => throw new ArgumentOutOfRangeException(nameof(answer)),
    };

    private int CallsTo(string method) => _installer.ReceivedCalls().Count(c => c.GetMethodInfo().Name == method);

    private void StubInstallFallback()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _installer.FindOlderCompatibleAsync(Arg.Any<string>(), null, Arg.Any<Func<NuGetVersion, bool>>(), Arg.Any<string?>(), Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_python);
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(),
                Arg.Any<bool?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IProgress<WorkloadInstallProgress>?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(
                new WorkloadEntry { PackageId = "Contoso.Python", PackageVersion = "1.4.0", EntryPoint = new EntryPointSpec { AssemblyPath = "x.dll", Type = "T" } },
                AlreadyInstalled: false,
                SkippedIncompatibleVersion: PythonNote));
    }

    private WorkloadInstallCommand NewInstall(IInteractionService interaction)
        => new(interaction, _installer, _store, new WorkloadUpdateCommand(interaction, _installer, _store, _catalogOptions), _catalogOptions, new WorkloadRuntimeIdentifierProvider());

    private static Task<int> InvokeAsync(Command cmd, params string[] args)
    {
        var root = new RootCommand();
        root.Subcommands.Add(cmd);
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return root.Parse(new[] { cmd.Name }.Concat(args).ToArray()).InvokeAsync(config);
    }

    private static SetupCommandOptions SetupOptions(bool nonInteractive = false, bool assumeYes = false, bool json = false, bool check = false)
        => new(new DirectoryInfo("setup-prompt-tests"), ["host"], [], null, SetupInstallPolicy.LatestCompatible,
            false, nonInteractive, assumeYes, check, json ? SetupOutputMode.Json : SetupOutputMode.Plain);

    private sealed class SetupFixture
    {
        private readonly IInteractionService _interaction;

        public SetupFixture(IInteractionService interaction)
        {
            _interaction = interaction;
            Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<CancellationToken>())
                .Returns(new SetupFeaturePlan(["host"], [], [], false));
            Profiles.ResolveProfileScopesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupRenderer>(), Arg.Any<CancellationToken>())
                .Returns([SetupProfileScope.Unconstrained]);
            Plans.BuildDependencyPlanAsync(Arg.Any<DirectoryInfo>(), Arg.Any<SetupFeaturePlan>(), Arg.Any<SetupProfileScope>(), Arg.Any<CancellationToken>())
                .Returns(new SetupDependencyPlan([SetupDependency.Host(null), SetupDependency.Worker("python", null)], []));
            Installer.EnsureDependencyAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), Arg.Any<CancellationToken>())
                .Returns(call => SetupDependencyResult.Installed(call.Arg<SetupDependency>(), "pkg", "1.4.0", "Installed."));
        }

        public ISetupFeatureResolver Features { get; } = Substitute.For<ISetupFeatureResolver>();

        public ISetupProfileScopeResolver Profiles { get; } = Substitute.For<ISetupProfileScopeResolver>();

        public ISetupDependencyPlanBuilder Plans { get; } = Substitute.For<ISetupDependencyPlanBuilder>();

        public ISetupDependencyInstaller Installer { get; } = Substitute.For<ISetupDependencyInstaller>();

        public SetupRunner Runner() => new(_interaction, Features, Profiles, Plans, Installer, Substitute.For<IFirstRunStateStore>());
    }

    private sealed class PromptInteraction(bool interactive, Func<bool, Task<bool>>? answer = null) : TestInteractionService
    {
        public override bool IsInteractive => interactive;

        public List<string> Prompts { get; } = [];

        public List<bool> Defaults { get; } = [];

        public override async Task<bool> ConfirmAsync(string prompt, bool defaultValue, bool whenInputUnavailable, CancellationToken cancellationToken = default)
        {
            Prompts.Add(prompt);
            Defaults.Add(defaultValue);
            return answer is null ? defaultValue : await answer(defaultValue);
        }
    }
}
