// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Start.Azurite;
using Azure.Functions.Cli.Commands.Start.Azurite.Launching;
using Azure.Functions.Cli.Commands.Start.Azurite.Orchestration;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Commands.Start.Initialization.Rendering;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.Dashboard;
using Azure.Functions.Cli.Hosting.Dashboard.Demo;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Hosting.Events;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NuGet.Versioning;
using Spectre.Console;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Commands;

public class StartInitializationTests : IDisposable
{
    private readonly string _tempDir;

    public StartInitializationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-start-init-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DemoRunner_SimulatesHostInstallAndSkipsBundle_ForDotNet()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        FunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "dotnet-isolated",
            stackDisplayName: ".NET",
            supportsExtensionBundles: false);
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));

        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(projectResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        result.RunInfo.StackName.Should().Be(".NET");
        result.HostVersion.Should().Be("4.834.0");
        result.BundleRequired.Should().BeFalse();
        result.EventStream.Should().BeOfType<DemoEventSource>();
        renderer.Events.Any(static ev =>
            ev is StartInitializationStepStartedEvent
            {
                Step:
                {
                    Id: InstallHostWorkloadInitializationStep.StepId,
                    DisplayKind: StartInitializationDisplayKind.Progress,
                },
            }).Should().BeTrue();
        renderer.Events.Any(static ev =>
            ev is StartInitializationProgressEvent
            {
                StepId: InstallHostWorkloadInitializationStep.StepId,
                Percent: 100,
            }).Should().BeTrue();
    }

    [Fact]
    public async Task DemoRunner_HostValidationAddsInstallStepBeforeStackResolution()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        FunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(_tempDir));
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));
        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(projectResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        await runner.RunAsync(context, renderer, CancellationToken.None);

        int validationCompletedIndex = FindCompletedStepIndex(renderer.Events, ValidateHostWorkloadInitializationStep.StepId);
        int installStartedIndex = FindStartedStepIndex(renderer.Events, InstallHostWorkloadInitializationStep.StepId);
        int stackStartedIndex = FindStartedStepIndex(renderer.Events, ResolveFunctionsProjectInitializationStep.StepId);

        (validationCompletedIndex >= 0).Should().BeTrue();
        (installStartedIndex > validationCompletedIndex).Should().BeTrue();
        (stackStartedIndex > installStartedIndex).Should().BeTrue();
    }

    [Fact]
    public async Task DemoRunner_PreparesProjectHostRunBeforeStartingHost()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(_tempDir));
        IDirectory startupDirectory = new SystemFileSystem().GetDirectory(Path.Combine(_tempDir, "bin"));
        project.PrepareAction = context => context.StartupDirectory = startupDirectory;
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));
        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(projectResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        int prepareStartedIndex = FindStartedStepIndex(renderer.Events, PrepareProjectHostRunInitializationStep.StepId);
        int startHostStartedIndex = FindStartedStepIndex(renderer.Events, StartHostInitializationStep.StepId);

        (prepareStartedIndex >= 0).Should().BeTrue();
        (startHostStartedIndex > prepareStartedIndex).Should().BeTrue();
        result.Project.Should().BeSameAs(project);
        project.PreparedContexts.Single().Should().BeSameAs(result.HostRunContext);
        result.HostRunContext.StartupDirectory.FullName.Should().Be(startupDirectory.FullName);
        result.HostRunContext.Worker.Should().BeSameAs(result.Worker);
        result.HostRunContext.EnvironmentVariables[FunctionsProjectHostRunContext.WorkerRuntimeEnvironmentVariable].Should().Be("dotnet-isolated");
    }

    [Fact]
    public async Task DemoRunner_PopulatesEnvironmentVariablesForHostRun()
    {
        File.WriteAllText(
            Path.Combine(_tempDir, "local.settings.json"),
            """{ "Values": { "FROM_LOCAL": "yes", "FUNCTIONS_WORKER_RUNTIME": "stale" } }""");

        string workerDir = Path.Combine(_tempDir, "workers", "node");
        Directory.CreateDirectory(workerDir);
        string workerConfigPath = Path.Combine(workerDir, "worker.config.json");

        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "node",
            stackDisplayName: "Node.js");
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found package.json"));

        IFunctionsWorkerResolver workerResolver = Substitute.For<IFunctionsWorkerResolver>();
        workerResolver.ResolveWorkerAsync(Arg.Any<FunctionsWorkerId>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                FunctionsWorkerId id = callInfo.ArgAt<FunctionsWorkerId>(0);
                IFunctionsWorker worker = new TestFunctionsWorker(id, id.Value, workerConfigPath, "1.0.0");
                return FunctionsWorkerResolutionResults.Resolved(worker);
            });
        IFunctionsWorkerResolverFactory workerResolverFactory = CreateWorkerResolverFactory(workerResolver);

        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(projectResolver, workerResolverFactory: workerResolverFactory);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 1,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        IDictionary<string, string> env = result.HostRunContext.EnvironmentVariables;
        env["FROM_LOCAL"].Should().Be("yes");
        env["FUNCTIONS_WORKER_RUNTIME"].Should().Be("node");
        env["languageWorkers__node__workerDirectory"].Should().Be(workerDir);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Runner_RealMode_StartsHostProcessRunnerWithPreparedContext(bool filterSupplied)
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(_tempDir));
        IDirectory startupDirectory = new SystemFileSystem().GetDirectory(Path.Combine(_tempDir, "bin"));
        project.PrepareAction = context =>
        {
            context.StartupDirectory = startupDirectory;
            context.EnvironmentVariables["CUSTOM_ENV"] = "custom";
        };
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));
        ContentWorkloadInfo hostWorkload = CreateHostWorkload("4.1000.0");
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(new HostWorkloadResolution.Installed(
                hostWorkload,
                NuGetVersion.Parse("4.1000.0"),
                ExplicitlyRequested: false));
        IHostProcessRunner hostProcessRunner = Substitute.For<IHostProcessRunner>();
        var eventStream = new InMemoryHostEventStream();
        eventStream.Complete();
        hostProcessRunner.StartAsync(Arg.Any<HostProcessStartContext>(), Arg.Any<CancellationToken>())
            .Returns(eventStream);
        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(projectResolver, hostWorkloadResolver: hostWorkloadResolver, hostProcessRunner: hostProcessRunner);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true,
            demoMode: false);
        context = context with { Options = context.Options with { Functions = filterSupplied ? ["HttpFn", "TimerFn"] : [] } };

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        result.EventStream.Should().BeSameAs(eventStream);
        await hostProcessRunner.Received(1).StartAsync(
            Arg.Is<HostProcessStartContext>(startContext =>
                ReferenceEquals(startContext.HostWorkload, hostWorkload)
                && ReferenceEquals(startContext.HostRunContext, result.HostRunContext)
                && startContext.HostRunContext.StartupDirectory.FullName == startupDirectory.FullName
                && startContext.HostRunContext.EnvironmentVariables["CUSTOM_ENV"] == "custom"
                && !startContext.Options.DemoMode
                && (filterSupplied
                    ? startContext.CliConfiguration.Count == 2
                        && startContext.CliConfiguration["AzureFunctionsCli:Functions:0"] == "HttpFn"
                        && startContext.CliConfiguration["AzureFunctionsCli:Functions:1"] == "TimerFn"
                    : startContext.CliConfiguration.Count == 0)),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Runner_StartupEndsAfterAzuriteStarted_StopsManagedAzurite(bool cancelled)
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(CreateProject(WorkingDirectory.FromExplicit(_tempDir)), "found .csproj"));
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(new HostWorkloadResolution.Installed(CreateHostWorkload("4.1000.0"), NuGetVersion.Parse("4.1000.0"), ExplicitlyRequested: false));
        IAzuriteProcess azurite = Substitute.For<IAzuriteProcess>();
        IManagedAzuriteOrchestrator orchestrator = Substitute.For<IManagedAzuriteOrchestrator>();
        var endpoint = new Uri("http://127.0.0.1:10000/devstoreaccount1");
        orchestrator.EnsureReadyAsync(Arg.Any<ManagedAzuriteRequest>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new ManagedAzuriteResult.Started(
                azurite, AzuriteLaunchMode.Native, new AzuriteEndpointTuple(endpoint, endpoint, endpoint, "devstoreaccount1"),
                new AzuriteManagedPaths("azurite-data", "azurite.log")));
        Exception hostFailure = cancelled ? new OperationCanceledException() : new GracefulException("Port 7071 is unavailable.");
        IHostProcessRunner hostProcessRunner = Substitute.For<IHostProcessRunner>();
        hostProcessRunner.StartAsync(Arg.Any<HostProcessStartContext>(), Arg.Any<CancellationToken>())
            .Returns<Task<IHostEventStream>>(_ => throw hostFailure);
        var runner = CreateRunner(projectResolver, hostWorkloadResolver: hostWorkloadResolver, hostProcessRunner: hostProcessRunner,
            azuriteOrchestrator: orchestrator);
        StartInitializationContext context = CreateContext(WorkingDirectory.FromExplicit(_tempDir), "5.0.0-test", 1, 0.001, true, demoMode: false);

        Func<Task> act = () => runner.RunAsync(context, new RecordingStartInitializationRenderer(), CancellationToken.None);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(hostFailure);
        await azurite.Received(1).StopAsync(Arg.Any<CancellationToken>());
        await azurite.Received(1).DisposeAsync();
    }

    [Theory]
    [InlineData("AzureWebJobsStorage__accountName", false, true)]
    [InlineData("AzureWebJobsStorage__accountName", true, true)]
    [InlineData("AzureWebJobsStorage__customOption", false, true)]
    [InlineData("AzureWebJobsStorage__customOption", true, true)]
    [InlineData("azurewebjobsstorage__blobServiceUri", false, true)]
    [InlineData("AzureWebJobsStorageExtra__accountName", false, false)]
    [InlineData("AzureWebJobsStorageExtra__accountName", true, false)]
    [InlineData("AzureWebJobsStorage", true, false)]
    public async Task EnsureAzurite_DetectsStorageIdentitySettingPrefix(string settingName, bool fromProcess, bool expected)
    {
        var workingDirectory = WorkingDirectory.FromExplicit(_tempDir);
        FunctionsProjectHostRunContext hostRunContext = CreateHostRunContext(workingDirectory);
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        environment.GetNames().Returns(fromProcess ? [settingName] : []);
        if (!fromProcess)
        {
            hostRunContext.EnvironmentVariables[settingName] = string.Empty;
        }

        IManagedAzuriteOrchestrator orchestrator = Substitute.For<IManagedAzuriteOrchestrator>();
        orchestrator.EnsureReadyAsync(Arg.Any<ManagedAzuriteRequest>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new ManagedAzuriteResult.Disabled("Skipped."));
        var step = new EnsureAzuriteInitializationStep(orchestrator, environment);
        var state = new StartInitializationState
        {
            Project = CreateProject(workingDirectory),
            HostRunContext = hostRunContext,
        };
        var context = new StartInitializationStepContext(
            CreateContext(workingDirectory, "5.0.0-test", 1, 0.001, true),
            state, step, new RecordingStartInitializationRenderer(), TimeProvider.System);

        await step.ExecuteAsync(context, TestContext.Current.CancellationToken);

        await orchestrator.Received(1).EnsureReadyAsync(
            Arg.Is<ManagedAzuriteRequest>(request => request.HasIdentityBasedStorageSettings == expected),
            Arg.Any<IProgress<string>?>(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Runner_HostContentRootOverride_BypassesResolutionAndInstall()
    {
        string contentRoot = CreateLocalHostContentRoot();
        using var environment = new EnvironmentVariableScope(
            ValidateHostWorkloadInitializationStep.HostContentRootEnvironmentVariable,
            contentRoot);
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(_tempDir));
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<HostWorkloadResolution>(
                new InvalidOperationException("Host workload resolution should be bypassed.")));
        IWorkloadInstaller workloadInstaller = Substitute.For<IWorkloadInstaller>();
        workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(
                new InvalidOperationException("Host workload installation should be bypassed.")));
        HostProcessStartContext? capturedStartContext = null;
        IHostProcessRunner hostProcessRunner = Substitute.For<IHostProcessRunner>();
        var eventStream = new InMemoryHostEventStream();
        eventStream.Complete();
        hostProcessRunner.StartAsync(Arg.Do<HostProcessStartContext>(value => capturedStartContext = value), Arg.Any<CancellationToken>())
            .Returns(eventStream);
        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(
            projectResolver,
            hostWorkloadResolver: hostWorkloadResolver,
            workloadInstaller: workloadInstaller,
            hostProcessRunner: hostProcessRunner);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true,
            demoMode: false);

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        result.HostVersion.Should().Be("local-dev");
        result.EventStream.Should().BeSameAs(eventStream);
        capturedStartContext.Should().NotBeNull();
        HostProcessStartContext startContext = capturedStartContext!;
        startContext.HostWorkload.ContentRoot.Should().Be(contentRoot);
        startContext.HostWorkload.PackageId.Should().Be("Azure.Functions.Cli.Workloads.Host.local");
        startContext.HostWorkload.Aliases.Should().Contain("host");
        FindStartedStepIndex(renderer.Events, InstallHostWorkloadInitializationStep.StepId).Should().Be(-1);
    }

    [Fact]
    public async Task Runner_HostContentRootOverride_RejectsMissingExecutable()
    {
        string contentRoot = Path.Combine(_tempDir, "invalid-host-content");
        Directory.CreateDirectory(contentRoot);
        using var environment = new EnvironmentVariableScope(
            ValidateHostWorkloadInitializationStep.HostContentRootEnvironmentVariable,
            contentRoot);
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        var runner = CreateRunner(projectResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true,
            demoMode: false);
        var renderer = new RecordingStartInitializationRenderer();

        GracefulException ex = (await FluentActions.Awaiting(() => runner.RunAsync(context, renderer, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain(ValidateHostWorkloadInitializationStep.HostContentRootEnvironmentVariable);
        ex.Message.Should().Contain("host executable was not found");
        renderer.Events.Any(ev => ev is StartInitializationStepFailedEvent failed
            && failed.StepId == ValidateHostWorkloadInitializationStep.StepId
            && failed.Message is not null
            && failed.Message.Contains("host executable was not found", StringComparison.Ordinal)).Should().BeTrue();
    }

    [Fact]
    public async Task DemoRunner_ResolvedProfileFlowsToHostProjectAndRunInfo()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "node",
            stackDisplayName: "Node.js",
            supportsExtensionBundles: false);
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found package.json"));
        var hostRange = VersionRange.Parse("[1.8.1, 4.1048.200)");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            ["node"] = VersionRange.Parse("[3.13.0]"),
        };
        var profileSource = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        var profile = new ResolvedProfile(
            "flex",
            profileSource,
            Sku: "flex",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            hostRange,
            workerRanges,
            ExtensionBundleVersionRange: VersionRange.Parse("[3.0.0, 5.0.0)"),
            SupportedRuntimes: ["node"],
            Notes: null);
        var profileResolution = new ProfileResolution.Resolved(profile, []);
        ContentWorkloadInfo hostWorkload = CreateHostWorkload("4.1000.0");
        HostWorkloadResolution hostResolution = new HostWorkloadResolution.Installed(
            hostWorkload,
            NuGetVersion.Parse("4.1000.0"),
            ExplicitlyRequested: false);
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(hostResolution);
        var renderer = new RecordingStartInitializationRenderer();
        IFunctionsWorkerResolverFactory workerResolverFactory = CreateWorkerResolverFactory();
        var runner = CreateRunner(projectResolver, profileResolution, hostWorkloadResolver, workerResolverFactory: workerResolverFactory);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(context, renderer, CancellationToken.None);

        result.RunInfo.ProfileName.Should().Be("flex");
        result.HostVersion.Should().Be("4.1000.0");
        await hostWorkloadResolver.Received(1).ResolveAsync(
            Arg.Is<HostWorkloadResolutionContext>(hostContext =>
                ReferenceEquals(hostContext.ProfileHostVersionRange, hostRange)),
            Arg.Any<CancellationToken>());
        await projectResolver.Received(1).ResolveProjectAsync(
            Arg.Is<ProjectResolutionContext>(projectContext =>
                projectContext.WorkingDirectory.Info.FullName == _tempDir),
            Arg.Any<CancellationToken>());
        workerResolverFactory.Received(1).Create(
            Arg.Is<IReadOnlyDictionary<string, VersionRange>>(ranges =>
                HasWorkerRange(ranges, workerRanges["node"])));
    }

    [Fact]
    public async Task DemoRunner_ProfiledMissingWorkerUsesInstalledWorkerWithoutRetryingResolver()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "node",
            stackDisplayName: "Node.js");
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found package.json"));
        var workerId = new FunctionsWorkerId("node");
        FunctionsWorkerResolutionFailure failure = CreateNotInstalledWorkerFailure("node");
        IFunctionsWorkerResolver workerResolver = Substitute.For<IFunctionsWorkerResolver>();
        workerResolver.ResolveWorkerAsync(workerId, Arg.Any<CancellationToken>())
            .Returns(FunctionsWorkerResolutionResults.NotResolved(failure));
        IFunctionsWorkerResolverFactory workerResolverFactory = CreateWorkerResolverFactory(workerResolver);
        var workerRange = VersionRange.Parse("[3.13.0]");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            ["node"] = workerRange,
        };
        IFunctionsWorker installedWorker = CreateWorker("node", "node", "3.13.0");
        IFunctionsWorkerInstaller workerInstaller = Substitute.For<IFunctionsWorkerInstaller>();
        WorkloadInstallResult workloadInstallResult = new(CreateWorkerEntry(FunctionsWorkerWorkloadPackages.GetPackageId(workerId), "3.13.0"), AlreadyInstalled: false);
        workerInstaller.InstallAsync(workerId, Arg.Is<IReadOnlyDictionary<string, VersionRange>>(ranges => HasWorkerRange(ranges, workerRange)), Arg.Any<CancellationToken>())
            .Returns(new FunctionsWorkerInstallResult(installedWorker, workloadInstallResult));
        var renderer = new RecordingStartInitializationRenderer();
        var runner = CreateRunner(
            projectResolver,
            CreateResolvedProfile(workerRanges),
            CreateInstalledHostWorkloadResolver(),
            workerInstaller: workerInstaller,
            workerResolverFactory: workerResolverFactory,
            hostProcessRunner: CreateSuccessfulHostProcessRunner());
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(
            context,
            renderer,
            CancellationToken.None);

        result.Worker.WorkerRuntime.Should().Be("node");
        result.Worker.Version.Should().Be("3.13.0");
        result.Worker.Should().BeSameAs(installedWorker);
        await workerResolver.Received(1).ResolveWorkerAsync(workerId, Arg.Any<CancellationToken>());
        await workerInstaller.Received(1)
            .InstallAsync(workerId, Arg.Is<IReadOnlyDictionary<string, VersionRange>>(ranges => HasWorkerRange(ranges, workerRange)), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("native")]
    [InlineData("go")]
    public async Task DemoRunner_ProfiledMissingGoWorker_AllowsStackOrRuntimeBeforeInstall(string supportedRuntime)
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "go",
            stackDisplayName: "Go",
            workerReference: FunctionsWorkerReference.FromWorkload("go", workerRuntime: "native"));
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found go.mod"));
        var workerId = new FunctionsWorkerId("go");
        FunctionsWorkerResolutionFailure failure = CreateNotInstalledWorkerFailure("go");
        IFunctionsWorkerResolver workerResolver = Substitute.For<IFunctionsWorkerResolver>();
        workerResolver.ResolveWorkerAsync(workerId, Arg.Any<CancellationToken>())
            .Returns(FunctionsWorkerResolutionResults.NotResolved(failure));
        IFunctionsWorkerResolverFactory workerResolverFactory = CreateWorkerResolverFactory(workerResolver);
        var workerRange = VersionRange.Parse("[1.0.0]");
        Dictionary<string, VersionRange> workerRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            ["go"] = workerRange,
        };
        IFunctionsWorker installedWorker = CreateWorker("go", "go");
        IFunctionsWorkerInstaller workerInstaller = Substitute.For<IFunctionsWorkerInstaller>();
        WorkloadInstallResult workloadInstallResult = new(CreateWorkerEntry(FunctionsWorkerWorkloadPackages.GetPackageId(workerId), "1.0.0"), AlreadyInstalled: false);
        workerInstaller.InstallAsync(workerId, Arg.Any<IReadOnlyDictionary<string, VersionRange>>(), Arg.Any<CancellationToken>())
            .Returns(new FunctionsWorkerInstallResult(installedWorker, workloadInstallResult));
        var runner = CreateRunner(
            projectResolver,
            CreateResolvedProfile(workerRanges, [supportedRuntime]),
            CreateInstalledHostWorkloadResolver(),
            workerInstaller: workerInstaller,
            workerResolverFactory: workerResolverFactory,
            hostProcessRunner: CreateSuccessfulHostProcessRunner());
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        StartInitializationResult result = await runner.RunAsync(
            context,
            new RecordingStartInitializationRenderer(),
            CancellationToken.None);

        result.Worker.WorkerRuntime.Should().Be("native");
        result.Worker.Id.Should().Be(installedWorker.Id);
        result.Worker.WorkerConfigPath.Should().Be(installedWorker.WorkerConfigPath);
        result.Worker.Version.Should().Be(installedWorker.Version);
        result.HostRunContext.Worker.Should().BeSameAs(result.Worker);
        await workerInstaller.Received(1)
            .InstallAsync(workerId, Arg.Any<IReadOnlyDictionary<string, VersionRange>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DemoRunner_ProfileRejectsUnsupportedDetectedRuntime()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "node",
            stackDisplayName: "Node.js");
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found package.json"));
        var profileSource = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        Dictionary<string, VersionRange> workerRanges = [with(StringComparer.OrdinalIgnoreCase)];
        var profile = new ResolvedProfile(
            "flex",
            profileSource,
            Sku: "flex",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            VersionRange.Parse("[1.8.1, 4.1048.200)"),
            workerRanges,
            ExtensionBundleVersionRange: null,
            SupportedRuntimes: ["python"],
            Notes: null);
        HostWorkloadResolution hostResolution = new HostWorkloadResolution.Installed(
            CreateHostWorkload("4.1000.0"),
            NuGetVersion.Parse("4.1000.0"),
            ExplicitlyRequested: false);
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(hostResolution);
        var runner = CreateRunner(projectResolver, new ProfileResolution.Resolved(profile, []), hostWorkloadResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        GracefulException ex = (await FluentActions.Awaiting(() => runner.RunAsync(context, new RecordingStartInitializationRenderer(), CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("does not support the 'Node.js' stack");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DemoRunner_ProfileRejectsUnsupportedStack_BeforeWorkerResolutionAndInstall(bool invalidInstallation)
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "python",
            stackDisplayName: "Python");
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found requirements.txt"));
        var profileSource = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        Dictionary<string, VersionRange> workerRanges = [with(StringComparer.OrdinalIgnoreCase)];
        var profile = new ResolvedProfile(
            "windows-consumption",
            profileSource,
            Sku: "windows-consumption",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            VersionRange.Parse("[1.8.1, 4.1048.200)"),
            workerRanges,
            ExtensionBundleVersionRange: null,
            SupportedRuntimes: ["node", "java", "powershell", "dotnet-isolated", "custom"],
            Notes: null);
        HostWorkloadResolution hostResolution = new HostWorkloadResolution.Installed(
            CreateHostWorkload("4.1000.0"),
            NuGetVersion.Parse("4.1000.0"),
            ExplicitlyRequested: false);
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(hostResolution);
        var workerId = new FunctionsWorkerId("python");
        FunctionsWorkerResolutionFailure failure = invalidInstallation
            ? FunctionsWorkerResolutionFailures.InvalidInstallation(
                workerId, FunctionsWorkerWorkloadPackages.GetPackageId(workerId), "4.43.0", "worker.config.json", "Missing worker configuration.")
            : CreateNotInstalledWorkerFailure("python");
        IFunctionsWorkerResolver workerResolver = Substitute.For<IFunctionsWorkerResolver>();
        workerResolver.ResolveWorkerAsync(workerId, Arg.Any<CancellationToken>())
            .Returns(FunctionsWorkerResolutionResults.NotResolved(failure));
        IFunctionsWorkerInstaller workerInstaller = Substitute.For<IFunctionsWorkerInstaller>();
        var runner = CreateRunner(
            projectResolver,
            new ProfileResolution.Resolved(profile, []),
            hostWorkloadResolver,
            workerResolverFactory: CreateWorkerResolverFactory(workerResolver),
            workerInstaller: workerInstaller);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        GracefulException ex = (await FluentActions.Awaiting(() => runner.RunAsync(context, new RecordingStartInitializationRenderer(), CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("does not support the 'Python' stack");
        ex.Message.Should().Contain("node, java, powershell, dotnet-isolated, custom");
        await workerResolver.DidNotReceive().ResolveWorkerAsync(workerId, Arg.Any<CancellationToken>());
        await workerInstaller.DidNotReceive().InstallAsync(
            Arg.Any<FunctionsWorkerId>(),
            Arg.Any<IReadOnlyDictionary<string, VersionRange>>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DemoRunner_ProfileAllowsStackWhenWorkerRuntimeMatches()
    {
        // DotNet has StackName "dotnet" but WorkerRuntime "dotnet-isolated".
        // The profile lists "dotnet-isolated" so it should pass validation via WorkerRuntime match.
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        TestFunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(_tempDir),
            stackName: "dotnet",
            stackDisplayName: ".NET",
            workerReference: FunctionsWorkerReference.FromWorkerInfo("dotnet", "dotnet-isolated", _tempDir));
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(project, "found .csproj"));
        var profileSource = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        Dictionary<string, VersionRange> workerRanges = [with(StringComparer.OrdinalIgnoreCase)];
        var profile = new ResolvedProfile(
            "flex",
            profileSource,
            Sku: "flex",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            VersionRange.Parse("[1.8.1, 4.1048.200)"),
            workerRanges,
            ExtensionBundleVersionRange: null,
            SupportedRuntimes: ["dotnet-isolated", "node", "python"],
            Notes: null);
        HostWorkloadResolution hostResolution = new HostWorkloadResolution.Installed(
            CreateHostWorkload("4.1000.0"),
            NuGetVersion.Parse("4.1000.0"),
            ExplicitlyRequested: false);
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(hostResolution);
        var runner = CreateRunner(projectResolver, new ProfileResolution.Resolved(profile, []), hostWorkloadResolver);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        // Should NOT throw - "dotnet" StackName doesn't match but "dotnet-isolated" WorkerRuntime does
        Func<Task> act = () => runner.RunAsync(context, new RecordingStartInitializationRenderer(), CancellationToken.None);
        await act.Should().NotThrowAsync<GracefulException>();
    }

    [Fact]
    public async Task DemoRunner_WorkerProjectCreationFailure_ThrowsWithoutInstallingWorker()
    {
        IFunctionsProjectResolver projectResolver = Substitute.For<IFunctionsProjectResolver>();
        FunctionsWorkerResolutionFailure workerFailure = CreateNotInstalledWorkerFailure("node");
        projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(CreateWorkerNotResolvedResult(workerFailure));
        IWorkloadInstaller workloadInstaller = CreateSuccessfulInstaller();
        var runner = CreateRunner(
            projectResolver,
            hostWorkloadResolver: CreateInstalledHostWorkloadResolver(),
            workloadInstaller: workloadInstaller);
        StartInitializationContext context = CreateContext(
            WorkingDirectory.FromExplicit(_tempDir),
            cliVersion: "5.0.0-test",
            demoFunctionCount: 12,
            demoSpeedMultiplier: 0.001,
            demoAutoExit: true);

        GracefulException ex = (await FluentActions.Awaiting(() => runner.RunAsync(context, new RecordingStartInitializationRenderer(), CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain(workerFailure.Message);
        await projectResolver.Received(1).ResolveProjectAsync(
            Arg.Any<ProjectResolutionContext>(),
            Arg.Any<CancellationToken>());
        await workloadInstaller.DidNotReceive().InstallFromCatalogAsync(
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
    public async Task JsonRenderer_EmitsInitializationRecords()
    {
        using var stream = new MemoryStream();
        var renderer = new JsonStartInitializationRenderer(stream, ownsStream: false);
        const string customStepId = "custom_step";
        var startedEvent = new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none");
        var progressEvent = new StartInitializationProgressEvent(DateTimeOffset.UnixEpoch, customStepId, 50, "Downloading");

        await renderer.OnEventAsync(startedEvent, CancellationToken.None);
        await renderer.OnEventAsync(progressEvent, CancellationToken.None);
        await renderer.DisposeAsync();

        string[] lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        lines.Length.Should().Be(2);
        using var started = JsonDocument.Parse(lines[0]);
        started.RootElement.GetProperty("kind").GetString().Should().Be("start_initialization_started");
        started.RootElement.GetProperty("profile").GetString().Should().Be("none");
        using var progress = JsonDocument.Parse(lines[1]);
        progress.RootElement.GetProperty("kind").GetString().Should().Be("start_initialization_progress");
        progress.RootElement.GetProperty("step").GetString().Should().Be(customStepId);
        progress.RootElement.GetProperty("percent").GetDouble().Should().Be(50);
    }

    [Fact]
    public async Task JsonRenderer_EmitsInitializationLogAndFailureRecords()
    {
        using var stream = new MemoryStream();
        var renderer = new JsonStartInitializationRenderer(stream, ownsStream: false);
        var logEvent = new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", "npm output", FunctionsReportSeverity.Warning);
        var failedEvent = new StartInitializationStepFailedEvent(DateTimeOffset.UnixEpoch, "prepare", "build failed");

        await renderer.OnEventAsync(logEvent, CancellationToken.None);
        await renderer.OnEventAsync(failedEvent, CancellationToken.None);
        await renderer.DisposeAsync();

        string[] lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        lines.Length.Should().Be(2);
        using var log = JsonDocument.Parse(lines[0]);
        log.RootElement.GetProperty("kind").GetString().Should().Be("start_initialization_log");
        log.RootElement.GetProperty("step").GetString().Should().Be("prepare");
        log.RootElement.GetProperty("line").GetString().Should().Be("npm output");
        log.RootElement.GetProperty("severity").GetString().Should().Be("warning");
        using var failed = JsonDocument.Parse(lines[1]);
        failed.RootElement.GetProperty("kind").GetString().Should().Be("start_initialization_step_failed");
        failed.RootElement.GetProperty("message").GetString().Should().Be("build failed");
    }

    [Fact]
    public async Task PlainRenderer_MarksWarningsAndPreservesInfoOutput()
    {
        var interaction = new TestInteractionService();
        var renderer = new PlainStartInitializationRenderer(interaction);
        var info = new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", "npm output", FunctionsReportSeverity.Info);
        var warning = new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", "using fallback", FunctionsReportSeverity.Warning);

        await renderer.OnEventAsync(info, CancellationToken.None);
        await renderer.OnEventAsync(warning, CancellationToken.None);

        interaction.Lines.Should().Equal(
            "[init] prepare  npm output",
            "[init] prepare  [warn] using fallback");
    }

    [Fact]
    public async Task JsonRenderer_EmitsProfileDetailsOnCompletion()
    {
        using var stream = new MemoryStream();
        var renderer = new JsonStartInitializationRenderer(stream, ownsStream: false);
        Dictionary<string, string> workerVersionRanges = new(StringComparer.OrdinalIgnoreCase)
        {
            ["node"] = "[3.13.0]",
        };
        var diagnostic = new StartInitializationProfileDiagnostic("warning", "Profile warning");
        var profile = new StartInitializationProfileInfo(
            "flex",
            "builtin",
            "bundled",
            "[1.8.1, 4.1048.200)",
            workerVersionRanges,
            "[3.0.0, 5.0.0)",
            ["node"],
            [diagnostic]);
        var runInfo = new DashboardRunInfo(CliVersion: "5.0.0-test", ProfileName: "flex", StackName: "Node.js");
        var eventStream = new InMemoryHostEventStream();
        FunctionsProject project = CreateProject(
            WorkingDirectory.FromExplicit(Environment.CurrentDirectory),
            stackName: "node",
            stackDisplayName: "Node.js");
        FunctionsProjectHostRunContext hostRunContext = CreateHostRunContext(WorkingDirectory.FromExplicit(Environment.CurrentDirectory));
        IFunctionsWorker worker = CreateWorker("node", "node");
        var result = new StartInitializationResult(
            runInfo,
            eventStream,
            HostVersion: "4.1000.0",
            BundleRequired: true,
            BundleVersion: "4.35.0",
            project,
            worker,
            hostRunContext,
            profile);
        var completedEvent = new StartInitializationCompletedEvent(DateTimeOffset.UnixEpoch, result);

        await renderer.OnEventAsync(completedEvent, CancellationToken.None);
        await renderer.DisposeAsync();

        string line = Encoding.UTF8.GetString(stream.ToArray()).Trim();
        using var document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        JsonElement profileDetails = root.GetProperty("profile_details");

        root.GetProperty("kind").GetString().Should().Be("start_initialization_completed");
        root.GetProperty("worker_runtime").GetString().Should().Be("node");
        profileDetails.GetProperty("name").GetString().Should().Be("flex");
        profileDetails.GetProperty("host_version_range").GetString().Should().Be("[1.8.1, 4.1048.200)");
        profileDetails.GetProperty("worker_version_ranges").GetProperty("node").GetString().Should().Be("[3.13.0]");
        profileDetails.GetProperty("diagnostics")[0].GetProperty("severity").GetString().Should().Be("warning");
    }

    [Fact]
    public async Task CompactRenderer_RendersChecklistLines()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        await using var renderer = new CompactStartInitializationRenderer(
            new TestInteractionService(),
            "5.0.0-test",
            console);
        var startedEvent = new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none");
        var resolveProfileStep = new StartInitializationStep(ResolveProfileInitializationStep.StepId, "Resolve profile");
        var resolveStartedEvent = new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, resolveProfileStep);
        var resolveCompletedEvent = new StartInitializationStepCompletedEvent(
            DateTimeOffset.UnixEpoch,
            ResolveProfileInitializationStep.StepId,
            "none");
        var installStep = new StartInitializationStep(
            InstallHostWorkloadInitializationStep.StepId,
            "Install host workload",
            DisplayKind: StartInitializationDisplayKind.Progress);
        var installStartedEvent = new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, installStep);
        var installProgressEvent = new StartInitializationProgressEvent(
            DateTimeOffset.UnixEpoch,
            InstallHostWorkloadInitializationStep.StepId,
            50,
            "Preparing download");
        var installCompletedEvent = new StartInitializationStepCompletedEvent(
            DateTimeOffset.UnixEpoch,
            InstallHostWorkloadInitializationStep.StepId,
            "Installed host 4.834.0");

        await renderer.OnEventAsync(startedEvent, CancellationToken.None);
        await renderer.OnEventAsync(resolveStartedEvent, CancellationToken.None);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await renderer.OnEventAsync(resolveCompletedEvent, CancellationToken.None);
        await renderer.OnEventAsync(installStartedEvent, CancellationToken.None);
        await renderer.OnEventAsync(installProgressEvent, CancellationToken.None);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await renderer.OnEventAsync(installCompletedEvent, CancellationToken.None);
        var runInfo = new DashboardRunInfo(CliVersion: "5.0.0-test", ProfileName: "none", StackName: ".NET");
        var eventStream = new InMemoryHostEventStream();
        FunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(Environment.CurrentDirectory));
        FunctionsProjectHostRunContext hostRunContext = CreateHostRunContext(WorkingDirectory.FromExplicit(Environment.CurrentDirectory));
        IFunctionsWorker worker = CreateWorker("dotnet-isolated", "dotnet-isolated");
        var result = new StartInitializationResult(
            runInfo,
            eventStream,
            HostVersion: "4.834.0",
            BundleRequired: false,
            BundleVersion: null,
            project,
            worker,
            hostRunContext);
        var completedEvent = new StartInitializationCompletedEvent(DateTimeOffset.UnixEpoch, result);

        await renderer.OnEventAsync(completedEvent, CancellationToken.None);
        await renderer.DisposeAsync();

        string output = writer.ToString();
        string completedIcon = console.Profile.Capabilities.Unicode ? "\u2713" : "[x]";

        output.Should().Contain("Azure Functions CLI");
        output.Should().Contain("5.0.0-test");
        output.Should().Contain(completedIcon);
        output.Should().Contain("Resolve profile...");
        output.Should().Contain("Install host workload");
        output.Should().Contain(" 50%");
        output.Should().NotContain("\u001b[2J");
        output.Should().Contain("Preparing download");
    }

    [Fact]
    public async Task CompactRenderer_RendersBoundedLogTailAndFullyCollapsesOnSuccess()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        await using var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);
        var step = new StartInitializationStep("prepare", "Prepare project", DisplayKind: StartInitializationDisplayKind.Progress);

        await renderer.OnEventAsync(new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none"), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationProgressEvent(DateTimeOffset.UnixEpoch, "prepare", double.NaN, "running npm install"), CancellationToken.None);
        for (int i = 1; i <= 12; i++)
        {
            await renderer.OnEventAsync(new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", $"entry {i:00}", FunctionsReportSeverity.Info), CancellationToken.None);
            if (i == 10)
            {
                // Ensure the transcript contains an earlier frame with entries that will leave the tail.
                await WaitForFrameAsync(writer, frame => frame.Contains("10 lines", StringComparison.Ordinal));
            }
        }

        string runningOutput = await WaitForFrameAsync(writer, frame => frame.Contains("12 lines", StringComparison.Ordinal));

        runningOutput.Should().Contain("running npm install");
        runningOutput.Should().Contain("12 lines");
        runningOutput.Should().NotContain("entry 01");
        runningOutput.Should().NotContain("entry 02");
        int previousEntryIndex = -1;
        for (int i = 3; i <= 12; i++)
        {
            string entry = $"entry {i:00}";
            int entryIndex = runningOutput.IndexOf(entry, StringComparison.Ordinal);
            entryIndex.Should().BeGreaterThan(previousEntryIndex);
            runningOutput.Split(entry, StringSplitOptions.None).Length.Should().Be(2);
            previousEntryIndex = entryIndex;
        }

        await renderer.OnEventAsync(new StartInitializationStepCompletedEvent(DateTimeOffset.UnixEpoch, "prepare", "ready"), CancellationToken.None);
        await WaitForFrameAsync(writer, frame => frame.Contains("ready", StringComparison.Ordinal));
        await renderer.OnEventAsync(new StartInitializationCompletedEvent(DateTimeOffset.UnixEpoch, CreateResult()), CancellationToken.None);
        await renderer.DisposeAsync();

        string completedTranscript = writer.ToString();
        string completedOutput = GetLatestFrame(completedTranscript);
        completedOutput.Should().Contain("ready");
        completedOutput.Should().NotContain("entry ");
        completedOutput.Should().NotContain("lines");
        string ellipsis = console.Profile.Capabilities.Unicode ? "\u2026" : "...";
        completedTranscript.Should().NotContain($"lines{ellipsis}");
    }

    [Fact]
    public async Task CompactRenderer_ShowsRunningLineCountWhileStreaming()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        await using var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);
        var step = new StartInitializationStep("prepare", "Prepare project", DisplayKind: StartInitializationDisplayKind.Progress);

        await renderer.OnEventAsync(new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none"), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step), CancellationToken.None);
        for (int i = 1; i <= 3; i++)
        {
            await renderer.OnEventAsync(new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", $"line {i}", FunctionsReportSeverity.Info), CancellationToken.None);
        }

        string output = await WaitForFrameAsync(writer, frame => frame.Contains("3 lines", StringComparison.Ordinal));

        await renderer.DisposeAsync();

        output.Should().Contain("3 lines");
        output.Should().Contain("line 3");
    }

    [Fact]
    public async Task CompactRenderer_TruncatesLongLogLinesToWidth()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        string longLine = new('x', console.Profile.Width * 2);
        string longWarning = new('w', console.Profile.Width * 2);
        await using var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);
        var step = new StartInitializationStep("prepare", "Prepare project", DisplayKind: StartInitializationDisplayKind.Progress);

        await renderer.OnEventAsync(new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none"), cancellationToken);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step), cancellationToken);
        await renderer.OnEventAsync(new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", longLine, FunctionsReportSeverity.Info), cancellationToken);
        await renderer.OnEventAsync(new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", longWarning, FunctionsReportSeverity.Warning), cancellationToken);
        string frame = await WaitForFrameAsync(writer, frame => frame.Contains("2 lines", StringComparison.Ordinal));

        string ellipsis = console.Profile.Capabilities.Unicode ? "\u2026" : "...";
        string[] rows = StripAnsiStyles(frame).Split('\n');
        string infoRow = rows.Should().ContainSingle(row => row.Contains("xxx", StringComparison.Ordinal)).Subject;
        string warningRow = rows.Should().ContainSingle(row => row.Contains("[warn] www", StringComparison.Ordinal)).Subject;
        infoRow.TrimEnd().Should().EndWith(ellipsis).And.HaveLength(console.Profile.Width);
        warningRow.TrimEnd().Should().EndWith(ellipsis).And.HaveLength(console.Profile.Width);
    }

    [Fact]
    public async Task CompactRenderer_RetainsLogTailOnFailure()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        await using var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);
        var step = new StartInitializationStep("prepare", "Prepare project", DisplayKind: StartInitializationDisplayKind.Progress);

        await renderer.OnEventAsync(new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none"), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", "error tail", FunctionsReportSeverity.Error), CancellationToken.None);
        await renderer.OnEventAsync(new StartInitializationStepFailedEvent(DateTimeOffset.UnixEpoch, "prepare", "build failed"), CancellationToken.None);
        await WaitForFrameAsync(writer, frame => frame.Contains("build failed", StringComparison.Ordinal)
            && frame.Contains("error tail", StringComparison.Ordinal)
            && frame.Contains("1 line", StringComparison.Ordinal));
        await renderer.DisposeAsync();

        string output = GetOutputAfterLastCursorRestore(writer.ToString());

        output.Should().Contain("build failed");
        output.Should().Contain("error tail");
        output.Should().Contain("1 line");
        output.Should().NotContain("1 lines");
    }

    [Fact]
    public async Task CompactRenderer_RetainsWarningsFromCompletedStepsWhenLaterStepFails()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        await using var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);
        var prepareStep = new StartInitializationStep("prepare", "Prepare project", DisplayKind: StartInitializationDisplayKind.Progress);
        var hostStep = new StartInitializationStep("host", "Start host", DisplayKind: StartInitializationDisplayKind.Progress);
        var prepareWarning = new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "prepare", "using fallback", FunctionsReportSeverity.Warning);
        var hostWarning = new StartInitializationLogEvent(DateTimeOffset.UnixEpoch, "host", "ignoring optional dependency", FunctionsReportSeverity.Warning);

        await renderer.OnEventAsync(new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none"), cancellationToken);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, prepareStep), cancellationToken);
        await renderer.OnEventAsync(prepareWarning, cancellationToken);
        string warningFrame = await WaitForFrameAsync(writer, frame => frame.Contains("1 line", StringComparison.Ordinal));
        StripAnsiStyles(warningFrame).Should().Contain("[warn] using fallback");

        for (int i = 0; i < 12; i++)
        {
            await renderer.OnEventAsync(new StartInitializationLogEvent(
                DateTimeOffset.UnixEpoch,
                "prepare",
                $"entry {i:00}",
                FunctionsReportSeverity.Info), cancellationToken);
        }

        await renderer.OnEventAsync(new StartInitializationStepCompletedEvent(DateTimeOffset.UnixEpoch, "prepare", "ready"), cancellationToken);
        await renderer.OnEventAsync(new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, hostStep), cancellationToken);
        await renderer.OnEventAsync(hostWarning, cancellationToken);
        await renderer.OnEventAsync(new StartInitializationStepFailedEvent(DateTimeOffset.UnixEpoch, "host", "host launch failed"), cancellationToken);
        await renderer.DisposeAsync();

        string finalOutput = StripAnsiStyles(GetOutputAfterLastCursorRestore(writer.ToString()));
        finalOutput.Should().Contain("host launch failed").And.NotContain("entry ");
        finalOutput.Should().Contain("Startup warnings");
        finalOutput.Should().Contain("[warn] prepare: using fallback").And.Contain("[warn] host: ignoring optional dependency");
        string[] finalRows = finalOutput.Split('\n');
        finalRows.Should().ContainSingle(row => row.Contains("using fallback", StringComparison.Ordinal));
        finalRows.Should().ContainSingle(row => row.Contains("ignoring optional dependency", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompactRenderer_DoesNotClearWhenInitializationStarts()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);

        try
        {
            var step = new StartInitializationStep(ResolveProfileInitializationStep.StepId, "Resolve profile");
            var startedEvent = new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step);

            await renderer.OnEventAsync(startedEvent, CancellationToken.None);

            writer.ToString().Should().NotContain("\u001b[2J");
        }
        finally
        {
            await renderer.DisposeAsync();
        }
    }

    [Fact]
    public async Task CompactRenderer_AnimatesStatusStepBetweenEvents()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        var renderer = new CompactStartInitializationRenderer(new TestInteractionService(), "5.0.0-test", console);

        try
        {
            var initializationStartedEvent = new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none");
            var step = new StartInitializationStep(ResolveProfileInitializationStep.StepId, "Resolve profile");
            var stepStartedEvent = new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step);

            await renderer.OnEventAsync(initializationStartedEvent, CancellationToken.None);
            await renderer.OnEventAsync(stepStartedEvent, CancellationToken.None);

            Spinner spinner = console.Profile.Capabilities.Unicode ? Spinner.Known.Dots : Spinner.Known.Line;
            string output = string.Empty;
            int renderedFrameCount = 0;
            for (int attempt = 0; attempt < 20 && renderedFrameCount < 2; attempt++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                output = writer.ToString();
                renderedFrameCount = spinner.Frames.Distinct().Count(frame => output.Contains(frame, StringComparison.Ordinal));
            }

            (renderedFrameCount >= 2).Should().BeTrue($"Expected multiple spinner frames, but saw {renderedFrameCount}. Output: {output}");
            output.Should().NotContain("\r\u001b[2K");
        }
        finally
        {
            await renderer.DisposeAsync();
        }
    }

    [Fact]
    public async Task CompactRenderer_ConfirmAsync_PreservesStatusBeforePromptAndPausesLiveDisplay()
    {
        using var writer = new ThreadSafeStringWriter();
        IAnsiConsole console = CreateInteractiveConsole(writer);
        IInteractionService interaction = Substitute.For<IInteractionService>();
        interaction.Theme.Returns(new DefaultTheme());
        TaskCompletionSource<bool> promptStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> promptResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        interaction.ConfirmAsync("Install?", true, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                writer.WriteLine("Install?");
                promptStarted.TrySetResult(true);
                return promptResult.Task;
            });
        var renderer = new CompactStartInitializationRenderer(interaction, "5.0.0-test", console);

        try
        {
            var initializationStartedEvent = new StartInitializationStartedEvent(DateTimeOffset.UnixEpoch, "none");
            var step = new StartInitializationStep(
                ResolveFunctionsWorkerInitializationStep.StepId,
                "Resolve worker",
                DisplayKind: StartInitializationDisplayKind.Progress);
            var stepStartedEvent = new StartInitializationStepStartedEvent(DateTimeOffset.UnixEpoch, step);

            await renderer.OnEventAsync(initializationStartedEvent, CancellationToken.None);
            await renderer.OnEventAsync(stepStartedEvent, CancellationToken.None);
            await WaitForOutputAsync(writer, output => output.Contains("Resolve worker", StringComparison.Ordinal));

            Task<bool> confirmTask = renderer.ConfirmAsync("Install?", defaultValue: true, CancellationToken.None);
            await promptStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            string outputDuringPrompt = writer.ToString();
            int statusIndex = outputDuringPrompt.LastIndexOf("Resolve worker", StringComparison.Ordinal);
            int promptIndex = outputDuringPrompt.LastIndexOf("Install?", StringComparison.Ordinal);

            await Task.Delay(300, TestContext.Current.CancellationToken);

            (statusIndex >= 0).Should().BeTrue($"Expected status output before prompt. Output: {outputDuringPrompt}");
            (promptIndex > statusIndex).Should().BeTrue($"Expected prompt to render after status output. Output: {outputDuringPrompt}");
            outputDuringPrompt[statusIndex..promptIndex].Should().NotContain("\r\u001b[2K");
            writer.ToString().Should().Be(outputDuringPrompt);

            promptResult.SetResult(true);
            (await confirmTask).Should().BeTrue();
            await WaitForOutputAsync(writer, output => output.Length > outputDuringPrompt.Length);
        }
        finally
        {
            promptResult.TrySetResult(true);
            await renderer.DisposeAsync();
        }
    }

    private static StartInitializationContext CreateContext(
        WorkingDirectory workingDirectory,
        string cliVersion,
        int demoFunctionCount,
        double demoSpeedMultiplier,
        bool demoAutoExit,
        bool offline = false,
        bool canPrompt = true,
        bool demoMode = true)
    {
        var options = new StartCommandOptions(
            workingDirectory,
            Port: null,
            Cors: [],
            CorsCredentials: false,
            Functions: [],
            NoBuild: false,
            EnableAuth: false,
            RequestedProfileName: null,
            RequestedHostVersion: null,
            Offline: offline,
            OutputMode.Compact,
            NoTui: false,
            LogFilePath: null,
            DemoMode: demoMode,
            demoFunctionCount,
            demoSpeedMultiplier,
            demoAutoExit);

        return new StartInitializationContext(
            options,
            cliVersion,
            IsInteractive: canPrompt,
            CanPrompt: canPrompt);
    }

    private static TestFunctionsProject CreateProject(
        WorkingDirectory workingDirectory,
        string stackName = "dotnet-isolated",
        string stackDisplayName = ".NET",
        bool supportsExtensionBundles = false,
        FunctionsWorkerReference? workerReference = null)
        => new(workingDirectory, stackName, stackDisplayName, supportsExtensionBundles, workerReference);

    private static FunctionsProjectHostRunContext CreateHostRunContext(WorkingDirectory workingDirectory)
        => new(
            new SystemFileSystem().GetDirectory(workingDirectory.Info.FullName),
            CreateWorker("dotnet-isolated", "dotnet-isolated"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["FUNCTIONS_WORKER_RUNTIME"] = "dotnet-isolated",
            });

    private static StartInitializationResult CreateResult()
    {
        var runInfo = new DashboardRunInfo(CliVersion: "5.0.0-test", ProfileName: "none", StackName: ".NET");
        var eventStream = new InMemoryHostEventStream();
        FunctionsProject project = CreateProject(WorkingDirectory.FromExplicit(Environment.CurrentDirectory));
        FunctionsProjectHostRunContext hostRunContext = CreateHostRunContext(WorkingDirectory.FromExplicit(Environment.CurrentDirectory));
        IFunctionsWorker worker = CreateWorker("dotnet-isolated", "dotnet-isolated");
        return new StartInitializationResult(
            runInfo,
            eventStream,
            HostVersion: "4.834.0",
            BundleRequired: false,
            BundleVersion: null,
            project,
            worker,
            hostRunContext);
    }

    private static IAnsiConsole CreateInteractiveConsole(TextWriter writer)
        => AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.Yes,
            Out = new TestTerminalOutput(writer),
        });

    private static string GetLatestFrame(string output)
    {
        int frameStart = output.LastIndexOf("Azure Functions CLI", StringComparison.Ordinal);
        return frameStart < 0 ? string.Empty : output[frameStart..];
    }

    private static string GetOutputAfterLastCursorRestore(string output)
    {
        const string cursorRestore = "\u001b[?25h";
        int liveDisplayEnd = output.LastIndexOf(cursorRestore, StringComparison.Ordinal);
        return liveDisplayEnd < 0 ? string.Empty : output[(liveDisplayEnd + cursorRestore.Length)..];
    }

    private static string StripAnsiStyles(string output) => Regex.Replace(output, @"\x1b\[[0-9;]*m", string.Empty);

    private static async Task<string> WaitForFrameAsync(StringWriter writer, Func<string, bool> predicate)
    {
        // Return the matching snapshot: a second read could observe a partially written redraw.
        string output = await WaitForOutputAsync(writer, output => predicate(GetLatestFrame(output)));
        return GetLatestFrame(output);
    }

    private static async Task<string> WaitForOutputAsync(StringWriter writer, Func<string, bool> predicate)
    {
        string output = string.Empty;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            output = writer.ToString();
            if (predicate(output))
            {
                return output;
            }

            await Task.Delay(100);
        }

        predicate(output).Should().BeTrue($"Expected output condition was not met. Output: {output}");
        return output;
    }

    private static DemoStartInitializationRunner CreateRunner(
        IFunctionsProjectResolver projectResolver,
        ProfileResolution? profileResolution = null,
        IHostWorkloadResolver? hostWorkloadResolver = null,
        IWorkloadInstaller? workloadInstaller = null,
        IFunctionsWorkerResolverFactory? workerResolverFactory = null,
        IFunctionsWorkerInstaller? workerInstaller = null,
        IInteractionService? interaction = null,
        IHostProcessRunner? hostProcessRunner = null,
        IManagedAzuriteOrchestrator? azuriteOrchestrator = null)
    {
        IProfileResolver profileResolver = Substitute.For<IProfileResolver>();
        profileResolver.ResolveAsync(Arg.Any<ProfileResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => profileResolution ?? new ProfileResolution.None([]));

        if (hostWorkloadResolver is null)
        {
            hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
            HostWorkloadResolution defaultHostResolution =
                new HostWorkloadResolution.InstallRequired("4.834.0", "No installed host workload found for 4.834.0");
            hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
                .Returns(defaultHostResolution);
        }

        workloadInstaller ??= CreateSuccessfulInstaller();
        workerResolverFactory ??= CreateWorkerResolverFactory();
        workerInstaller ??= CreateSuccessfulWorkerInstaller();
        interaction ??= Substitute.For<IInteractionService>();
        interaction.ConfirmAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(true);
        hostProcessRunner ??= CreateSuccessfulHostProcessRunner();
        IExtensionBundleResolver bundleResolver = Substitute.For<IExtensionBundleResolver>();
        var bundleSectionReader = new HostJsonBundleSectionReader(new SystemFileSystem());

        return new DemoStartInitializationRunner(
            projectResolver,
            bundleResolver,
            bundleSectionReader,
            profileResolver,
            hostWorkloadResolver,
            workerResolverFactory,
            workerInstaller,
            workloadInstaller,
            interaction,
            new LocalSettingsProvider(new SystemFileSystem()),
            hostProcessRunner,
            new ProcessEnvironment(),
            azuriteOrchestrator ?? CreateDisabledAzuriteOrchestrator(),
            Substitute.For<IHostSecretsDirectory>(),
            NullLoggerFactory.Instance);
    }

    private static IManagedAzuriteOrchestrator CreateDisabledAzuriteOrchestrator()
    {
        IManagedAzuriteOrchestrator orchestrator = Substitute.For<IManagedAzuriteOrchestrator>();
        orchestrator.EnsureReadyAsync(Arg.Any<ManagedAzuriteRequest>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new ManagedAzuriteResult.Disabled("Azurite skipped in tests."));
        return orchestrator;
    }

    private static IFunctionsWorkerResolverFactory CreateWorkerResolverFactory(IFunctionsWorkerResolver? workerResolver = null)
    {
        if (workerResolver is null)
        {
            workerResolver = Substitute.For<IFunctionsWorkerResolver>();
            workerResolver.ResolveWorkerAsync(Arg.Any<FunctionsWorkerId>(), Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    FunctionsWorkerId workerId = callInfo.ArgAt<FunctionsWorkerId>(0);
                    return FunctionsWorkerResolutionResults.Resolved(CreateWorker(workerId.Value, workerId.Value));
                });
        }

        IFunctionsWorkerResolverFactory workerResolverFactory = Substitute.For<IFunctionsWorkerResolverFactory>();
        workerResolverFactory.Create(Arg.Any<IReadOnlyDictionary<string, VersionRange>>())
            .Returns(workerResolver);
        return workerResolverFactory;
    }

    private static IFunctionsWorker CreateWorker(string workerId, string workerRuntime, string version = "1.0.0")
        => new TestFunctionsWorker(new FunctionsWorkerId(workerId), workerRuntime, "worker.config.json", version);

    private static IHostProcessRunner CreateSuccessfulHostProcessRunner()
    {
        IHostProcessRunner runner = Substitute.For<IHostProcessRunner>();
        var eventStream = new InMemoryHostEventStream();
        eventStream.Complete();
        runner.StartAsync(Arg.Any<HostProcessStartContext>(), Arg.Any<CancellationToken>())
            .Returns(eventStream);
        return runner;
    }

    private static IWorkloadInstaller CreateSuccessfulInstaller()
    {
        IWorkloadInstaller workloadInstaller = Substitute.For<IWorkloadInstaller>();
        workloadInstaller.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                string packageId = callInfo.ArgAt<string>(0);
                var version = (NuGetVersion?)callInfo[1];
                string packageVersion = version?.ToNormalizedString() ?? DefaultInstallVersion(packageId);
                WorkloadEntry entry = string.Equals(packageId, HostWorkloadPackage.CurrentPackageId, StringComparison.OrdinalIgnoreCase)
                    ? CreateHostEntry(packageVersion)
                    : CreateWorkerEntry(packageId, packageVersion);
                return new WorkloadInstallResult(entry, AlreadyInstalled: false);
            });

        return workloadInstaller;
    }

    private static IFunctionsWorkerInstaller CreateSuccessfulWorkerInstaller()
    {
        IFunctionsWorkerInstaller workerInstaller = Substitute.For<IFunctionsWorkerInstaller>();
        workerInstaller.InstallAsync(
                Arg.Any<FunctionsWorkerId>(),
                Arg.Any<IReadOnlyDictionary<string, VersionRange>>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                FunctionsWorkerId workerId = callInfo.ArgAt<FunctionsWorkerId>(0);
                string packageId = FunctionsWorkerWorkloadPackages.GetPackageId(workerId);
                string packageVersion = DefaultInstallVersion(packageId);
                var workloadInstallResult = new WorkloadInstallResult(CreateWorkerEntry(packageId, packageVersion), AlreadyInstalled: false);
                IFunctionsWorker worker = CreateWorker(workerId.Value, workerId.Value, packageVersion);
                return new FunctionsWorkerInstallResult(worker, workloadInstallResult);
            });

        return workerInstaller;
    }

    private static string DefaultInstallVersion(string packageId)
        => packageId.Contains("worker", StringComparison.OrdinalIgnoreCase) ? "3.13.0" : "4.834.0";

    private static IHostWorkloadResolver CreateInstalledHostWorkloadResolver()
    {
        IHostWorkloadResolver hostWorkloadResolver = Substitute.For<IHostWorkloadResolver>();
        HostWorkloadResolution hostResolution = new HostWorkloadResolution.Installed(
            CreateHostWorkload("4.1000.0"),
            NuGetVersion.Parse("4.1000.0"),
            ExplicitlyRequested: false);
        hostWorkloadResolver.ResolveAsync(Arg.Any<HostWorkloadResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(hostResolution);
        return hostWorkloadResolver;
    }

    private static ProfileResolution CreateResolvedProfile(
        IReadOnlyDictionary<string, VersionRange> workerVersionRanges,
        IReadOnlyList<string>? supportedRuntimes = null)
    {
        var profileSource = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        var profile = new ResolvedProfile(
            "flex",
            profileSource,
            Sku: "flex",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            VersionRange.Parse("[1.8.1, 4.1048.200)"),
            workerVersionRanges,
            ExtensionBundleVersionRange: null,
            SupportedRuntimes: supportedRuntimes ?? ["node"],
            Notes: null);
        return new ProfileResolution.Resolved(profile, []);
    }

    private string CreateLocalHostContentRoot()
    {
        string contentRoot = Path.Combine(_tempDir, "local-host-content");
        Directory.CreateDirectory(contentRoot);
        string executableName = OperatingSystem.IsWindows()
            ? $"{HostProcessStartInfoFactory.ExecutableBaseName}.exe"
            : HostProcessStartInfoFactory.ExecutableBaseName;
        File.WriteAllText(Path.Combine(contentRoot, executableName), string.Empty);
        string workersDirectory = Path.Combine(contentRoot, "workers");
        Directory.CreateDirectory(workersDirectory);
        File.WriteAllText(Path.Combine(workersDirectory, "workers.txt"), string.Empty);
        return Path.GetFullPath(contentRoot);
    }

    private static WorkloadEntry CreateHostEntry(string packageVersion)
        => new()
        {
            PackageId = HostWorkloadPackage.CurrentPackageId,
            PackageVersion = packageVersion,
            PackageRoot = Path.Combine(Path.GetTempPath(), "workloads", HostWorkloadPackage.CurrentPackageId, packageVersion),
            Kind = WorkloadKind.Content,
            Aliases = ["host"],
            DisplayName = "Azure Functions host",
            Description = string.Empty,
        };

    private static WorkloadEntry CreateWorkerEntry(string packageId, string packageVersion)
        => new()
        {
            PackageId = packageId,
            PackageVersion = packageVersion,
            PackageRoot = Path.Combine(Path.GetTempPath(), "workloads", packageId, packageVersion),
            Kind = WorkloadKind.Content,
            Aliases = packageId.EndsWith("-worker", StringComparison.OrdinalIgnoreCase) ? [packageId] : [],
            DisplayName = packageId,
            Description = string.Empty,
        };

    private static FunctionsWorkerResolutionFailure CreateNotInstalledWorkerFailure(string runtime)
    {
        var workerId = new FunctionsWorkerId(runtime);
        string packageId = $"Azure.Functions.Cli.Workloads.Workers.{runtime}";
        return FunctionsWorkerResolutionFailures.NotInstalled(
            workerId,
            $"No installed Azure Functions worker was found for '{runtime}'. Run 'azfunc workload install {packageId} --exact' to install it.");
    }

    private static ProjectResolutionResult CreateWorkerNotResolvedResult(FunctionsWorkerResolutionFailure workerFailure)
    {
        ProjectCreationFailure failure = new ProjectCreationFailure.WorkerNotResolved(workerFailure, workerFailure.Message);
        return ProjectResolutionResults.NotResolved(workerFailure.Message, failure);
    }

    private static ContentWorkloadInfo CreateHostWorkload(string packageVersion)
        => new(
            PackageId: HostWorkloadPackage.CurrentPackageId,
            PackageVersion: packageVersion,
            Aliases: ["host"],
            InstallDirectory: Path.Combine(Path.GetTempPath(), "workloads", HostWorkloadPackage.CurrentPackageId, packageVersion),
            ContentRoot: Path.Combine(Path.GetTempPath(), "workloads", HostWorkloadPackage.CurrentPackageId, packageVersion, "tools", "any"),
            DisplayName: "Azure Functions host",
            Description: string.Empty);

    private static bool HasWorkerRange(IReadOnlyDictionary<string, VersionRange> ranges, VersionRange expectedRange)
        => ranges.TryGetValue("node", out VersionRange? actualRange)
           && ReferenceEquals(actualRange, expectedRange);

    private static int FindStartedStepIndex(IReadOnlyList<StartInitializationEvent> events, string stepId)
        => FindStepIndex(events, stepId, static ev => ev is StartInitializationStepStartedEvent);

    private static int FindCompletedStepIndex(IReadOnlyList<StartInitializationEvent> events, string stepId)
        => FindStepIndex(events, stepId, static ev => ev is StartInitializationStepCompletedEvent);

    private static int FindStepIndex(
        IReadOnlyList<StartInitializationEvent> events,
        string stepId,
        Func<StartInitializationEvent, bool> predicate)
    {
        for (int i = 0; i < events.Count; i++)
        {
            StartInitializationEvent initializationEvent = events[i];
            string? currentStepId = initializationEvent switch
            {
                StartInitializationStepStartedEvent started => started.Step.Id,
                StartInitializationStepCompletedEvent completed => completed.StepId,
                _ => null,
            };

            if (string.Equals(currentStepId, stepId, StringComparison.Ordinal) && predicate(initializationEvent))
            {
                return i;
            }
        }

        return -1;
    }

    private sealed class RecordingStartInitializationRenderer : IStartInitializationRenderer
    {
        public List<StartInitializationEvent> Events { get; } = [];

        public List<string> ConfirmPrompts { get; } = [];

        public bool ConfirmResult { get; set; } = true;

        public Task OnEventAsync(StartInitializationEvent initializationEvent, CancellationToken cancellationToken)
        {
            Events.Add(initializationEvent);
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmAsync(string prompt, bool defaultValue, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConfirmPrompts.Add(prompt);
            return Task.FromResult(ConfirmResult);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previousValue;

        public EnvironmentVariableScope(string name, string value)
        {
            _name = name;
            _previousValue = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(_name, _previousValue);
        }
    }

    private sealed class TestFunctionsProject(
        WorkingDirectory workingDirectory,
        string stackName,
        string stackDisplayName,
        bool supportsExtensionBundles,
        FunctionsWorkerReference? workerReference = null) : FunctionsProject
    {
        private readonly FunctionsWorkerReference _workerReference = workerReference ?? FunctionsWorkerReference.FromWorkload(stackName);

        public List<FunctionsProjectHostRunContext> PreparedContexts { get; } = [];

        public Action<FunctionsProjectHostRunContext>? PrepareAction { get; set; }

        public override IDirectory WorkingDirectory { get; } = new SystemFileSystem().GetDirectory(workingDirectory.Info.FullName);

        public override IProjectStack Stack { get; } = new TestProjectStack(stackName, stackDisplayName);

        public override bool SupportsExtensionBundles => supportsExtensionBundles;

        public override FunctionsWorkerReference WorkerReference => _workerReference;

        public override Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
        {
            PrepareAction?.Invoke(context);
            PreparedContexts.Add(context);
            return Task.CompletedTask;
        }
    }

    private sealed record TestFunctionsWorker(
        FunctionsWorkerId Id,
        string WorkerRuntime,
        string WorkerConfigPath,
        string Version) : IFunctionsWorker;

    private sealed class TestTerminalOutput(TextWriter writer) : IAnsiConsoleOutput
    {
        public TextWriter Writer { get; } = writer;

        public bool IsTerminal => true;

        public int Width => 120;

        public int Height => 40;

        public void SetEncoding(Encoding encoding)
        {
        }
    }

    // Serializes the renderer's live-display background-thread writes with ToString() reads on the test thread.
    // StringWriter/StringBuilder are not thread-safe, so a concurrent write during ToString() can throw ArgumentOutOfRangeException.
    private sealed class ThreadSafeStringWriter : StringWriter
    {
        private readonly Lock _gate = new();

        public override void Write(char value)
        {
            lock (_gate)
            {
                base.Write(value);
            }
        }

        public override void Write(string? value)
        {
            lock (_gate)
            {
                base.Write(value);
            }
        }

        public override void Write(char[] buffer, int index, int count)
        {
            lock (_gate)
            {
                base.Write(buffer, index, count);
            }
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            lock (_gate)
            {
                base.Write(buffer);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return base.ToString();
            }
        }
    }
}
