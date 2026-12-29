// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Start;
using Azure.Functions.Cli.Commands.Start.Azurite;
using Azure.Functions.Cli.Commands.Start.Azurite.Launching;
using Azure.Functions.Cli.Commands.Start.Azurite.Orchestration;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Commands.Start.Initialization.Rendering;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Terminal;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.Dashboard;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Hosting.Events;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Commands;

public class StartCommandTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestInteractionService _interaction = new();
    private readonly FunctionPalette _palette = new();
    private readonly IStartInitializationRunner _initializationRunner = Substitute.For<IStartInitializationRunner>();
    private readonly ICliVersionProvider _cliVersionProvider = Substitute.For<ICliVersionProvider>();
    private readonly IPlatform _platform = Substitute.For<IPlatform>();
    private readonly CompactDashboardShortcutLabels _shortcutLabels;

    public StartCommandTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-start-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _cliVersionProvider.Version.Returns("5.0.0-test");
        _shortcutLabels = new CompactDashboardShortcutLabels(_platform);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void StartCommand_RegistersContributedStackOptions()
    {
        var cmd = CreateRootWithContributors(new FakeStartHostOptionContributor()).Subcommands.OfType<StartCommand>().Single();

        cmd.Options.Select(o => o.Name).Should().Contain("--fake-stack-option");
        cmd.GetOptionHelpStack(cmd.Options.Single(o => o.Name == "--fake-stack-option"))!.DisplayName
            .Should().Be("fake");
    }

    [Fact]
    public void StartCommand_RejectsMultipleOptionContributorsForSameStack()
    {
        var root = CreateRootWithContributors(new FakeStartHostOptionContributor(), new FakeStartHostOptionContributor(id: "FAKE"));

        root.Parse("run").Errors.Should().ContainSingle().Which.Message.Should().Contain("contributors").And.Contain("fake");
        root.Parse("version").Errors.Should().BeEmpty();
    }

    [Fact]
    public void StartCommand_UsesContributorsOwnStackLabel()
    {
        var contributor = new FakeStartHostOptionContributor("Friendly stack");

        var cmd = CreateRootWithContributors(contributor).Subcommands.OfType<StartCommand>().Single();

        Option symbol = cmd.Options.Single(option => option.Name == contributor.Option.Name);
        cmd.GetOptionHelpStack(symbol)!.DisplayName.Should().Be("Friendly stack");
    }

    [Theory]
    [InlineData("type")]
    [InlineData("default")]
    [InlineData("alias")]
    [InlineData("shadow")]
    public void StartCommand_RejectsConflictsWithoutChangingBuiltIns(string conflict)
    {
        FuncCommandOption descriptor = conflict switch
        {
            "type" => new FuncCommandOption<int>("--port", null, "Port"),
            "default" => new FuncCommandOption<int?>("--port", null, "Port", 8080),
            "alias" => new FuncCommandOption<int?>("--port", "-x", "Port"),
            "shadow" => new FuncCommandOption<int?>("--other", "-p", "Other"),
            _ => throw new ArgumentOutOfRangeException(nameof(conflict))
        };
        var root = CreateRootWithContributors(Contributor("bad-stack", descriptor));

        var result = root.Parse("run");

        result.Errors.Should().ContainSingle().Which.Message.Should().Contain("bad-stack").And.Contain("--port");
        var command = root.Subcommands.OfType<StartCommand>().Single();
        command.Options.Where(o => o.Name == "--port").Should().ContainSingle().Which.Should().BeSameAs(command.PortOption);
        command.PortOption.Aliases.Should().Equal("-p");
    }

    [Theory]
    [InlineData("--help", null)]
    [InlineData("-h", null)]
    [InlineData("--home", "-h")]
    [InlineData("--query", "/?")]
    public async Task StartCommand_RejectsInheritedHelpTokensWithoutDisablingHelp(string name, string? alias)
    {
        var bad = Contributor("bad-stack", new FuncCommandOption<bool>(name, alias, "Conflicting option"),
            new FuncCommandOption<bool>("--bad-only", null, "Other"));
        var good = Contributor("good-stack", new FuncCommandOption<bool>("--valid", null, "Valid"));
        var root = CreateRootWithContributors(bad, good);
        string token = alias ?? name;

        root.Parse("run").Errors.Should().ContainSingle().Which.Message.Should().Contain("bad-stack").And.Contain(token);
        root.Parse("version").Errors.Should().BeEmpty();

        int exitCode = await root.Parse(["start", token]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("--port").And.Contain("--valid").And.NotContain("--bad-only").And.NotContain("Conflicting option");
    }

    [Theory]
    [InlineData("--verbose", null)]
    [InlineData("--trace", "--verbose")]
    public void StartCommand_RejectsGlobalVerboseAsANameOrAlias(string name, string? alias)
    {
        var root = CreateRootWithContributors(Contributor("bad-stack", new FuncCommandOption<bool>(name, alias, "Verbose")));

        foreach (string arguments in new[] { "run --verbose", "--verbose start" })
        {
            var result = root.Parse(arguments);

            result.Errors.Should().ContainSingle().Which.Message.Should().Contain("bad-stack").And.Contain("--verbose");
            result.GetValue(root.VerboseOption).Should().BeTrue();
        }
    }

    [Fact]
    public void StartCommand_RebuildingTheTreeDoesNotCarryOverRejectedContributors()
    {
        var contributor = Contributor("stack", new FuncCommandOption<bool>("--verbose", null, "Verbose"));
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(_interaction, services => services.AddSingleton(contributor));
        var first = Parser.CreateCommand(services);

        contributor.Options.Returns([new FuncCommandOption<bool>("--trace", null, "Trace")]);
        var second = Parser.CreateCommand(services);

        first.Parse("run").Errors.Should().ContainSingle().Which.Message.Should().Contain("--verbose");
        second.Parse("run --trace").Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("run", null, null)]
    [InlineData("start", "-p", 7081)]
    public async Task StartCommand_BuiltInReuseReadsParserValueNotSettings(string command, string? alias, int? port)
    {
        var descriptor = new FuncCommandOption<int?>("--port", alias, "Workload port");
        var contributor = Contributor("stack", descriptor);
        int? observed = -1;
        contributor.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(call =>
        {
            observed = call.Arg<IFuncCommandOptionValues>().GetValue(descriptor);
            return StartHostConfiguration.Empty;
        });
        var root = CreateRootWithContributors(contributor);

        await InvokeStartAsync(root, command, port.HasValue ? ["-p", "7081"] : []);

        observed.Should().Be(port);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.Port == (port ?? 9091)),
            Arg.Any<IStartInitializationRenderer>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCommand_ContributorDistinguishesOmittedFunctionsFromAnEmptyList()
    {
        var functions = new FuncCommandOption<string[]?>("--functions", null, "Functions");
        var contributor = Contributor("stack", functions);
        List<string[]?> observed = [];
        contributor.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(call =>
        {
            observed.Add(call.Arg<IFuncCommandOptionValues>().GetValue(functions));
            return StartHostConfiguration.Empty;
        });
        var root = CreateRootWithContributors(contributor);

        await InvokeStartAsync(root, "run", []);
        await InvokeStartAsync(root, "run", ["--functions"]);
        await InvokeStartAsync(root, "start", ["--functions", "Foo"]);

        observed.Should().SatisfyRespectively(
            omitted => omitted.Should().BeNull(),
            empty => empty.Should().BeEmpty(),
            supplied => supplied.Should().Equal("Foo"));
    }

    [Fact]
    public async Task StartCommand_SharedDescriptorsReadTheSameValueAcrossIndependentCommandTrees()
    {
        var first = new FuncCommandOption<int?>("--limit", "-l", "First");
        var second = new FuncCommandOption<int?>("--limit", "-l", "Second");
        var a = Contributor("alpha", first, first);
        var b = Contributor("beta", second);
        List<int?> observed = [];
        a.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(call =>
        {
            observed.Add(call.Arg<IFuncCommandOptionValues>().GetValue(first));
            return StartHostConfiguration.Empty;
        });
        b.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(call =>
        {
            observed.Add(call.Arg<IFuncCommandOptionValues>().GetValue(second));
            return StartHostConfiguration.Empty;
        });
        var root = CreateRootWithContributors(a, b);
        var reversed = CreateRootWithContributors(b, a);

        await InvokeStartAsync(root, "run", []);
        await InvokeStartAsync(reversed, "start", ["-l", "0"]);

        observed.Should().Equal(null, null, 0, 0);
    }

    [Theory]
    [InlineData("run", null)]
    [InlineData("start", 12)]
    public void StartCommand_RejectsExplicitDefaultsEvenForUnsharedOptions(string command, int? defaultValue)
    {
        var option = new FuncCommandOption<int?>("--limit", "-l", "Limit", defaultValue);
        var root = CreateRootWithContributors(Contributor("alpha", option));

        var result = root.Parse(command);

        result.Errors.Should().ContainSingle().Which.Message.Should().Contain("alpha").And.Contain("--limit").And.Contain("default").And.Contain("Configure");
        root.Parse("version").Errors.Should().BeEmpty();
    }

    [Fact]
    public void StartCommand_RejectsMatchingDefaultsWithoutHidingAValidDeclaration()
    {
        var a = Contributor("alpha", new FuncCommandOption<int>("--limit", "-l", "First", 0));
        var b = Contributor("beta", new FuncCommandOption<int>("--limit", "-l", "Second", 0));
        var valid = Contributor("gamma", new FuncCommandOption<int>("--limit", "-l", "Accepted"));

        foreach (var root in new[] { CreateRootWithContributors(a, b, valid), CreateRootWithContributors(valid, b, a) })
        {
            var result = root.Parse("run");

            result.Errors.Should().HaveCount(2).And.OnlyContain(error => error.Message.Contains("--limit") && error.Message.Contains("default"));
            var command = root.Subcommands.OfType<StartCommand>().Single();
            command.Options.Single(option => option.Name == "--limit").Description.Should().Be("Accepted");
        }
    }

    [Theory]
    [InlineData("value types")]
    [InlineData("aliases")]
    [InlineData("option names")]
    public async Task StartCommand_ConflictingDeclarationsRejectBothContributorsButNotOtherCommands(string difference)
    {
        var first = new FuncCommandOption<int>("--limit", "-l", "Limit");
        FuncCommandOption second = difference switch
        {
            "value types" => new FuncCommandOption<string>("--limit", "-l", "Limit"),
            "aliases" => new FuncCommandOption<int>("--limit", null, "Limit"),
            "option names" => new FuncCommandOption<int>("--other", "-l", "Other"),
            _ => throw new ArgumentOutOfRangeException(nameof(difference))
        };
        var a = Contributor("alpha", new FuncCommandOption<bool>("--a-only", "-a", "A"), first);
        var b = Contributor("beta", second, new FuncCommandOption<bool>("--b-only", "-b", "B"));
        var c = Contributor("gamma", new FuncCommandOption<bool>("--unrelated", null, "Unrelated"));

        foreach (var root in new[] { CreateRootWithContributors(a, b, c), CreateRootWithContributors(c, b, a) })
        {
            var result = root.Parse("run");

            result.Errors.Should().ContainSingle().Which.Message.Should().Contain("alpha").And.Contain("beta").And.Contain(difference);
            var command = root.Subcommands.OfType<StartCommand>().Single();
            command.Options.Select(o => o.Name).Should().Contain("--unrelated").And.NotContain(["--limit", "--other", "--a-only", "--b-only"]);
            command.Options.SelectMany(option => option.Aliases).Should().NotContain(["-a", "-b", "-l"]);
            root.Parse("start --a-only").Errors.Should().Contain(error => error.Message.Contains("alpha") && error.Message.Contains("beta"));
            (await root.Parse("run --help").InvokeAsync(cancellationToken: TestContext.Current.CancellationToken)).Should().Be(0);
            _interaction.AllOutput.Should().Contain("--unrelated").And.NotContain("--a-only").And.NotContain("--b-only");
            (await root.Parse("version").InvokeAsync(cancellationToken: TestContext.Current.CancellationToken)).Should().Be(0);
        }
    }

    [Fact]
    public void StartCommand_AliasCannotClaimAnotherPrimaryNameInEitherOrder()
    {
        var a = Contributor("alpha", new FuncCommandOption<bool>("--trace", "--log", "Trace"));
        var b = Contributor("beta", new FuncCommandOption<bool>("--log", null, "Log"));

        foreach (var root in new[] { CreateRootWithContributors(a, b), CreateRootWithContributors(b, a) })
        {
            root.Parse("start").Errors.Should().ContainSingle().Which.Message.Should().Contain("--log").And.Contain("alpha").And.Contain("beta");
        }
    }

    [Fact]
    public void StartCommand_RejectedContributorDoesNotSupplyHelpForAnOtherwiseValidOption()
    {
        var bad = Contributor("bad", new FuncCommandOption<bool>("--trace", null, "Rejected help"), new FuncCommandOption<string>("--port", null, "Wrong type"));
        var good = Contributor("good", new FuncCommandOption<bool>("--trace", null, "Accepted help"));

        var command = CreateRootWithContributors(bad, good).Subcommands.OfType<StartCommand>().Single();

        var trace = command.Options.Single(option => option.Name == "--trace");
        trace.Description.Should().Be("Accepted help");
        command.GetOptionHelpStack(trace).Should().BeSameAs(good.Stack.Descriptor);
    }

    [Theory]
    [InlineData("null-list")]
    [InlineData("null-option")]
    [InlineData("invalid-name")]
    [InlineData("throwing-getter")]
    public void StartCommand_InvalidDeclarationIsLocalToRun(string failure)
    {
        var bad = Contributor("bad-stack");
        bad.Options.Returns(_ => failure switch
        {
            "null-list" => null!,
            "null-option" => [null!],
            "invalid-name" => [new FuncCommandOption<bool>("--bad name", null, "Invalid")],
            "throwing-getter" => throw new InvalidOperationException("Cannot declare options."),
            _ => throw new ArgumentOutOfRangeException(nameof(failure))
        });

        var root = CreateRootWithContributors(bad);

        root.Parse("run").Errors.Should().ContainSingle().Which.Message.Should().Contain("bad-stack");
        root.Parse("version").Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task StartCommand_RejectsAnotherContributorsDescriptorEvenWhenNameAndTypeMatch()
    {
        var first = new FuncCommandOption<bool>("--shared", null, "Shared");
        var second = new FuncCommandOption<bool>("--shared", null, "Shared");
        var a = Contributor("alpha", first);
        var b = Contributor("beta", second);
        a.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(call =>
        {
            call.Arg<IFuncCommandOptionValues>().GetValue(second);
            return StartHostConfiguration.Empty;
        });
        var root = CreateRootWithContributors(a, b);

        var act = () => InvokeStartAsync(root, "run", ["--shared", "--verbose"]);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.Message.Should().Contain("alpha").And.Contain("--shared").And.Contain("same");
        var cause = error.InnerException.Should().BeOfType<ArgumentException>().Which;
        error.VerboseMessage.Should().Be(cause.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartCommand_FormatsContributorFailureOnlyWhenVerbose(bool verbose)
    {
        var failure = new RecordingContributorException();
        var contributor = Contributor("alpha");
        contributor.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(_ => throw failure);
        var root = CreateRootWithContributors(contributor);

        var act = () => InvokeStartAsync(root, "start", verbose ? ["--verbose"] : []);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        failure.WasFormatted.Should().Be(verbose);
        error.VerboseMessage.Should().Be(verbose ? failure.ToString() : null);
        error.Message.Should().Contain("alpha").And.NotContain("private detail");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Workload guidance")]
    public async Task StartCommand_PreservesContributorGracefulExceptionDetails(string? verboseMessage)
    {
        var failure = new GracefulException("Invalid options", isUserError: true, verboseMessage: verboseMessage);
        var contributor = Contributor("alpha");
        contributor.Configure(Arg.Any<IFuncCommandOptionValues>()).Returns(_ => throw failure);
        var root = CreateRootWithContributors(contributor);

        var act = () => InvokeStartAsync(root, "run", ["--verbose"]);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.InnerException.Should().BeSameAs(failure);
        error.IsUserError.Should().BeTrue();
        error.VerboseMessage.Should().Be(verboseMessage);
    }

    private sealed class RecordingContributorException() : InvalidOperationException("Configuration failed", new Exception("private detail"))
    {
        public bool WasFormatted { get; private set; }

        public override string ToString()
        {
            WasFormatted = true;
            return base.ToString();
        }
    }

    private static IStartHostOptionContributor Contributor(string id, params FuncCommandOption[] options)
    {
        var contributor = Substitute.For<IStartHostOptionContributor>();
        contributor.Stack.Returns(new TestProjectStack(id, id));
        contributor.Options.Returns(options);
        return contributor;
    }

    private FuncRootCommand CreateRootWithContributors(params IStartHostOptionContributor[] contributors)
    {
        var services = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(_cliVersionProvider);
            services.AddSingleton(_initializationRunner);
            services.ConfigureAll<HostStartupOptions>(options => options.Port = 9091);
            foreach (var contributor in contributors)
            {
                services.AddSingleton(contributor);
            }
        });
        return Parser.CreateCommand(services);
    }

    private async Task InvokeStartAsync(FuncRootCommand root, string command, string[] args)
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        _initializationRunner.RunAsync(Arg.Any<StartInitializationContext>(), Arg.Any<IStartInitializationRenderer>(), Arg.Any<CancellationToken>())
            .Returns(CreateInitializationResult(source));
        var parsed = root.Parse([command, _tempDir, "--format=plain", .. args]);
        parsed.Errors.Should().BeEmpty();

        int exitCode = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, TestContext.Current.CancellationToken);
        exitCode.Should().Be(0);
    }

    private sealed class FakeStartHostOptionContributor(string displayName = "fake", string id = "fake") : IStartHostOptionContributor
    {
        public IProjectStack Stack { get; } = new TestProjectStack(id, displayName);

        public FuncCommandOption<bool> Option { get; } = new("--fake-stack-option", null, "Enable preparation");

        private FuncCommandOption<string?> ValueOption { get; } = new("--fake-preparation-value", null, "Preparation value");

        public IReadOnlyList<FuncCommandOption> Options => [Option, ValueOption];

        public StartHostConfiguration Configure(IFuncCommandOptionValues options)
        {
            var items = new FunctionsProjectItems();
            items.Add<IFakePreparationOptions>(new FakePreparationOptions(options.GetValue(Option)));

            string? value = options.GetValue(ValueOption);
            if (value is not null)
            {
                items.Add("fake-preparation-value", value);
            }

            return new StartHostConfiguration { Items = items };
        }
    }

    private interface IFakePreparationOptions
    {
        public bool Enabled { get; }
    }

    private sealed record FakePreparationOptions(bool Enabled) : IFakePreparationOptions;

    [Theory]
    [InlineData("start")]
    [InlineData("run")]
    public async Task StartCommand_ParsesWorkloadPreparationOptions(string command)
    {
        var contributor = new FakeStartHostOptionContributor();
        var root = CreateRootWithContributors(contributor);

        await InvokeStartAsync(root, command, ["--fake-stack-option", "--fake-preparation-value", "private-option-value", "--offline", "--no-build"]);

        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context =>
                context.Options.Offline && context.Options.NoBuild
                && context.Options.StackHostConfigurations[contributor.Stack].Items.Get<IFakePreparationOptions>().Enabled
                && context.Options.StackHostConfigurations[contributor.Stack].Items.Get<string>("fake-preparation-value") == "private-option-value"
                && !context.Options.StackHostConfigurations[contributor.Stack].EnvironmentVariables.Any()),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());

        var initialization = (StartInitializationContext)_initializationRunner.ReceivedCalls().Single().GetArguments()[0]!;
        var project = new PreparationRecordingProject(_tempDir, contributor.Stack);
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("fake");
        worker.WorkerConfigPath.Returns(Path.Combine(_tempDir, "worker.config.json"));
        ILocalSettingsProvider localSettings = Substitute.For<ILocalSettingsProvider>();
        localSettings.Get(Arg.Any<IDirectory>()).Returns(LocalSettingsSnapshot.Empty);
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        var step = new PrepareProjectHostRunInitializationStep(localSettings, environment, _interaction, Substitute.For<IHostSecretsDirectory>());
        var state = new StartInitializationState { Project = project, Worker = worker };
        var stepContext = new StartInitializationStepContext(initialization, state, step, Substitute.For<IStartInitializationRenderer>(), TimeProvider.System);

        await step.ExecuteAsync(stepContext, TestContext.Current.CancellationToken);

        project.Context!.Items.Get<IFakePreparationOptions>().Enabled.Should().BeTrue();
        project.Context.Items.Get<string>("fake-preparation-value").Should().Be("private-option-value");
        project.Context.Offline.Should().BeTrue();
        project.Context.SkipBuild.Should().BeTrue();
        project.Context.EnvironmentVariables.Keys.Should().NotContain("--fake-stack-option");
        project.Context.EnvironmentVariables.Values.Should().NotContain("private-option-value");
    }

    private sealed class PreparationRecordingProject(string directory, IProjectStack stack) : FunctionsProject
    {
        public FunctionsProjectHostRunContext? Context { get; private set; }

        public override IDirectory WorkingDirectory { get; } = new SystemFileSystem().GetDirectory(directory);

        public override IProjectStack Stack => stack;

        public override bool SupportsExtensionBundles => true;

        public override FunctionsWorkerReference WorkerReference { get; } = FunctionsWorkerReference.FromWorkload("fake");

        public override Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void StartCommand_HasExpectedOptions()
    {
        var cmd = new StartCommand(_interaction, _palette, _cliVersionProvider,
            _initializationRunner,
            Substitute.For<IOptionsMonitor<HostStartupOptions>>(),
            _shortcutLabels,
            _platform);

        var optionNames = cmd.Options.Select(o => o.Name).ToList();

        optionNames.Should().Contain("--port");
        optionNames.Should().Contain("--cors");
        optionNames.Should().Contain("--cors-credentials");
        optionNames.Should().Contain("--functions");
        optionNames.Should().Contain("--no-build");
        optionNames.Should().Contain("--enable-auth");
        optionNames.Should().Contain("--profile");
        optionNames.Should().Contain("--host-version");
        optionNames.Should().Contain("--offline");
        optionNames.Should().Contain("--format");
        optionNames.Should().Contain("--no-tui");
        optionNames.Should().Contain("--log-file");
        optionNames.Should().Contain("--demo");
        optionNames.Should().Contain("--pause-on-error");
        optionNames.Should().NotContain("--output");
    }

    [Theory]
    [InlineData("--output", "plain")]
    [InlineData("--output=plain")]
    public void StartCommand_RemovedOutputOption_ReportsUnrecognizedOption(params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);

        ParseResult result = root.Parse(["start", _tempDir, .. args]);

        result.Errors.Should().Contain(error =>
            error.Message.Contains("Unrecognized", StringComparison.Ordinal)
            && error.Message.Contains("--output", StringComparison.Ordinal));
    }

    [Fact]
    public void LegacyHostStartArguments_NormalizeToStartCommand()
    {
        string[] args = ["host", "start", "--pause-on-error", "--port", "7072"];

        string[] normalized = LegacyStartArgumentNormalizer.Normalize(args);

        normalized.Should().Equal("start", "--pause-on-error", "--port", "7072");
    }

    [Fact]
    public void LegacyHostStartArguments_NormalizedCommandParsesWithoutErrors()
    {
        var root = TestParser.CreateRoot(_interaction);
        string[] args = LegacyStartArgumentNormalizer.Normalize(["host", "start", "--pause-on-error", "--port", "7072"]);

        ParseResult result = root.Parse(args);

        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void StartCommand_RegisteredInParser()
    {
        var root = TestParser.CreateRoot(_interaction);
        var runCommand = root.Subcommands.SingleOrDefault(c => c.Name == "run");

        runCommand.Should().NotBeNull();
        runCommand!.Aliases.Should().Contain("start");
    }

    [Fact]
    public async Task StartCommand_InvokableByRunName()
    {
        var nonExistent = Path.Combine(_tempDir, "does-not-exist");
        var root = TestParser.CreateRoot(_interaction);
        var result = root.Parse($"run \"{nonExistent}\"");

        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        var ex = (await FluentActions.Awaiting(() => result.InvokeAsync(config)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("does not exist");
    }

    [Fact]
    public async Task StartCommand_NonExistentPath_ThrowsGracefulException()
    {
        var nonExistent = Path.Combine(_tempDir, "does-not-exist");
        var root = TestParser.CreateRoot(_interaction);
        var result = root.Parse($"start \"{nonExistent}\"");

        // Disable the default exception handler so GracefulException propagates,
        // matching production wiring.
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        var ex = (await FluentActions.Awaiting(() => result.InvokeAsync(config)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("does not exist");
        ex.Message.Should().Contain(nonExistent);
    }

    [Fact]
    public async Task StartCommand_InvalidFormatMode_ThrowsGracefulException()
    {
        var root = TestParser.CreateRoot(_interaction);
        var result = root.Parse($"start \"{_tempDir}\" --format=bogus");

        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        var ex = (await FluentActions.Awaiting(() => result.InvokeAsync(config)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Contain("--format");
        ex.Message.Should().Contain("bogus");
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("compact")]
    public async Task StartCommand_RunsInitializationBeforeDashboardPipeline(string outputMode)
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);

        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(_cliVersionProvider);
            services.AddSingleton(_initializationRunner);
        });
        var root = Parser.CreateCommand(services);
        string commandLine = $"start \"{_tempDir}\" --format={outputMode} --profile flex --host-version 4.900.0 --offline "
            + "--no-build --enable-auth --port 9090 --functions HttpTrigger "
            + "--cors http://localhost,http://example --cors-credentials";
        var result = root.Parse(commandLine);

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        string[] expectedWarnings = outputMode == "compact"
            ? ["WARNING: Interactive input or ANSI output is unavailable; falling back to --format=plain."]
            : [];
        _interaction.Lines.Where(line => line.StartsWith("WARNING:", StringComparison.Ordinal)).Should().Equal(expectedWarnings);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context =>
                context.Options.WorkingDirectory.Info.FullName == new DirectoryInfo(_tempDir).FullName
                && context.ProfileName == "flex"
                && context.CliVersion == "5.0.0-test"
                && context.Options.OutputMode == OutputMode.Plain
                && context.Options.RequestedProfileName == "flex"
                && context.Options.RequestedHostVersion == "4.900.0"
                && context.Options.Offline
                && context.Options.NoBuild
                && context.Options.EnableAuth
                && !context.Options.DemoMode
                && context.Options.Port == 9090
                && context.Options.Functions.SequenceEqual(new[] { "HttpTrigger" })
                && context.Options.Cors.SequenceEqual(new[] { "http://localhost", "http://example" })
                && context.Options.CorsCredentials),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCommand_ManagedAzuriteReturns500_SuggestsRunCommand()
    {
        InMemoryHostEventStream source = new();
        source.Write(new HostLogEntry(
            DateTimeOffset.UnixEpoch,
            "Host.Process",
            LogLevel.Information,
            default,
            "Status: 500 (Internal Server Error) Server: Azurite-Blob/3.35.0",
            Exception: null,
            HostLogEntry.EmptyAttributes));
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source) with
        {
            AzuritePaths = new AzuriteManagedPaths("azurite-data", "azurite.log")
        };
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);

        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(_cliVersionProvider);
            services.AddSingleton(_initializationRunner);
        });
        var root = Parser.CreateCommand(services);

        int exitCode = await root.Parse($"run \"{_tempDir}\" --format=plain")
            .InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(line =>
            line.Contains("Managed Azurite returned a 500", StringComparison.Ordinal)
            && line.Contains("run 'azfunc run' again", StringComparison.Ordinal));
        _interaction.Lines.Should().NotContain(line => line.Contains("azfunc start", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("node", "node", true)]
    [InlineData("https://feed.test/runtime?sig=runtime-secret", "https://feed.test/runtime", false)]
    public async Task StartCommand_WhenHostReportsFailure_RedactsGracefulExceptionAndLogFileDiagnostic(
        string runtime, string expectedRuntime, bool includeCause)
    {
        InMemoryHostEventStream source = new();
        source.Write(new HostLogEntry(
            DateTimeOffset.UnixEpoch,
            "RpcFunctionInvocationDispatcher",
            LogLevel.Error,
            default,
            "Exceeded language worker restart retry count for runtime:node. Host detail: https://feed.test/index?sig=host-log",
            Exception: null,
            new Dictionary<string, object?>
            {
                [HostLogAttributeKeys.CliEventKind] = CliEventKinds.HostFailed,
                [HostLogAttributeKeys.WorkerRuntime] = runtime,
            })
        {
            ExceptionDetails = includeCause
                ? new HostLogExceptionDetails(
                    "WorkerProcessExitException",
                    "node exited with code 1",
                    InnerException: new HostLogExceptionDetails("System.Exception", "See https://user:password@feed.test/index?sig=secret"))
                : null,
        });
        source.Complete();
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateInitializationResult(source));

        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(_cliVersionProvider);
            services.AddSingleton(_initializationRunner);
        });
        var root = Parser.CreateCommand(services);

        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        string logPath = Path.Combine(_tempDir, "run.log");
        var ex = (await FluentActions.Awaiting(() => root.Parse($"run \"{_tempDir}\" --format=plain --log-file \"{logPath}\"").InvokeAsync(config))
            .Should().ThrowAsync<GracefulException>()).Which;
        string expectedMessage = $"The {expectedRuntime} worker failed and could not be restarted, so the host stopped.";
        if (includeCause)
        {
            expectedMessage += " Cause: WorkerProcessExitException: node exited with code 1 ---> System.Exception: See https://feed.test/index";
        }

        ex.Message.Should().Be(expectedMessage);
        using var reader = new StreamReader(File.Open(logPath, FileMode.Open, FileAccess.Read, FileShare.None));
        string log = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        log.Should().Contain("Host detail: https://feed.test/index?sig=host-log");
        string diagnostic = log.Split('\n').Should().ContainSingle(line => line.Contains("[error] Azure Functions CLI:", StringComparison.Ordinal)).Subject;
        diagnostic.TrimEnd('\r').Should().Be($"[error] Azure Functions CLI: {expectedMessage}");
    }

    [Fact]
    public async Task StartCommand_WhenStartupInputPreventsHandoff_FallsBackWithoutOpeningATerminal()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        IInteractionService interaction = Substitute.For<IInteractionService>();
        ITerminalSessionFactory factory = Substitute.For<ITerminalSessionFactory>();
        interaction.IsInteractive.Returns(true);
        interaction.Theme.Returns(new DefaultTheme());
        interaction.CanUseFullScreen(factory).Returns(true, false);
        _initializationRunner.RunAsync(Arg.Any<StartInitializationContext>(), Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>()).Returns(CreateInitializationResult(source));
        IServiceProvider services = TestParser.BuildServiceProviderWith(interaction, collection =>
        {
            collection.AddSingleton(_cliVersionProvider);
            collection.AddSingleton(_initializationRunner);
            collection.AddSingleton(factory);
        });
        var root = Parser.CreateCommand(services);

        int exitCode = await root.Parse($"run \"{_tempDir}\"").InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        interaction.Received().WriteWarning(
            "Full-screen input is unavailable after initialization; continuing with --format=plain for this run.");
        interaction.DidNotReceive().OpenFullScreen(Arg.Any<ITerminalSessionFactory>(), Arg.Any<CancellationToken>());
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.OutputMode == OutputMode.Compact),
            Arg.Any<IStartInitializationRenderer>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartCommand_AccessibleOutputOnInteractiveTerminal_StreamsLabeledFunctionRow(bool requestCompact)
    {
        using var stdout = new BufferedConsole(interactive: true, ansi: true);
        using var stderr = new BufferedConsole(interactive: true, ansi: true);
        stdout.Profile.Width = 50;
        var interaction = new SpectreInteractionService(new DefaultTheme(), stdout, stderr, accessibleOutput: true);
        var factory = Substitute.For<ITerminalSessionFactory>();
        factory.IsSupported(stdout).Returns(true);

        var source = new InMemoryHostEventStream();
        string[] httpMethods = ["GET"];
        source.Write(new HostLogEntry(
            DateTimeOffset.UnixEpoch,
            "Host.Lifecycle",
            LogLevel.Information,
            default,
            string.Empty,
            Exception: null,
            new Dictionary<string, object?>
            {
                [HostLogAttributeKeys.CliEventKind] = CliEventKinds.FunctionDiscovered,
                [HostLogAttributeKeys.FunctionName] = "HttpTrigger",
                [HostLogAttributeKeys.FunctionTriggerType] = "http",
                [HostLogAttributeKeys.FunctionRoute] = "/api/hello",
                [HostLogAttributeKeys.FunctionHttpMethods] = httpMethods,
                [HostLogAttributeKeys.HostListenUri] = "http://localhost:7071",
            }));
        source.Complete();
        _initializationRunner.RunAsync(Arg.Any<StartInitializationContext>(), Arg.Any<IStartInitializationRenderer>(), Arg.Any<CancellationToken>())
            .Returns(CreateInitializationResult(source));
        var cmd = new StartCommand(interaction, _palette, _cliVersionProvider, _initializationRunner,
            CreateHostStartupOptions(), _shortcutLabels, _platform, terminalFactory: factory);
        var root = new RootCommand { cmd };
        string[] args = requestCompact ? ["start", _tempDir, "--format=compact"] : ["start", _tempDir];

        int exitCode = await root.Parse(args).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        interaction.IsInteractive.Should().BeTrue();
        factory.DidNotReceive().Open(Arg.Any<Spectre.Console.IAnsiConsole>());
        stdout.Output.Split(Environment.NewLine).Should()
            .Contain("Function: HttpTrigger, Trigger: http, Route / Source: GET http://localhost:7071/api/hello");
    }

    [Fact]
    public async Task StartCommand_DemoSwitch_SetsDemoMode()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        var cmd = new StartCommand(
            _interaction,
            _palette,
            _cliVersionProvider,
            _initializationRunner,
            CreateHostStartupOptions(),
            _shortcutLabels,
            _platform);
        var root = new RootCommand { cmd };
        var result = root.Parse($"start \"{_tempDir}\" --format=plain --demo");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.DemoMode),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("run")]
    [InlineData("start")]
    public async Task StartCommand_ExplicitZeroPort_OverridesConfiguredPort(string command)
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateInitializationResult(source));
        var options = Substitute.For<IOptionsMonitor<HostStartupOptions>>();
        options.Get(Arg.Any<string>()).Returns(new HostStartupOptions { Port = 9091 });
        var cmd = new StartCommand(_interaction, _palette, _cliVersionProvider, _initializationRunner, options, _shortcutLabels, _platform);
        var root = new RootCommand { cmd };

        int exitCode = await root.Parse([command, _tempDir, "--format", "plain", "--port", "0", "--no-build", "--no-azurite"])
            .InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.Port == 0),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCommand_UsesConfiguredHostStartupDefaults_WhenOptionsAreNotProvided()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        IOptionsMonitor<HostStartupOptions> options = Substitute.For<IOptionsMonitor<HostStartupOptions>>();
        var startupOptions = new HostStartupOptions
        {
            Port = 9091,
            Address = "0.0.0.0",
            Cors = "http://localhost,http://example",
            CorsCredentials = true,
        };
        options.Get(Arg.Any<string>()).Returns(startupOptions);
        var cmd = new StartCommand(_interaction, _palette, _cliVersionProvider, _initializationRunner, options, _shortcutLabels, _platform);
        var root = new RootCommand { cmd };
        var result = root.Parse($"start \"{_tempDir}\" --format=plain");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        options.Received(1).Get(new DirectoryInfo(_tempDir).FullName);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context =>
                context.Options.Port == 9091
                && context.Options.Address == "0.0.0.0"
                && context.Options.Cors.SequenceEqual(new[] { "http://localhost", "http://example" })
                && context.Options.CorsCredentials),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("run", "0.0.0.0")]
    [InlineData("start", "0.0.0.0")]
    [InlineData("run", "127.0.0.1")]
    [InlineData("start", "::1")]
    public async Task StartCommand_ExplicitAddress_OverridesConfiguredAddress(string command, string address)
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateInitializationResult(source));
        var options = Substitute.For<IOptionsMonitor<HostStartupOptions>>();
        options.Get(Arg.Any<string>()).Returns(new HostStartupOptions { Address = "192.0.2.1" });
        var cmd = new StartCommand(_interaction, _palette, _cliVersionProvider, _initializationRunner, options, _shortcutLabels, _platform);
        var root = new RootCommand { cmd };

        int exitCode = await root.Parse([command, _tempDir, "--format", "plain", "--port", "0", "--address", address])
            .InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.Port == 0 && context.Options.Address == address),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCommand_UsesCurrentHostStartupOptions_WhenPathIsProjectDirectory()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        var options = Substitute.For<IOptionsMonitor<HostStartupOptions>>();
        var startupOptions = new HostStartupOptions
        {
            Port = 9092,
        };
        options.CurrentValue.Returns(startupOptions);
        var cmd = new StartCommand(_interaction, _palette, _cliVersionProvider, _initializationRunner, options, _shortcutLabels, _platform);
        var root = new RootCommand { cmd };
        string projectDirectory = Environment.CurrentDirectory;
        var result = root.Parse($"start \"{projectDirectory}\" --format=plain");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        options.DidNotReceive().Get(Arg.Any<string>());
        await _initializationRunner.Received(1).RunAsync(
            Arg.Is<StartInitializationContext>(context => context.Options.Port == 9092),
            Arg.Any<IStartInitializationRenderer>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCommand_CompletesProjectHostRunAfterDashboardPipeline()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        var cmd = new StartCommand(
            _interaction,
            _palette,
            _cliVersionProvider,
            _initializationRunner,
            CreateHostStartupOptions(),
            _shortcutLabels,
            _platform);
        var root = new RootCommand { cmd };
        var result = root.Parse($"start \"{_tempDir}\" --format=plain");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        TestFunctionsProject project = initializationResult.Project.Should().BeOfType<TestFunctionsProject>().Subject;
        FunctionsProjectHostRunCompletionContext completion = project.CompletionContexts.Should().ContainSingle().Subject;
        completion.RunContext.Should().BeSameAs(initializationResult.HostRunContext);
        FunctionsProjectHostRunOutcome.Completed completed =
            completion.Outcome.Should().BeOfType<FunctionsProjectHostRunOutcome.Completed>().Subject;
        completed.ExitCode.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task StartCommand_ReturnsHostLifecycleExitCodeAndLogsNonzeroExit(int hostExitCode)
    {
        var source = new CompletedLifecycleEventStream(hostExitCode);
        StartInitializationResult initializationResult = CreateInitializationResult(source);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        var cmd = new StartCommand(
            _interaction,
            _palette,
            _cliVersionProvider,
            _initializationRunner,
            CreateHostStartupOptions(),
            _shortcutLabels,
            _platform);
        var root = new RootCommand { cmd };
        string logPath = Path.Combine(_tempDir, "run.log");
        var result = root.Parse($"start \"{_tempDir}\" --format=plain --log-file \"{logPath}\"");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(hostExitCode);
        TestFunctionsProject project = initializationResult.Project.Should().BeOfType<TestFunctionsProject>().Subject;
        FunctionsProjectHostRunCompletionContext completion = project.CompletionContexts.Should().ContainSingle().Subject;
        FunctionsProjectHostRunOutcome.Completed completed =
            completion.Outcome.Should().BeOfType<FunctionsProjectHostRunOutcome.Completed>().Subject;
        completed.ExitCode.Should().Be(hostExitCode);
        string[] log = await File.ReadAllLinesAsync(logPath, TestContext.Current.CancellationToken);
        if (hostExitCode == 0)
        {
            log.Should().BeEmpty();
        }
        else
        {
            log.Should().Equal($"[error] Azure Functions CLI: The host exited with code {hostExitCode}.");
        }
    }

    [Fact]
    public async Task StartCommand_ProjectCleanupFailure_DoesNotReplaceExitCode()
    {
        var source = new InMemoryHostEventStream();
        source.Complete();
        var project = new TestFunctionsProject
        {
            CleanupException = new InvalidOperationException("cleanup failed"),
        };
        StartInitializationResult initializationResult = CreateInitializationResult(source, project);
        _initializationRunner.RunAsync(
                Arg.Any<StartInitializationContext>(),
                Arg.Any<IStartInitializationRenderer>(),
                Arg.Any<CancellationToken>())
            .Returns(initializationResult);
        var cmd = new StartCommand(
            _interaction,
            _palette,
            _cliVersionProvider,
            _initializationRunner,
            CreateHostStartupOptions(),
            _shortcutLabels,
            _platform);
        var root = new RootCommand { cmd };
        var result = root.Parse($"start \"{_tempDir}\" --format=plain");

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain("WARNING: Project cleanup failed: cleanup failed");
    }

    [Fact]
    public async Task StartCommand_CancelledBeforeTakingOwnership_StopsHostAndManagedAzurite()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        IHostEventStream hostStream = Substitute.For<IHostEventStream>();
        IAzuriteProcess azurite = Substitute.For<IAzuriteProcess>();
        StartInitializationResult initializationResult = CreateInitializationResult(hostStream) with
        {
            ManagedAzurite = ManagedAzuriteHandle.Owning(azurite, AzuriteLaunchMode.Native),
        };
        _initializationRunner.RunAsync(Arg.Any<StartInitializationContext>(), Arg.Any<IStartInitializationRenderer>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                // Ctrl+C arrives after startup finished but before the completion event is rendered.
                cts.Cancel();
                return initializationResult;
            });
        IServiceProvider services = TestParser.BuildServiceProviderWith(_interaction, services =>
        {
            services.AddSingleton(_cliVersionProvider);
            services.AddSingleton(_initializationRunner);
        });

        Func<Task> act = () => Parser.CreateCommand(services).Parse($"run \"{_tempDir}\" --format=plain")
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await hostStream.Received(1).DisposeAsync();
        await azurite.Received(1).StopAsync(Arg.Any<CancellationToken>());
        await azurite.Received(1).DisposeAsync();
    }

    private static StartInitializationResult CreateInitializationResult(IHostEventStream eventStream, TestFunctionsProject? project = null)
    {
        project ??= new TestFunctionsProject();
        var hostRunContext = new FunctionsProjectHostRunContext(
            project.WorkingDirectory,
            project.TestWorker,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        var runInfo = new DashboardRunInfo(CliVersion: "5.0.0-test", ProfileName: "none", StackName: ".NET");
        return new StartInitializationResult(
            runInfo,
            eventStream,
            HostVersion: "4.834.0",
            BundleRequired: false,
            BundleVersion: null,
            project,
            project.TestWorker,
            hostRunContext);
    }

    private static IOptionsMonitor<HostStartupOptions> CreateHostStartupOptions()
    {
        var options = Substitute.For<IOptionsMonitor<HostStartupOptions>>();
        var startupOptions = new HostStartupOptions();
        options.Get(Arg.Any<string>()).Returns(startupOptions);
        options.CurrentValue.Returns(startupOptions);
        return options;
    }

    private sealed class TestFunctionsProject : FunctionsProject
    {
        private readonly IDirectory _workingDirectory = new SystemFileSystem().CurrentDirectory;
        private readonly FunctionsWorkerReference _workerReference = FunctionsWorkerReference.FromWorkload("dotnet-isolated");

        public List<FunctionsProjectHostRunCompletionContext> CompletionContexts { get; } = [];

        public Exception? CleanupException { get; init; }

        public IFunctionsWorker TestWorker { get; } = new TestFunctionsWorker();

        public override IDirectory WorkingDirectory => _workingDirectory;

        public override IProjectStack Stack { get; } = new TestProjectStack("dotnet-isolated", ".NET");

        public override bool SupportsExtensionBundles => false;

        public override FunctionsWorkerReference WorkerReference => _workerReference;

        public override Task CompleteHostRunAsync(FunctionsProjectHostRunCompletionContext context, CancellationToken cancellationToken)
        {
            CompletionContexts.Add(context);
            if (CleanupException is not null)
            {
                throw CleanupException;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class TestFunctionsWorker : IFunctionsWorker
    {
        public FunctionsWorkerId Id => new("dotnet-isolated");

        public string WorkerRuntime => "dotnet-isolated";

        public string WorkerConfigPath => "worker.config.json";

        public string Version => "1.0.0";
    }

    private sealed class CompletedLifecycleEventStream(int exitCode) : IHostEventStream, IHostEventStreamLifecycle
    {
        public async IAsyncEnumerable<HostLogEntry> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task RequestShutdownAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken)
            => Task.FromResult(exitCode);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
