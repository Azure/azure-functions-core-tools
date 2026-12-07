// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;

namespace Azure.Functions.Cli.Tests.Projects;

public sealed class FunctionsProjectHostRunContextTests
{
    [Fact]
    public void Constructor_SetsWorkerAndWorkerRuntimeEnvironmentVariable()
    {
        Dictionary<string, string> environmentVariables = [];
        IFunctionsWorker worker = new TestFunctionsWorker();

        var context = new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
            worker,
            environmentVariables);

        context.Worker.Should().BeSameAs(worker);
        environmentVariables[FunctionsProjectHostRunContext.WorkerRuntimeEnvironmentVariable].Should().Be("dotnet-isolated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Constructor_SetsOfflinePolicy(bool offline)
    {
        var context = new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
            new TestFunctionsWorker(),
            new Dictionary<string, string>(),
            offline: offline);

        context.Offline.Should().Be(offline);
    }

    [Fact]
    public void Constructor_NullWorker_Throws()
    {
        FluentActions.Invoking(() => new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
            (IFunctionsWorker)null!,
            new Dictionary<string, string>()))
            .Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void StartupDirectory_SetToNull_Throws()
    {
        var context = new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
            new TestFunctionsWorker(),
            new Dictionary<string, string>());

        FluentActions.Invoking(() => context.StartupDirectory = null!).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_ProvidesNonNullReporter()
    {
        var context = new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
            new TestFunctionsWorker(),
            new Dictionary<string, string>());

        context.Reporter.Should().NotBeNull();
        context.Reporter.Should().BeOfType<NullFunctionsReporter>();
    }

    [Fact]
    public void Reporter_SetToNull_Throws()
    {
        var context = new FunctionsProjectHostRunContext(
            new SystemFileSystem().GetDirectory(Environment.CurrentDirectory),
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
            new SystemFileSystem().GetDirectory(project.WorkingDirectory.FullName),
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
        private readonly Azure.Functions.Cli.IO.IDirectory _workingDirectory
            = new Azure.Functions.Cli.IO.SystemFileSystem().GetDirectory(Environment.CurrentDirectory);
        private readonly FunctionsWorkerReference _workerReference = FunctionsWorkerReference.FromWorkload("dotnet-isolated");

        public IFunctionsWorker TestWorker { get; } = new TestFunctionsWorker();

        public override Azure.Functions.Cli.IO.IDirectory WorkingDirectory => _workingDirectory;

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
