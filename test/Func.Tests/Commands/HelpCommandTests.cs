// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands;

public class HelpCommandTests
{
    private readonly TestInteractionService _interaction;
    private readonly FuncRootCommand _rootCommand;
    private readonly HelpCommand _helpCommand;

    public HelpCommandTests()
    {
        _interaction = new TestInteractionService();
        // Use the full Parser to get a real command tree
        _rootCommand = TestParser.CreateRoot(_interaction);
        _helpCommand = _rootCommand.Subcommands.OfType<HelpCommand>().First();
    }

    [Fact]
    public void ShowGeneralHelp_DisplaysProductInfo()
    {
        var exitCode = _helpCommand.ShowGeneralHelp();

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("Azure Functions CLI");
        _interaction.AllOutput.Should().Contain("Usage");
    }

    [Fact]
    public void ShowGeneralHelp_ListsRegisteredCommands()
    {
        _helpCommand.ShowGeneralHelp();

        var output = _interaction.AllOutput;
        output.Should().Contain("version");
        output.Should().Contain("help");
    }

    [Fact]
    public void ShowCommandHelp_WithVersionCommand_ShowsInfo()
    {
        var exitCode = _helpCommand.ShowCommandHelp("version");

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("version");
    }

    [Fact]
    public void ShowCommandHelp_WithUnknownCommand_ReturnsError()
    {
        var exitCode = _helpCommand.ShowCommandHelp("nonexistent");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Unknown command");
    }

    [Fact]
    public void ShowCommandHelp_WithNullCommandPath_Throws()
    {
        var act = () => _helpCommand.ShowCommandHelp(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("commandPath");
    }

    [Fact]
    public void ShowCommandHelp_WithEmptyCommandPath_ShowsGeneralHelp()
    {
        var exitCode = _helpCommand.ShowCommandHelp();

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("TITLE: Azure Functions CLI");
    }

    [Theory]
    [InlineData("")]
    [InlineData("help")]
    public async Task Help_WithoutCommandPath_ShowsGeneralHelp(string commandLine)
    {
        var exitCode = await _rootCommand.Parse(commandLine).InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("TITLE: Azure Functions CLI").And.Contain("RULE: Commands");
    }

    [Theory]
    [InlineData("init")]
    [InlineData("new")]
    public async Task Help_WithoutTemplate_ShowsGeneralCommandHelp(string command)
    {
        int exitCode = await _rootCommand.Parse($"{command} -?").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain($"TITLE: func {command}").And.Contain("--output")
            .And.NotContain("Template Options");
    }

    [Theory]
    [InlineData("version")]
    [InlineData("workload")]
    [InlineData("workload install")]
    [InlineData("workload list")]
    [InlineData("profile show")]
    [InlineData("start")]
    public async Task Help_WithCommandPath_MatchesHelpOption(string commandPath)
    {
        var expectedInteraction = new TestInteractionService();
        var expectedRoot = TestParser.CreateRoot(expectedInteraction);
        var expectedExitCode = await expectedRoot.Parse($"{commandPath} --help").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var exitCode = await _rootCommand.Parse($"help {commandPath}").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        expectedExitCode.Should().Be(0);
        exitCode.Should().Be(0);
        _interaction.Lines.Should().Equal(expectedInteraction.Lines);
    }

    [Theory]
    [InlineData("nonexistent")]
    [InlineData("workload nonexistent")]
    [InlineData("nonexistent install")]
    [InlineData("version install")]
    [InlineData("workload install nonexistent")]
    public async Task Help_WithInvalidCommandPath_ReturnsErrorWithoutRenderingPartialHelp(string commandPath)
    {
        var exitCode = await _rootCommand.Parse($"help {commandPath}").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle()
            .Which.Should().Be($"ERROR: Unknown command: '{commandPath}'. Run 'func help' for available commands.");
    }

    [Theory]
    [InlineData("workload", "--unknown")]
    [InlineData("workload", "--unknown value")]
    [InlineData("workload", "--unknown=value")]
    [InlineData("workload", "-unknown")]
    [InlineData("workload install", "--unknown")]
    [InlineData("workload install", "--unknown value")]
    [InlineData("workload install", "--unknown=value")]
    [InlineData("workload install", "-unknown")]
    public async Task Help_WithUnknownOption_ReportsParserErrorWithoutExecutingTarget(string commandPath, string option)
    {
        var targetExecuted = false;
        var install = _rootCommand.Subcommands.Single(command => command.Name == "workload")
            .Subcommands.Single(command => command.Name == "install");
        install.SetAction(_ =>
        {
            targetExecuted = true;
            return 0;
        });
        var result = _rootCommand.Parse($"help {commandPath} {option}",
            new ParserConfiguration { EnablePosixBundling = false });
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var cancellation = new CancellationTokenSource();

        var exitCode = await result.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = output,
            Error = error,
        }, cancellation.Token);

        exitCode.Should().Be(1);
        result.Errors.Should().Contain(parseError => parseError.Message.Contains("Unrecognized option", StringComparison.Ordinal));
        error.ToString().Should().Contain($"Unrecognized option '{option.Split(' ')[0]}'").And.NotContain("Unknown command");
        _interaction.AllOutput.Should().NotContain($"TITLE: func {commandPath}").And.NotContain("Unknown command");
        targetExecuted.Should().BeFalse();
    }

    [Theory]
    [InlineData("help --verbose workload install")]
    [InlineData("help workload --verbose install")]
    [InlineData("help workload install --verbose")]
    public async Task Help_WithRegisteredGlobalOption_ShowsCommandHelp(string commandLine)
    {
        var result = _rootCommand.Parse(commandLine);

        var exitCode = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.Should().BeEmpty();
        result.GetValue(_rootCommand.VerboseOption).Should().BeTrue();
        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("TITLE: func workload install");
    }

    [Theory]
    [InlineData("cloud deployment create")]
    [InlineData("CLOUD DEPLOYMENT CREATE")]
    [InlineData("cloud deploy add")]
    public async Task Help_WithDeepCommandPath_ResolvesCommandMetadataWithoutExecuting(string commandPath)
    {
        var executed = false;
        var create = new Command("create", "Create a deployment.");
        create.Aliases.Add("add");
        create.Arguments.Add(new Argument<string>("name") { Description = "Deployment name." });
        create.SetAction(_ =>
        {
            executed = true;
            return 0;
        });
        var deployment = new Command("deployment", "Manage deployments.");
        deployment.Aliases.Add("deploy");
        deployment.Subcommands.Add(create);
        var cloud = new Command("cloud", "Manage cloud resources.");
        cloud.Subcommands.Add(deployment);
        _rootCommand.Subcommands.Add(cloud);

        var exitCode = await _rootCommand.Parse($"help {commandPath}").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        executed.Should().BeFalse();
        _interaction.AllOutput.Should().Contain("TITLE: func cloud deployment create")
            .And.Contain("Create a deployment.").And.Contain("<name>");
    }

    [Fact]
    public void RenderCommandHelp_WithNestedSubcommand_UsesFullPath()
    {
        var workloadCommand = _rootCommand.Subcommands
            .First(c => c.Name == "workload");
        var installCommand = workloadCommand.Subcommands
            .First(c => c.Name == "install");

        _helpCommand.RenderCommandHelp(installCommand);

        var output = _interaction.AllOutput;
        output.Should().Contain("func workload install");
        output.Should().NotContain("func install ");
    }

    [Theory]
    [InlineData("init --help")]
    [InlineData("init -h")]
    [InlineData("help init")]
    public async Task InitHelp_ListsInstalledStacksWithoutLegacyOptions(string commandLine)
    {
        var provider = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton<IProjectStack>(new TestProjectStack("second", "Second stack", languages: [new("second", "Second")]));
            services.AddSingleton<IProjectStack>(new TestProjectStack("first", "First stack", languages: [new("first", "First")]));
        });
        var root = Parser.CreateCommand(provider);

        var exitCode = await root.Parse(commandLine).InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        GetHelpSection("Options").Should().Contain("--stack").And.Contain("first, second")
            .And.Contain("--output").And.Contain("-o")
            .And.NotContain("--no-bundles").And.NotContain("--bundles-channel");
        _interaction.AllOutput.Should().Contain("func init [template-name]")
            .And.Contain("<template-name>").And.NotContain("func init [path]");
        _interaction.AllOutput.Should().NotContain("RULE: First stack").And.NotContain("RULE: Second stack");
    }

    [Theory]
    [InlineData("dotnet", ".NET")]
    [InlineData("node", "Node.js")]
    [InlineData("go", "Go")]
    [InlineData("powershell", "PowerShell")]
    public async Task InitHelp_WithOneStack_ListsItsCanonicalId(string stackId, string displayName)
    {
        var provider = TestParser.BuildServiceProviderWith(_interaction, services =>
            services.AddSingleton<IProjectStack>(new TestProjectStack(stackId, displayName, languages: [new(stackId, displayName)])));
        var root = Parser.CreateCommand(provider);

        var exitCode = await root.Parse("init --help").InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        GetHelpSection("Options").Should().Contain($"Supported values: {stackId}.")
            .And.NotContain("--no-bundles").And.NotContain("--bundles-channel");
    }

    [Theory]
    [InlineData("run --help")]
    [InlineData("start --help")]
    [InlineData("run -h")]
    [InlineData("help run")]
    public async Task RunHelp_GroupsStackOptionsAlphabeticallyAndKeepsBuiltInAndSharedOptionsGeneral(string commandLine)
    {
        var dotnet = CreateStartContributor("dotnet", ".NET", registry =>
        [
            registry.GetOrAdd(new Option<bool>("--first-only")),
            registry.GetOrAdd(new Option<int?>("--port")),
            registry.GetOrAdd(new Option<bool>("--shared")),
        ]);
        var node = CreateStartContributor("node", "Node.js", registry =>
        [
            registry.GetOrAdd(new Option<bool>("--second-only")),
            registry.GetOrAdd(new Option<bool>("--shared")),
        ]);
        var provider = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(node);
            services.AddSingleton(dotnet);
        });
        var root = Parser.CreateCommand(provider);

        var exitCode = await root.Parse(commandLine).InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainInOrder("RULE: Options", "RULE: .NET", "RULE: Node.js");
        GetHelpSection("Options").Should().Contain("--port").And.Contain("--shared")
            .And.NotContain("--first-only").And.NotContain("--second-only");
        GetHelpSection(".NET").Should().Contain("--first-only").And.NotContain("--port").And.NotContain("--shared")
            .And.NotContain("--second-only");
        GetHelpSection("Node.js").Should().Contain("--second-only").And.NotContain("--shared").And.NotContain("--first-only");
        _interaction.Lines.Count(line => line.StartsWith("  --port", StringComparison.Ordinal)).Should().Be(1);
        _interaction.Lines.Count(line => line.StartsWith("  --shared", StringComparison.Ordinal)).Should().Be(1);
    }

    [Theory]
    [InlineData("init")]
    [InlineData("run")]
    [InlineData("new")]
    public void RenderCommandHelp_WithoutStackOptions_OnlyShowsGeneralOptions(string commandName)
    {
        var command = _rootCommand.Subcommands.Single(command => command.Name == commandName);

        _helpCommand.RenderCommandHelp(command);

        _interaction.Lines.Where(line => line.StartsWith("RULE: ", StringComparison.Ordinal))
            .Should().EndWith("RULE: Options");
        _interaction.AllOutput.Should().NotContain("RULE: .NET").And.NotContain("RULE: Node.js");
    }

    [Fact]
    public void GetOptionHelpStack_NullOption_Throws()
    {
        var act = () => _helpCommand.GetOptionHelpStack(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("option");
    }

    private string GetHelpSection(string heading) => string.Join(Environment.NewLine, _interaction.Lines
        .SkipWhile(line => line != $"RULE: {heading}")
        .Skip(1)
        .TakeWhile(line => !line.StartsWith("RULE: ", StringComparison.Ordinal)));

    private static IStartHostOptionContributor CreateStartContributor(
        string stack, string displayName, Func<StartOptionRegistry, IReadOnlyList<Option>> options)
    {
        var contributor = Substitute.For<IStartHostOptionContributor>();
        contributor.Stack.Returns(new TestProjectStack(stack, displayName));
        contributor.GetStartOptions(Arg.Any<StartOptionRegistry>())
            .Returns(call => options(call.Arg<StartOptionRegistry>()));
        return contributor;
    }

    [Fact]
    public void CommandGraph_AllBuiltInMetadata_HasSingleLineDescriptions()
    {
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(_rootCommand);

        violations.Should().BeEmpty();
    }

    [Fact]
    public void CommandGraph_WorkloadMetadata_HasSingleLineDescriptions()
    {
        FuncCommandOption<string> output = new("--output", "-o", "Output directory.");
        FuncCommandArgument<string> target = new("target", "Deployment target.", isRequired: true);
        var deploy = new TestWorkloads.StubFuncCommand(
            "deploy",
            "Deploy the application.",
            options: [output],
            arguments: [target]);
        var cloud = new TestWorkloads.StubFuncCommand(
            "cloud",
            "Manage cloud deployments.",
            subcommands: [deploy]);
        FuncRootCommand root = TestParser.CreateRootWithWorkload(
            _interaction,
            TestWorkloads.CreateInfo(),
            builder => builder.RegisterCommand(cloud));
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(root);

        violations.Should().BeEmpty();
    }

    [Fact]
    public void FindViolations_HiddenCommandHasBlankDescription_ReportsFullCommandPath()
    {
        RootCommand root = [with("Root command.")];
        var command = new Command("internal", string.Empty) { Hidden = true };
        root.Subcommands.Add(command);
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(root);

        violations.Should().ContainSingle().Subject.Should().Be("func internal: command");
    }

    [Fact]
    public void FindViolations_OptionHasWhitespaceDescription_ReportsFullOptionPath()
    {
        RootCommand root = [with("Root command.")];
        var command = new Command("deploy", "Deploy the application.");
        command.Options.Add(new Option<bool>("--force") { Description = " " });
        root.Subcommands.Add(command);
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(root);

        violations.Should().ContainSingle().Subject.Should().Be("func deploy --force: option");
    }

    [Fact]
    public void FindViolations_ArgumentHasMultilineDescription_ReportsFullArgumentPath()
    {
        RootCommand root = [with("Root command.")];
        var command = new Command("deploy", "Deploy the application.");
        command.Arguments.Add(new Argument<string>("target") { Description = "First line.\nSecond line." });
        root.Subcommands.Add(command);
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(root);

        violations.Should().ContainSingle().Subject.Should().Be("func deploy <target>: argument");
    }

    [Fact]
    public void FindViolations_OptionDescriptionHasCarriageReturn_ReportsFullOptionPath()
    {
        RootCommand root = [with("Root command.")];
        var command = new Command("deploy", "Deploy the application.");
        command.Options.Add(new Option<bool>("--force") { Description = "First line.\rSecond line." });
        root.Subcommands.Add(command);
        HelpMetadataValidator validator = new();

        IReadOnlyList<string> violations = validator.FindViolations(root);

        violations.Should().ContainSingle().Subject.Should().Be("func deploy --force: option");
    }
}
