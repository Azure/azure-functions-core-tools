// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;
using InMemoryFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;

namespace Azure.Functions.Cli.Tests.Projects;

public sealed class FunctionsProjectHostRunContextTests
{
    private readonly IDirectory _directory = new InMemoryFileSystem().CurrentDirectory;

    [Fact]
    public void Constructor_SetsWorkerAndWorkerRuntimeEnvironmentVariable()
    {
        Dictionary<string, string> environmentVariables = [];
        IFunctionsWorker worker = new TestFunctionsWorker();

        var context = new FunctionsProjectHostRunContext(
            _directory,
            worker,
            environmentVariables);

        context.Worker.Should().BeSameAs(worker);
        context.StartupDirectory.Should().BeSameAs(_directory);
        environmentVariables[FunctionsProjectHostRunContext.WorkerRuntimeEnvironmentVariable].Should().Be("dotnet-isolated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Constructor_SetsOfflinePolicy(bool offline)
    {
        var context = new FunctionsProjectHostRunContext(
            _directory,
            new TestFunctionsWorker(),
            new Dictionary<string, string>(),
            offline: offline);

        context.Offline.Should().Be(offline);
    }

    [Fact]
    public void Constructor_NullWorker_Throws()
    {
        FluentActions.Invoking(() => new FunctionsProjectHostRunContext(_directory, (IFunctionsWorker)null!, new Dictionary<string, string>()))
            .Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void StartupDirectory_SetToNull_Throws()
    {
        var context = new FunctionsProjectHostRunContext(
            _directory,
            new TestFunctionsWorker(),
            new Dictionary<string, string>());

        FluentActions.Invoking(() => context.StartupDirectory = null!).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_ProvidesNonNullReporter()
    {
        var context = new FunctionsProjectHostRunContext(
            _directory,
            new TestFunctionsWorker(),
            new Dictionary<string, string>());

        context.Reporter.Should().NotBeNull();
        context.Reporter.Should().BeOfType<NullFunctionsReporter>();
    }

    [Fact]
    public void Reporter_SetToNull_Throws()
    {
        var context = new FunctionsProjectHostRunContext(
            _directory,
            new TestFunctionsWorker(),
            new Dictionary<string, string>());

        FluentActions.Invoking(() => context.Reporter = null!).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void NullFunctionsReporter_Methods_DoNotThrow()
    {
        IFunctionsReporter reporter = NullFunctionsReporter.Instance;

        reporter.ReportStatus("working");
        reporter.WriteLog("line", FunctionsReportSeverity.Warning);
    }

    [Fact]
    public async Task FunctionsProject_DefaultLifecycleHooks_CompleteSuccessfully()
    {
        var project = new TestFunctionsProject();
        var hostRunContext = new FunctionsProjectHostRunContext(
            project.WorkingDirectory,
            project.TestWorker,
            new Dictionary<string, string>());
        var completionContext = new FunctionsProjectHostRunCompletionContext(
            hostRunContext,
            FunctionsProjectHostRunOutcomes.Completed(0));

        await project.PrepareForHostRunAsync(hostRunContext, CancellationToken.None);
        await project.CompleteHostRunAsync(completionContext, CancellationToken.None);
    }

    private sealed class TestFunctionsProject : FunctionsProject
    {
        private readonly IDirectory _workingDirectory = new InMemoryFileSystem().CurrentDirectory;
        private readonly FunctionsWorkerReference _workerReference = FunctionsWorkerReference.FromWorkload("dotnet-isolated");

        public IFunctionsWorker TestWorker { get; } = new TestFunctionsWorker();

        public override IDirectory WorkingDirectory => _workingDirectory;

        public override IProjectStack Stack { get; } = new TestProjectStack("dotnet-isolated", ".NET");

        public override bool SupportsExtensionBundles => false;

        public override FunctionsWorkerReference WorkerReference => _workerReference;
    }

    private sealed class TestFunctionsWorker : IFunctionsWorker
    {
        public FunctionsWorkerId Id => new("dotnet-isolated");

        public string WorkerRuntime => "dotnet-isolated";

        public string WorkerConfigPath => "worker.config.json";

        public string Version => "1.0.0";
    }
}
