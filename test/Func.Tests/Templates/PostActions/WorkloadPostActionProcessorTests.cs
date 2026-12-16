// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;
using IPostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class WorkloadPostActionProcessorTests : IDisposable
{
    private static readonly Guid _actionId = Guid.NewGuid();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-workload-action-tests-" + Guid.NewGuid().ToString("N"));
    private readonly IInteractionService _interaction = Substitute.For<IInteractionService>();

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Collectible workload assemblies can remain locked until the test runner releases its references.
        }
        catch (IOException)
        {
            // Best-effort cleanup; a lingering workload handle must not mask the test outcome.
        }
    }

    [Theory]
    [InlineData("node", "TypeScript", false)]
    [InlineData("NODE-ALIAS", "TS", false)]
    [InlineData(" node ", " TypeScript ", false)]
    [InlineData("python", "Python", false)]
    [InlineData("node", "TypeScript", true)]
    public async Task ProcessPostActionsAsync_DuplicateIds_SelectsEligibleProcessorRegardlessOfRegistrationOrder(
        string stack, string language, bool reverseWorkloads)
    {
        var node = Processor();
        var python = Processor("python", "Python");
        ServiceCollection services = Services();
        if (reverseWorkloads)
        {
            Register(services, python);
            Register(services, node);
        }
        else
        {
            Register(services, node);
            Register(services, python);
        }

        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template(stack, language), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Success);
        node.Received(1).CanProcess(Arg.Is<PostActionSelectionContext>(context =>
            context.Stack == stack.Trim() && context.Language == language.Trim()));
        python.Received(1).CanProcess(Arg.Is<PostActionSelectionContext>(context =>
            context.Stack == stack.Trim() && context.Language == language.Trim()));
        bool isPython = stack == "python";
        await (isPython ? python : node).Received(1).ProcessAsync(
            Arg.Is<PostActionContext>(context => context.Action.ActionId == _actionId), TestContext.Current.CancellationToken);
        (isPython ? node : python).ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == "ProcessAsync");
    }

    [Theory]
    [InlineData(null, "TypeScript")]
    [InlineData("node", null)]
    [InlineData("", "TypeScript")]
    [InlineData("  ", "TypeScript")]
    [InlineData("node", " ")]
    [InlineData("unknown", "TypeScript")]
    [InlineData("node", "Python")]
    public async Task ProcessPostActionsAsync_MissingOrUnmatchedTags_FailsWithManualInstructions(string? stack, string? language)
    {
        var processor = Processor();
        ServiceCollection services = Services();
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template(stack, language), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Failure);
        _interaction.Received().WriteLine("Manual instructions: Complete this manually.");
        _interaction.Received().WriteLine("  Restore dependencies");
        string expectedStack = stack?.Trim() ?? string.Empty;
        string expectedLanguage = language?.Trim() ?? string.Empty;
        processor.Received(1).CanProcess(Arg.Is<PostActionSelectionContext>(context =>
            context.Stack == expectedStack && context.Language == expectedLanguage));
        _interaction.Received().WriteError(Arg.Is<string>(message =>
            message.StartsWith("No workload processor matches", StringComparison.Ordinal)));

        await processor.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessPostActionsAsync_StackServicesNotResolved_ProcessorCanContributeWithoutOwningStack()
    {
        ServiceCollection services = Services();
        services.AddSingleton<IProjectStack>(_ => throw new InvalidOperationException("Stack resolution is unnecessary."));
        var processor = Processor();
        var builder = new DefaultFunctionsCliBuilder(services, TestWorkloads.CreateInfo());
        builder.AddTemplateComponent(processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Success);
        await processor.Received(1).ProcessAsync(Arg.Any<PostActionContext>(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessPostActionsAsync_AmbiguousWorkloads_FailsWithoutExecutingEither()
    {
        ServiceCollection services = Services();
        var first = Processor();
        var second = Processor();
        Register(services, first, "First.Workload");
        Register(services, second, "Second.Workload");
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Failure);
        _interaction.Received().WriteError(Arg.Is<string>(message =>
            message.StartsWith("Multiple workload processors", StringComparison.Ordinal)
            && message.Contains("First.Workload", StringComparison.Ordinal)
            && message.Contains("Second.Workload", StringComparison.Ordinal)
            && message.Contains(_actionId.ToString(), StringComparison.Ordinal)));
        first.Received(1).CanProcess(Arg.Any<PostActionSelectionContext>());
        second.Received(1).CanProcess(Arg.Any<PostActionSelectionContext>());
        await first.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        await second.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessPostActionsAsync_DuplicateEligibleRegistrationsWithinWorkload_FailsWithoutExecuting(bool sameInstance)
    {
        ServiceCollection services = Services();
        var first = Processor();
        var second = sameInstance ? first : Processor();
        var builder = new DefaultFunctionsCliBuilder(services, TestWorkloads.CreateInfo());
        builder.AddTemplateComponent(first);
        builder.AddTemplateComponent(second);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Failure);
        first.Received(sameInstance ? 2 : 1).CanProcess(Arg.Any<PostActionSelectionContext>());
        await first.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        await second.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessPostActionsAsync_CoreAlwaysWins_WithoutEvaluatingWorkloadPredicate(bool coreFirst)
    {
        ServiceCollection services = Services();
        var core = Substitute.For<ICorePostActionProcessor>();
        core.Id.Returns(_actionId);
        core.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(true);
        if (coreFirst)
        {
            services.AddSingleton(core);
            services.AddTemplateComponent<ICorePostActionProcessor, ICorePostActionProcessor>();
        }

        var workload = Processor();
        workload.CanProcess(Arg.Any<PostActionSelectionContext>())
            .Returns(_ => throw new InvalidOperationException("Must not evaluate a shadowed predicate."));
        var builder = new DefaultFunctionsCliBuilder(services, TestWorkloads.CreateInfo());
        builder.AddTemplateComponent(workload);
        if (!coreFirst)
        {
            services.AddSingleton(core);
            services.AddTemplateComponent<ICorePostActionProcessor, ICorePostActionProcessor>();
        }

        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template(null, null), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Success);
        await core.Received(1).ProcessAsync(Arg.Any<EnginePostActionContext>(), TestContext.Current.CancellationToken);
        workload.DidNotReceiveWithAnyArgs().CanProcess(default!);
        await workload.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    public async Task ProcessPostActionsAsync_WorkloadResult_PreservesDispatcherBehavior(
        bool succeeds, bool continueOnError, bool dryRun, bool expectedSuccess)
    {
        ServiceCollection services = Services();
        var processor = Processor();
        processor.ProcessAsync(Arg.Any<PostActionContext>(), Arg.Any<CancellationToken>()).Returns(succeeds);
        Register(services, processor);
        var ineligible = Processor("python", "Python");
        Register(services, ineligible);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(continueOnError), dryRun, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(expectedSuccess ? PostActionExecutionStatus.Success : PostActionExecutionStatus.Failure);
        await ineligible.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        if (dryRun)
        {
            processor.DidNotReceiveWithAnyArgs().CanProcess(default!);
            await processor.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        }
        else
        {
            await processor.Received(1).ProcessAsync(Arg.Any<PostActionContext>(), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ProcessPostActionsAsync_PredicateThrows_PropagatesWithoutExecutingAnyProcessor()
    {
        ServiceCollection services = Services();
        var first = Processor();
        var second = Processor();
        var exception = new InvalidOperationException("Predicate defect");
        second.CanProcess(Arg.Any<PostActionSelectionContext>()).Returns(_ => throw exception);
        Register(services, first);
        Register(services, second);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        Func<Task> act = () => templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(exception);
        await first.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        await second.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessPostActionsAsync_SelectionFails_HonorsContinueOnError(bool ambiguous)
    {
        ServiceCollection services = Services();
        Register(services, Processor(ambiguous ? "node" : "python", ambiguous ? "TypeScript" : "Python"));
        if (ambiguous)
        {
            Register(services, Processor());
        }

        var nextId = Guid.NewGuid();
        var next = Substitute.For<ICorePostActionProcessor>();
        next.Id.Returns(nextId);
        next.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(true);
        services.AddSingleton(next);
        services.AddTemplateComponent<ICorePostActionProcessor, ICorePostActionProcessor>();
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());
        var result = Result(continueOnError: true);
        var creation = result.CreationResult!;
        var firstAction = creation.PostActions[0];
        var nextAction = Substitute.For<IPostAction>();
        nextAction.ActionId.Returns(nextId);
        creation.PostActions.Returns([firstAction, nextAction]);

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), result, false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Failure);
        _interaction.Received().WriteLine("Manual instructions: Complete this manually.");
        await next.Received(1).ProcessAsync(Arg.Any<EnginePostActionContext>(), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessPostActionsAsync_WorkloadThrows_PropagatesException(bool cancellation)
    {
        ServiceCollection services = Services();
        var processor = Processor();
        Exception exception = cancellation
            ? new OperationCanceledException(TestContext.Current.CancellationToken)
            : new InvalidOperationException("Workload defect");
        processor.ProcessAsync(Arg.Any<PostActionContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(exception));
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        Func<Task> act = () => templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(exception);
    }

    [Fact]
    public async Task ProcessPostActionsAsync_ProjectsActionAndOutputs()
    {
        ServiceCollection services = Services();
        var processor = Processor();
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        TemplateEngineContext engineContext = new(
            WorkingDirectory.FromExplicit(_root),
            new TemplateEngineProjectContext(WorkingDirectory.FromExplicit(_root), "node", "TypeScript"));
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(engineContext);
        var result = Result(continueOnError: true);
        var arguments = new Dictionary<string, string> { ["command"] = "restore" };
        result.CreationResult!.PostActions[0].Args.Returns(arguments);
        ICreationPath output = Substitute.For<ICreationPath>();
        output.Path.Returns("Function.cs");
        result.CreationResult.PrimaryOutputs.Returns([output]);
        IFileChange2[] changes = [.. Enum.GetValues<ChangeKind>().Select(kind => FileChange(
            $"./template/{kind}.txt",
            kind == ChangeKind.Create ? "./Function.cs" : Path.Combine("src", $"{kind}.txt"),
            kind))];
        ((ICreationEffects2)result.CreationEffects!).FileChanges.Returns(changes);
        PostActionContext? captured = null;
        processor.ProcessAsync(Arg.Do<PostActionContext>(context => captured = context), Arg.Any<CancellationToken>()).Returns(true);

        await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), result, false, allowRunScripts: null, TestContext.Current.CancellationToken);
        captured.Should().NotBeNull();
        captured.Action.ActionId.Should().Be(_actionId);
        captured.Configuration[TemplateEngineEnvironment.DisableFileWatcherVariable].Should().Be("1");
        captured.TryGetHostParamDefault("WorkingDirectory", out string? workingDirectory).Should().BeTrue();
        workingDirectory.Should().Be(_root);
        captured.TryGetHostParamDefault(FuncTemplateEngineHostParameters.Stack, out string? stack).Should().BeTrue();
        stack.Should().Be("node");
        captured.TryGetHostParamDefault("missing-parameter", out _).Should().BeFalse();
        captured.Action.Args.Should().Contain("command", "restore");
        captured.Outputs.OutputDirectory.FullName.Should().Be(_root);
        captured.Action.Description.Should().Be("Restore dependencies");
        captured.Action.ManualInstructions.Should().Be("Complete this manually.");
        captured.Action.ContinueOnError.Should().BeTrue();
        captured.Outputs.PrimaryOutputs.Select(file => file.FullName).Should().Equal(Path.Combine(_root, "Function.cs"));
        TemplateFileChange[] expectedChanges =
        [
            new("./template/Create.txt", "Function.cs", TemplateFileChangeKind.Create),
            new("./template/Delete.txt", "src/Delete.txt", TemplateFileChangeKind.Delete),
            new("./template/Overwrite.txt", "src/Overwrite.txt", TemplateFileChangeKind.Overwrite),
            new("./template/Change.txt", "src/Change.txt", TemplateFileChangeKind.Change),
        ];
        captured.Outputs.FileChanges.Should().BeEquivalentTo(expectedChanges);
    }

    [Fact]
    public async Task ProcessPostActionsAsync_SourceFileChanges_MatchGeneratedTargets()
    {
        ServiceCollection services = Services();
        var processor = Processor();
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());
        var result = Result();
        ICreationEffects effects = Substitute.For<ICreationEffects, ICreationEffects2>();
        IFileChange2[] changes =
        [
            FileChange("./src/Template.csproj", "out/First.csproj", ChangeKind.Create),
            FileChange("./src/nested/Template.csproj", "out/Second.csproj", ChangeKind.Delete),
            FileChange("./other/Template.fsproj", "out/Third.fsproj", ChangeKind.Create),
        ];
        ((ICreationEffects2)effects).FileChanges.Returns(changes);
        result.CreationEffects.Returns(effects);
        PostActionContext? captured = null;
        processor.ProcessAsync(Arg.Do<PostActionContext>(context => captured = context), Arg.Any<CancellationToken>()).Returns(true);

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), result, false, allowRunScripts: null, TestContext.Current.CancellationToken);
        changes[0].SourceRelativePath.Returns("./changed");
        changes[0].TargetRelativePath.Returns("changed");

        status.Should().Be(PostActionExecutionStatus.Success);
        captured.Should().NotBeNull();
        captured.Outputs.FileChanges.Should().BeOfType<TemplateFileChangeList>();
        captured.Outputs.FileChanges.MatchSourcePattern("Template.csproj")
            .Should().Equal(captured.Outputs.FileChanges[0], captured.Outputs.FileChanges[1]);
        captured.Outputs.FileChanges.MatchSourcePattern("./src/*.csproj")
            .Select(change => change.TargetRelativePath).Should().Equal("out/First.csproj");
        captured.Outputs.FileChanges.MatchSourcePattern("./src/**/*.csproj")
            .Select(change => change.TargetRelativePath).Should().Equal("out/First.csproj", "out/Second.csproj");
        captured.Outputs.FileChanges.MatchSourcePattern("src/*.csproj").Should().BeEmpty();
        captured.Outputs.FileChanges.MatchSourcePattern("!*.csproj")
            .Single().Kind.Should().Be(TemplateFileChangeKind.Create);
        FluentActions.Invoking(() => captured.Outputs.FileChanges.MatchSourcePattern(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task ProcessPostActionsAsync_NullFileChanges_ProducesEmptySnapshotAndMatches()
    {
        ServiceCollection services = Services();
        var processor = Processor();
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());
        var result = Result();
        ICreationEffects effects = Substitute.For<ICreationEffects, ICreationEffects2>();
        ((ICreationEffects2)effects).FileChanges.Returns((IReadOnlyList<IFileChange2>)null!);
        result.CreationEffects.Returns(effects);
        PostActionContext? captured = null;
        processor.ProcessAsync(Arg.Do<PostActionContext>(context => captured = context), Arg.Any<CancellationToken>()).Returns(true);

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), result, false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Success);
        captured.Should().NotBeNull();
        captured.Outputs.FileChanges.Should().BeEmpty();
        captured.Outputs.FileChanges.Should().BeOfType<TemplateFileChangeList>();
        captured.Outputs.FileChanges.MatchSourcePattern("*.csproj").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessPostActionsAsync_WorkloadReports_WritesToInteraction()
    {
        ServiceCollection services = Services();
        var processor = Processor();
        processor.ProcessAsync(Arg.Any<PostActionContext>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            PostActionContext context = call.Arg<PostActionContext>();
            context.Reporter.ReportStatus("Workload status");
            context.Reporter.WriteLog("Workload error", FunctionsReportSeverity.Error);
            return Task.FromResult(false);
        });
        Register(services, processor);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());

        var status = await templater.ProcessPostActionsAsync(
            Template("node", "TypeScript"), Result(), false, allowRunScripts: null, TestContext.Current.CancellationToken);

        status.Should().Be(PostActionExecutionStatus.Failure);
        _interaction.Received(1).WriteHint("Workload status");
        _interaction.Received(1).WriteError("Workload error");
        _interaction.Received().WriteError("Post action failed.");
        _interaction.Received().WriteLine("Manual instructions: Complete this manually.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisterWorkloadsAsync_IsolatedWorkload_RegistersAndExecutesPublicContract(bool configureFails)
    {
        var paths = new WorkloadPathsOptions(Path.Combine(_root, "workloads"));
        var store = new WorkloadStore(paths);
        const string fixtureName = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default";
        string installDirectory = paths.GetInstallDirectory("Fixture.PostActions", "1.0.0");
        Directory.CreateDirectory(installDirectory);
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "tools", "any", fixtureName + ".dll"),
            Path.Combine(installDirectory, fixtureName + ".dll"));
        File.WriteAllText(Path.Combine(installDirectory, WorkloadMetadataReader.MetadataFileName), $$"""{ "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}", "kind": "workload", "entryPoint": { "assemblyPath": "{{fixtureName}}.dll", "type": "{{fixtureName}}.PostActionWorkload" } }""");
        File.WriteAllText(Path.Combine(installDirectory, "Fixture.PostActions.nuspec"), $"""<package><metadata><id>Fixture.PostActions</id><version>1.0.0</version><packageTypes><packageType name="{WorkloadPackageTypes.Workload}" version="1.0" /></packageTypes></metadata></package>""");

        await store.SaveWorkloadAsync(
            new WorkloadEntry
            {
                PackageId = "Fixture.PostActions",
                PackageVersion = "1.0.0",
                EntryPoint = new EntryPointSpec
                {
                    AssemblyPath = fixtureName + ".dll",
                    Type = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.PostActionWorkload" + (configureFails ? "+Failing" : ""),
                },
            },
            TestContext.Current.CancellationToken);
        ServiceCollection services = Services();
        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, _interaction, TestContext.Current.CancellationToken);
        await using var provider = services.BuildServiceProvider();
        using var templater = provider.GetRequiredService<ITemplaterFactory>().Create(Context());
        var result = Result();
        var registration = provider.GetServices<WorkloadTemplateComponentRegistration>().Single();
        result.CreationResult!.PostActions[0].ActionId.Returns(registration.Component.Id);
        result.CreationResult.PostActions[0].Args.Returns(new Dictionary<string, string>
        {
            ["fixture"] = "run",
            ["files"] = "*.csproj",
            ["expectedTarget"] = "generated/App.csproj",
        });
        ICreationEffects effects = Substitute.For<ICreationEffects, ICreationEffects2>();
        IFileChange2[] changes = [FileChange("./source/Template.csproj", "generated/App.csproj", ChangeKind.Create)];
        effects.FileChanges.Returns(changes);
        ((ICreationEffects2)effects).FileChanges.Returns(changes);
        result.CreationEffects.Returns(effects);

        try
        {
            var status = await templater.ProcessPostActionsAsync(
                Template("fixture", "Fixture"), result, false, allowRunScripts: null, TestContext.Current.CancellationToken);

            status.Should().Be(PostActionExecutionStatus.Success);
            registration.Component.Should().BeAssignableTo<RestorePostAction>();
            registration.Workload.LoadContext.Should().NotBeNull();
            System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(registration.Component.GetType().Assembly)
                .Should().BeSameAs(registration.Workload.LoadContext);
            registration.Component.GetType().Assembly.GetReferencedAssemblies()
                .Should().NotContain(assembly => assembly.Name!.StartsWith("Microsoft.TemplateEngine", StringComparison.Ordinal));
            provider.GetServices<IProjectStack>().Should().BeEmpty();
            if (configureFails)
            {
                _interaction.Received().WriteWarning(Arg.Is<string>(message => message.Contains("Fixture failure after registration.")));
            }
        }
        finally
        {
            registration.Workload.LoadContext.Unload();
        }
    }

    [Fact]
    public void Context_InvalidArguments_Throws()
    {
        var configuration = Substitute.For<IConfiguration>();
        PostAction action = new(_actionId, new Dictionary<string, string>());
        var fileChanges = Substitute.For<ITemplateFileChangeList>();
        var outputDirectory = new InMemoryFileSystem().GetDirectory(_root);
        PostActionOutputs outputs = new(outputDirectory, [], fileChanges);
        FluentActions.Invoking(() => new PostAction(_actionId, null!))
            .Should().Throw<ArgumentNullException>().WithParameterName("args");
        FluentActions.Invoking(() => new PostActionOutputs(null!, [], fileChanges))
            .Should().Throw<ArgumentNullException>().WithParameterName("outputDirectory");
        FluentActions.Invoking(() => new PostActionOutputs(outputDirectory, null!, fileChanges))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new PostActionOutputs(outputDirectory, [], null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new PostActionOutputs(outputDirectory, [null!], fileChanges))
            .Should().Throw<ArgumentNullException>().WithParameterName("primaryOutputs");
        FluentActions.Invoking(() => new PostActionContext(null!, outputs, configuration))
            .Should().Throw<ArgumentNullException>().WithParameterName("action");
        FluentActions.Invoking(() => new PostActionContext(action, null!, configuration))
            .Should().Throw<ArgumentNullException>().WithParameterName("outputs");
        FluentActions.Invoking(() => new PostActionContext(action, outputs, null!))
            .Should().Throw<ArgumentNullException>().WithParameterName("configuration");
        FluentActions.Invoking(() => new TemplateFileChange("", "file", TemplateFileChangeKind.Create))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new TemplateFileChange("file", "", TemplateFileChangeKind.Create))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new TemplateFileChange("file", "file", (TemplateFileChangeKind)100))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Context_WithoutReporter_AcceptsReports()
    {
        TemplateContext context = new PostActionContext(
            new PostAction(_actionId, new Dictionary<string, string>()),
            new PostActionOutputs(new InMemoryFileSystem().GetDirectory(_root), [], Substitute.For<ITemplateFileChangeList>()), Substitute.For<IConfiguration>());

        Action act = () =>
        {
            context.Reporter.ReportStatus("Restoring");
            context.Reporter.WriteLog("Restored");
            context.Reporter.WriteLog("Failed", FunctionsReportSeverity.Error);
        };

        act.Should().NotThrow();
    }

    [Fact]
    public void Context_WithoutHost_HasNoHostDefaults()
    {
        TemplateContext context = new PostActionContext(
            new PostAction(_actionId, new Dictionary<string, string>()),
            new PostActionOutputs(new InMemoryFileSystem().GetDirectory(_root), [], Substitute.For<ITemplateFileChangeList>()), Substitute.For<IConfiguration>());

        context.TryGetHostParamDefault("WorkingDirectory", out string? value).Should().BeFalse();
        value.Should().BeNull();
        FluentActions.Invoking(() => context.TryGetHostParamDefault(null!, out _))
            .Should().Throw<ArgumentNullException>().WithParameterName("name");
    }

    [Theory]
    [InlineData(null, "C#")]
    [InlineData("dotnet", null)]
    public void SelectionContext_InvalidTags_Throws(string? stack, string? language)
    {
        Action act = () => _ = new PostActionSelectionContext(stack!, language!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("", "C#")]
    [InlineData("dotnet", "")]
    [InlineData(" ", "C#")]
    [InlineData("dotnet", " ")]
    public void SelectionContext_EmptyTags_ArePreservedAsMissing(string stack, string language)
    {
        PostActionSelectionContext context = new(stack, language);

        context.Stack.Should().Be(stack.Trim());
        context.Language.Should().Be(language.Trim());
    }

    /// <summary>
    /// Verifies stack compatibility matching by stack ID, canonical language, and alias.
    /// </summary>
    /// <param name="stack">The selected template stack tag.</param>
    /// <param name="language">The selected template language tag.</param>
    /// <param name="expected">The expected compatibility.</param>
    [Theory]
    [InlineData("dotnet", "C#", true)]
    [InlineData(" DOTNET ", " csharp ", true)]
    [InlineData("dotnet", "VB", true)]
    [InlineData("dotnet-isolated", "C#", false)]
    [InlineData("dotnet", "Python", false)]
    [InlineData("dotnet", "Visual Basic", false)]
    [InlineData("", "C#", false)]
    [InlineData("dotnet", "", false)]
    public void SelectionContext_IsCompatibleWith_MatchesStackAndLanguage(string stack, string language, bool expected)
    {
        IProjectStack projectStack = Substitute.For<IProjectStack>();
        projectStack.Descriptor.Returns(new StackDescriptor("dotnet", "dotnet-isolated", ".NET"));
        projectStack.SupportedLanguages.Returns([new LanguageDescriptor("csharp", "C#", "c#"), new LanguageDescriptor("vb", "Visual Basic")]);

        new PostActionSelectionContext(stack, language).IsCompatibleWith(projectStack).Should().Be(expected);
    }

    /// <summary>
    /// Verifies that compatibility checks reject a null stack.
    /// </summary>
    [Fact]
    public void SelectionContext_IsCompatibleWith_NullStack_Throws()
    {
        Action act = () => new PostActionSelectionContext("dotnet", "C#").IsCompatibleWith(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    private ServiceCollection Services()
    {
        ServiceCollection services = new();
        services.AddSingleton(_interaction);
        services.AddSingleton(Substitute.For<IWorkloadTemplateSource>());
        services.AddSingleton<Cli.IO.IFileSystem, Cli.IO.SystemFileSystem>();
        services.AddSingleton(new CliConfigurationPathsOptions(_root));
        services.AddTemplating();
        return services;
    }

    private TemplateEngineContext Context() => new(WorkingDirectory.FromExplicit(_root));

    private static IPostActionProcessor Processor(string stack = "node", string language = "TypeScript")
    {
        var processor = Substitute.For<IPostActionProcessor>();
        processor.Id.Returns(_actionId);
        processor.CanProcess(Arg.Any<PostActionSelectionContext>()).Returns(call =>
        {
            var context = call.Arg<PostActionSelectionContext>();
            return (string.Equals(context.Stack, stack, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(context.Stack, stack + "-alias", StringComparison.OrdinalIgnoreCase))
                && (string.Equals(context.Language, language, StringComparison.OrdinalIgnoreCase)
                    || (language == "TypeScript" && string.Equals(context.Language, "ts", StringComparison.OrdinalIgnoreCase)));
        });
        processor.ProcessAsync(Arg.Any<PostActionContext>(), Arg.Any<CancellationToken>()).Returns(true);
        return processor;
    }

    private static void Register(IServiceCollection services, IPostActionProcessor processor, string? packageId = null)
    {
        var builder = new DefaultFunctionsCliBuilder(services, TestWorkloads.CreateInfo(packageId ?? "Workload." + Guid.NewGuid()));
        builder.AddTemplateComponent(processor);
    }

    private static ITemplateInfo Template(string? stack, string? language)
    {
        var template = Substitute.For<ITemplateInfo>();
        Dictionary<string, string> tags = [];
        if (stack is not null)
        {
            tags["stack"] = stack;
        }

        if (language is not null)
        {
            tags["language"] = language;
        }

        template.TagsCollection.Returns(tags);
        return template;
    }

    private static IFileChange2 FileChange(string source, string target, ChangeKind kind)
    {
        IFileChange2 change = Substitute.For<IFileChange2>();
        change.SourceRelativePath.Returns(source);
        change.TargetRelativePath.Returns(target);
        change.ChangeKind.Returns(kind);
        return change;
    }

    private ITemplateCreationResult Result(bool continueOnError = false)
    {
        var action = Substitute.For<IPostAction>();
        action.ActionId.Returns(_actionId);
        action.Description.Returns("Restore dependencies");
        action.ManualInstructions.Returns("Complete this manually.");
        action.ContinueOnError.Returns(continueOnError);
        action.Args.Returns(new Dictionary<string, string>());
        var creation = Substitute.For<ICreationResult>();
        creation.PostActions.Returns([action]);
        var effects = Substitute.For<ICreationEffects, ICreationEffects2>();
        effects.CreationResult.Returns(creation);
        var result = Substitute.For<ITemplateCreationResult>();
        result.CreationEffects.Returns(effects);
        result.CreationResult.Returns(creation);
        result.OutputBaseDirectory.Returns(_root);
        return result;
    }
}
