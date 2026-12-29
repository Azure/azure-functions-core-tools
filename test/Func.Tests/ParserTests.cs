// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Commands.Workload;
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
    [InlineData("Required", "start", "--port", "7072")]
    [InlineData("Required", "workload", "uninstall", "sample", "--all-versions")]
    [InlineData("Required", "workload", "uninstall", "sample", "--version", "1.0.0")]
    [InlineData("Required", "workload", "install", "uninstall", "--all")]
    [InlineData("Required", "workload", "uninstall", "--all", "--exact")]
    [InlineData("Required", "custom-workload-command", "--version", "1.0.0")]
    [InlineData("Required", "external", "workload", "uninstall", "--all")]
    [InlineData("Required", "--verbose", "true", "external", "workload", "uninstall", "--all")]
    [InlineData("Required", "true", "workload", "uninstall", "--all")]
    [InlineData("Required", "external", "--help")]
    [InlineData("Required", "start", "--help")]
    [InlineData("Required", "new", "list", "--format", "json")]
    [InlineData("Required", "new", "--", "workload", "uninstall", "--all")]
    [InlineData("Required", "--bogus")]
    [InlineData("None", "--version")]
    [InlineData("None", "version")]
    [InlineData("None", "workload", "uninstall", "--all", "--yes")]
    [InlineData("None", "--verbose", "true", "workload", "uninstall", "--all")]
    [InlineData("IfInstalled")]
    [InlineData("IfInstalled", "--help")]
    [InlineData("IfInstalled", "help", "workload")]
    [InlineData("IfInstalled", "--verbose")]
    [InlineData("IfInstalled", "workload", "list", "--all-versions", "--format=json")]
    public void GetWorkloadRequirement_ClassifiesBuiltInParse(string expected, params string[] args)
    {
        ParseResult result = Parser.Parse(TestParser.CreateRoot(_interaction), args);

        Parser.GetWorkloadRequirement(result).ToString().Should().Be(expected);
    }

    [Fact]
    public void CreateInvocationConfiguration_ReusesResponseFileTokensAcrossParses()
    {
        string responseFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(responseFile, "workload uninstall --all --yes");
            string[] args = ["@" + responseFile];
            ParserConfiguration configuration = Parser.CreateInvocationConfiguration();
            Parser.GetWorkloadRequirement(Parser.Parse(TestParser.CreateRoot(_interaction), args, configuration))
                .Should().Be(WorkloadRequirement.None);

            File.WriteAllText(responseFile, "new list --format json");

            ParseResult second = Parser.Parse(TestParser.CreateRoot(_interaction), args, configuration);
            Parser.GetWorkloadRequirement(second).Should().Be(WorkloadRequirement.None);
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
    [InlineData("--option", "workload", "uninstall", "--option")]
    [InlineData("--option", "workload", "uninstall", "--option=value")]
    [InlineData("-unknown", "profile", "set", "-unknown")]
    public void Parse_UnknownOptionCannotBindToPositionalArgument(string expected, params string[] args)
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        ParseResult result = Parser.Parse(root, args);

        result.Errors.Select(error => error.Message).Should()
            .Contain($"Unrecognized option '{expected}'.");
    }

    [Fact]
    public void Parse_UnknownOptionCannotBindToWorkloadCommandArgument()
    {
        FuncCommandArgument<string> argument = new("id", "Workload id.");
        FuncRootCommand root = TestParser.CreateRootWithWorkload(
            _interaction,
            TestWorkloads.CreateInfo(),
            builder => builder.RegisterCommand(new TestWorkloads.StubFuncCommand("custom", arguments: [argument])));

        ParseResult result = Parser.Parse(root, ["custom", "--option"]);

        result.Errors.Select(error => error.Message).Should().Contain("Unrecognized option '--option'.");
    }

    [Fact]
    public void Parse_UnknownOptionAlongsideExistingError_ReportsBoth()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        ParseResult result = Parser.Parse(root, ["workload", "uninstall", "--all", "--typo"]);

        result.Errors.Select(error => error.Message).Should()
            .Contain("--all cannot be combined with a workload id, --version, --all-versions, or --exact.")
            .And.Contain("Unrecognized option '--typo'.");
    }

    [Fact]
    public void Parse_OptionKnownOnlyToChildCannotBindToParentArgument()
    {
        FuncCommandArgument<string> id = new("id", "Workload id.");
        FuncCommandOption<bool> childOption = new("--child-option", null, "Child-only option.");
        var child = new TestWorkloads.StubFuncCommand("child", options: [childOption]);
        var parent = new TestWorkloads.StubFuncCommand("custom", arguments: [id], subcommands: [child]);
        FuncRootCommand root = TestParser.CreateRootWithWorkload(
            _interaction, TestWorkloads.CreateInfo(), builder => builder.RegisterCommand(parent));

        ParseResult result = Parser.Parse(root, ["custom", "--child-option", "child"]);

        result.CommandResult.Command.Name.Should().Be("child");
        result.Action.Should().BeOfType<ParseErrorAction>();
        result.Errors.Select(error => error.Message).Should().Contain("Unrecognized option '--child-option'.");
    }

    [Fact]
    public void Parse_KnownOptionIsNotRejectedWhenArgumentIsOptional()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);

        ParseResult result = Parser.Parse(root, ["workload", "uninstall", "--all"]);

        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Parse_PositionalValueAfterOptionTerminator_IsAllowed()
    {
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        WorkloadUninstallCommand command = root.Subcommands.OfType<WorkloadCommand>().Single()
            .Subcommands.OfType<WorkloadUninstallCommand>().Single();

        ParseResult result = Parser.Parse(root, ["workload", "uninstall", "--", "--odd-id"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.WorkloadArgument).Should().Be("--odd-id");
    }

    [Fact]
    public void Parse_UnknownOptionInResponseFile_BoundToPositionalArgumentReportsError()
    {
        string responseFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(responseFile, "workload uninstall --option");
            ParseResult result = Parser.Parse(
                TestParser.CreateRoot(_interaction),
                ["@" + responseFile],
                Parser.CreateInvocationConfiguration());

            result.Errors.Select(error => error.Message).Should().Contain("Unrecognized option '--option'.");
        }
        finally
        {
            File.Delete(responseFile);
        }
    }

    [Fact]
    public void Parse_NegativeNumericPositionalValue_IsAllowed()
    {
        NumericCommand<int> command = new();
        FuncRootCommand root = new() { Subcommands = { command } };

        ParseResult result = Parser.Parse(root, ["number", "-5"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.NumberArgument).Should().Be(-5);
    }

    [Fact]
    public void Parse_NegativeNullableNumericPositionalValue_IsAllowed()
    {
        NumericCommand<int?> command = new();
        FuncRootCommand root = new() { Subcommands = { command } };

        ParseResult result = Parser.Parse(root, ["number", "-5"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.NumberArgument).Should().Be(-5);
    }

    [Fact]
    public void Parse_NegativeDecimalPositionalValue_UsesCurrentCulture()
    {
        NumericCommand<decimal> command = new();
        FuncRootCommand root = new() { Subcommands = { command } };
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

            ParseResult result = Parser.Parse(root, ["number", "-1,5"]);

            result.Errors.Should().BeEmpty();
            result.GetValue(command.NumberArgument).Should().Be(-1.5m);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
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
        // `azfunc workload` (no subcommand) should print help and exit 0. The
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

    private sealed class NumericCommand<T> : FuncCliCommand
    {
        public Argument<T> NumberArgument { get; } = new("value");

        public NumericCommand()
            : base("number", "Parse a number.")
        {
            Arguments.Add(NumberArgument);
        }
    }
}
