// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Azure.Functions.Cli.Tests;

public class ParserTests
{
    private readonly TestInteractionService _interaction;

    public ParserTests()
    {
        _interaction = new TestInteractionService();
    }

    [Theory]
    [InlineData("Activate", "start", "--port", "7072")]
    [InlineData("Activate", "workload", "uninstall", "sample", "--all-versions")]
    [InlineData("Activate", "workload", "uninstall", "sample", "--version", "1.0.0")]
    [InlineData("Activate", "workload", "install", "sample", "--version", "1.0.0")]
    [InlineData("Activate", "workload", "install", "list")]
    [InlineData("Activate", "workload", "install", "uninstall", "--all")]
    [InlineData("Activate", "custom-workload-command", "--version", "1.0.0")]
    [InlineData("BulkUninstall", "--verbose", "workload", "uninstall", "--all", "--yes")]
    [InlineData("BulkUninstall", "--verbose", "true", "workload", "uninstall", "--all")]
    [InlineData("BulkUninstall", "workload", "uninstall", "--all=false")]
    [InlineData("WorkloadList", "workload", "list", "--all-versions", "--format=json")]
    [InlineData("Version", "--version")]
    [InlineData("Version", "version")]
    [InlineData("Help")]
    [InlineData("Help", "--help")]
    [InlineData("Help", "-h")]
    [InlineData("Help", "help")]
    [InlineData("Help", "help", "workload")]
    [InlineData("Help", "--verbose")]
    [InlineData("Activate", "start", "--help")]
    [InlineData("Activate", "new", "--help")]
    [InlineData("Activate", "--bogus")]
    [InlineData("Activate", "new", "http", "--name", "handler")]
    [InlineData("Activate", "new", "list", "--format", "json")]
    [InlineData("Activate", "new", "http", "--auth-level", "list")]
    [InlineData("Activate", "new", "--", "workload", "uninstall", "--all")]
    public void ParseStartup_MatchesExecutionParser(string mode, params string[] args)
    {
        Parser.StartupMode startup = Parser.ParseStartup(args, Parser.CreateStartupConfiguration());
        ParseResult execution = Parser.Parse(TestParser.CreateRoot(_interaction), args);

        startup.ToString().Should().Be(mode);
        startup.Should().Be(Parser.GetStartupMode(execution));
    }

    [Theory]
    [InlineData("external", "--version", "1.0.0")]
    [InlineData("external", "help")]
    [InlineData("external", "--help")]
    [InlineData("--verbose", "true", "external", "workload", "uninstall", "--all")]
    [InlineData("--verbose", "true", "true", "workload", "uninstall", "--all")]
    [InlineData("true", "workload", "uninstall", "--all", "--verbose", "true")]
    [InlineData("external", "workload", "uninstall", "--all")]
    public void ParseStartup_LeavesExternalCommandsOnActivationPath(params string[] args)
        => Parser.ParseStartup(args, Parser.CreateStartupConfiguration()).Should().Be(Parser.StartupMode.Activate);

    [Fact]
    public void ParseStartup_ExecutionUsesTheSameResponseFileTokens()
    {
        string responseFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(responseFile, "workload uninstall --all --yes");
            string[] args = ["@" + responseFile];

            ParserConfiguration configuration = Parser.CreateStartupConfiguration();
            Parser.ParseStartup(args, configuration).Should().Be(Parser.StartupMode.BulkUninstall);
            File.WriteAllText(responseFile, "new list --format json");

            ParseResult execution = Parser.Parse(TestParser.CreateRoot(_interaction), args, configuration);
            Parser.GetStartupMode(execution).Should().Be(Parser.StartupMode.BulkUninstall);
        }
        finally
        {
            File.Delete(responseFile);
        }
    }

    [Fact]
    public void CreateCommand_ReturnsRootCommand()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        root.Should().NotBeNull();
        root.Should().BeOfType<FuncRootCommand>();
    }

    [Fact]
    public void CreateCommand_HasExpectedSubcommands()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        var names = root.Subcommands.Select(c => c.Name).ToList();

        names.Should().Contain("version");
        names.Should().Contain("help");
        names.Should().NotContain("quickstart");
    }

    [Fact]
    public void CreateCommand_HasGlobalOptions()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        var optionNames = root.Options.Select(o => o.Name).ToList();

        optionNames.Should().Contain("--verbose");
    }

    [Fact]
    public void VerboseOption_HasNoShortAlias()
    {
        // -v is intentionally left free so subcommands can claim it.
        var root = (FuncRootCommand)TestParser.CreateRoot(_interaction);

        root.VerboseOption.Aliases.Should().NotContain("-v");
    }

    [Theory]
    [InlineData("version")]
    [InlineData("help")]
    public void Parse_ValidCommand_DoesNotProduceErrors(string commandName)
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        ParseResult result = root.Parse(commandName);

        result.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--verbose=invalid")]
    [InlineData("--verbose:invalid")]
    [InlineData("--verbose=")]
    public void Parse_InitRejectsInvalidInlineBooleanValue(string argument)
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        Action parse = () => Parser.Parse(root, ["new", "app", argument, "--output", "target"]);

        parse.Should().ThrowExactly<CommandParsingException>()
            .WithMessage("Invalid value '*' for option '--verbose'. Expected 'true' or 'false'.");
    }

    [Theory]
    [InlineData("--verbose", true)]
    [InlineData("--verbose=true", true)]
    [InlineData("--verbose=false", false)]
    public void Parse_InitAllowsVerboseBeforeTemplateName(string argument, bool verbose)
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        NewCommand command = root.Subcommands.OfType<NewCommand>().Single();

        ParseResult result = Parser.Parse(root, ["new", argument, "custom"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.TemplateArgument).Should().Be("custom");
        result.GetValue(root.VerboseOption).Should().Be(verbose);
    }

    [Fact]
    public void Parse_InitHelpStillShortCircuitsInvalidInlineBooleanValue()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        ParseResult result = Parser.Parse(root, ["new", "app", "--verbose=invalid", "--help"]);

        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Parse_InitDoesNotValidateTemplateTokensAfterOptionTerminator()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        ParseResult result = Parser.Parse(root, ["new", "--verbose", "custom", "--", "--verbose=invalid"]);

        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Parse_RootVerbose_SeparatesVersionAndBuild()
    {
        ICliVersionProvider provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns("5.0.0-preview.5");
        provider.InformationalVersion.Returns("5.0.0-preview.5+9807f091f795388682b93efd2539aa6b3953de42");
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(
            _interaction, services => services.AddSingleton(provider));
        FuncRootCommand root = Parser.CreateCommand(services);
        ParseResult result = root.Parse(["--verbose"]);

        int exit = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("  ROW: [Version, 5.0.0-preview.5]");
        _interaction.Lines.Should().Contain("  ROW: [Build, 5.0.0-preview.5+9807f091f795388682b93efd2539aa6b3953de42]");
    }

    [Theory]
    [InlineData("--version", "5.0.0", 4)]
    [InlineData("version", "5.0.0", 4)]
    [InlineData("--version", "5.0.0-preview.5", 8)]
    [InlineData("version", "5.0.0-preview.5", 8)]
    [InlineData("--version", "5.0.0-preview.5.pr.26554.0", 20)]
    [InlineData("version", "5.0.0-preview.5.pr.26554.0", 20)]
    [InlineData("--version", "5.0.0-preview.5.pr.26554.0", 80)]
    [InlineData("version", "5.0.0-preview.5.pr.26554.0", 80)]
    public async Task Parse_VersionInvocation_WritesSingleUnwrappedLine(string command, string version, int width)
    {
        using var stdout = new BufferedConsole(interactive: false, ansi: false, noColor: true);
        using var stderr = new BufferedConsole(interactive: false, ansi: false, noColor: true);
        stdout.Profile.Width = width;
        var interaction = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);
        ICliVersionProvider provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns(version);
        provider.InformationalVersion.Returns($"{version}+9807f091f795388682b93efd2539aa6b3953de42");
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(
            interaction, services => services.AddSingleton(provider));
        FuncRootCommand root = Parser.CreateCommand(services);
        ParseResult result = root.Parse([command]);

        int exit = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exit.Should().Be(0);
        stdout.Output.Should().Be(version + Environment.NewLine);
        stderr.Output.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--version", "--verbose")]
    [InlineData("--version", "--unknown")]
    [InlineData("--version", "setup", "--format")]
    public async Task Parse_VersionOptionWithOtherTokens_PreservesShortCircuit(params string[] args)
    {
        ICliVersionProvider provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns("5.0.0-preview.5");
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(
            _interaction, services => services.AddSingleton(provider));
        FuncRootCommand root = Parser.CreateCommand(services);
        ParseResult result = root.Parse(args);

        int exit = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exit.Should().Be(0);
        _interaction.Lines.Should().Equal("5.0.0-preview.5");
    }

    // --- Workload command tracking ---

    [Fact]
    public void CreateCommand_WorkloadRegisteredCommand_AppearsAsRootSubcommand()
    {
        RuntimeWorkloadInfo workload = TestWorkloads.CreateInfo("My.Workload");
        FuncRootCommand root = TestParser.CreateRootWithWorkload(
            _interaction,
            workload,
            builder => builder.RegisterCommand(new TestWorkloads.StubFuncCommand("workload-cmd", "wd")));

        ExternalCommand? added = root.Subcommands.OfType<ExternalCommand>().SingleOrDefault();
        added.Should().NotBeNull();
        added!.Name.Should().Be("workload-cmd");
        added.Workload.Should().BeSameAs(workload);
    }

    [Fact]
    public void CreateCommand_WorkloadCommandCollidesWithBuiltIn_IsSkippedWithNamedWarning()
    {
        RuntimeWorkloadInfo workload = TestWorkloads.CreateInfo("Wl.Bar");
        FuncRootCommand root = TestParser.CreateRootWithWorkload(
            _interaction,
            workload,
            builder => builder.RegisterCommand(new TestWorkloads.StubFuncCommand("init")));

        // init is a built-in name; the workload registration is skipped.
        var initCommands = root.Subcommands.Where(c => c.Name == "init").ToList();
        initCommands.Should().ContainSingle();
        initCommands[0].Should().NotBeOfType<ExternalCommand>();

        _interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:") && l.Contains("Wl.Bar") && l.Contains("'init'"));
    }

    [Fact]
    public void CreateCommand_TwoWorkloadCommandsSameName_BothSkippedWithNamedWarning()
    {
        RuntimeWorkloadInfo workloadA = TestWorkloads.CreateInfo("Wl.A");
        RuntimeWorkloadInfo workloadB = TestWorkloads.CreateInfo("Wl.B");

        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, s =>
        {
            new DefaultFunctionsCliBuilder(s, workloadA)
                .RegisterCommand(new TestWorkloads.StubFuncCommand("dup"));
            new DefaultFunctionsCliBuilder(s, workloadB)
                .RegisterCommand(new TestWorkloads.StubFuncCommand("dup"));
        });

        FuncRootCommand root = Parser.CreateCommand(services);

        root.Subcommands.Should().NotContain(c => c.Name == "dup");
        _interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:")
            && l.Contains("Wl.A") && l.Contains("Wl.B") && l.Contains("'dup'"));
    }

    [Fact]
    public void CreateCommand_FuncCliCommandNotBuiltInOrExternal_Throws()
    {
        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, s =>
        {
            s.AddSingleton<FuncCliCommand, RogueFuncCliCommand>();
        });

        InvalidOperationException ex = FluentActions.Invoking(() => Parser.CreateCommand(services)).Should().ThrowExactly<InvalidOperationException>().Which;
        ex.Message.Should().Contain(nameof(RogueFuncCliCommand));
        ex.Message.Should().Contain("rogue");
    }

    [Fact]
    public async Task Parse_BuiltInWorkloadParentCommand_NoSubcommand_RendersHelp()
    {
        // After switching to FuncCliCommand with the virtual default ExecuteAsync,
        // `func workload` (no subcommand) should print help and exit 0. The
        // default impl walks parent commands to find the root's HelpOption and
        // invokes its (Spectre-wired) action.
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        ParseResult parseResult = root.Parse("workload");

        int exit = await parseResult.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exit.Should().Be(0);
        _interaction.Lines.Should().NotBeEmpty();
    }

    private sealed class RogueFuncCliCommand : FuncCliCommand
    {
        public RogueFuncCliCommand()
            : base("rogue", "A FuncCliCommand that is neither built-in nor external.")
        {
        }
    }
}
