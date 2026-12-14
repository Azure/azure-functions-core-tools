// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Java.Tests;

public class JavaFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;
    private readonly TestFileSystem _fileSystem = new();

    public JavaFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-java-project-" + Guid.NewGuid().ToString("N")));
        _fileSystem.AddDirectory(_projectDir.FullName);
    }

    public void Dispose()
    {
        try
        {
            if (_projectDir.Exists)
            {
                _projectDir.Delete(recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task PrepareForHostRun_builds_with_maven_and_points_startup_at_staged_app()
    {
        string? observedRoot = null;
        JavaFunctionsProject project = CreateProject((root, _, _, _, _) =>
        {
            observedRoot = root;
            CreateStagedApp();
            return Task.FromResult(0);
        });

        FunctionsProjectHostRunContext context = CreateContext();
        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        Assert.Equal(_projectDir.FullName, observedRoot);
        Assert.Equal(
            Path.Combine(_projectDir.FullName, "target", "azure-functions", "app"),
            context.StartupDirectory.FullName);
    }

    [Fact]
    public async Task PrepareForHostRun_streams_build_output_to_reporter()
    {
        JavaFunctionsProject project = CreateProject((_, _, onOut, onErr, _) =>
        {
            onOut("[INFO] BUILD SUCCESS");
            onErr("[WARNING] something");
            CreateStagedApp();
            return Task.FromResult(0);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        Assert.Contains(reporter.Logs, e => e.Severity == FunctionsReportSeverity.Info && e.Line == "[INFO] BUILD SUCCESS");
        Assert.Contains(reporter.Logs, e => e.Severity == FunctionsReportSeverity.Error && e.Line == "[WARNING] something");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_nonzero_exit()
    {
        JavaFunctionsProject project = CreateProject((_, _, _, onErr, _) =>
        {
            onErr("[ERROR] BUILD FAILURE");
            return Task.FromResult(1);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken));

        Assert.True(ex.IsUserError);
        Assert.Contains("mvn clean package", ex.Message);
        Assert.Contains("exit 1", ex.Message);
        Assert.Contains(reporter.Logs, e => e.Severity == FunctionsReportSeverity.Error && e.Line == "[ERROR] BUILD FAILURE");
    }

    [Fact]
    public async Task PrepareForHostRun_skips_build_when_SkipBuild_and_uses_existing_staged_app()
    {
        CreateStagedApp();
        bool invoked = false;
        JavaFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            invoked = true;
            return Task.FromResult(0);
        });

        FunctionsProjectHostRunContext context = CreateContext(skipBuild: true);
        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        Assert.False(invoked);
        Assert.Equal(
            Path.Combine(_projectDir.FullName, "target", "azure-functions", "app"),
            context.StartupDirectory.FullName);
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_when_maven_not_found()
    {
        JavaFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.ResolveMavenCommand = (_, _) => Task.FromResult<string?>(null);

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken));

        Assert.True(ex.IsUserError);
        Assert.Contains("Could not find Apache Maven", ex.Message);
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_when_no_staged_app_produced()
    {
        // Build "succeeds" but produces no staged app under target/azure-functions.
        JavaFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken));

        Assert.True(ex.IsUserError);
        Assert.Contains("No built Functions app", ex.Message);
    }

    [Fact]
    public async Task Offline_passes_policy_to_maven_and_uses_offline_arguments()
    {
        JavaFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        bool? observedOffline = null;
        project.RunMavenPackage = (_, _, offline, _, _, _) =>
        {
            observedOffline = offline;
            CreateStagedApp();
            return Task.FromResult(0);
        };

        await project.PrepareForHostRunAsync(CreateContext(offline: true), TestContext.Current.CancellationToken);

        Assert.True(observedOffline);
        Assert.Contains("--offline", JavaFunctionsProject.MavenArguments(true));
        Assert.DoesNotContain("--offline", JavaFunctionsProject.MavenArguments(false));
    }

    [Fact]
    public async Task Offline_rejects_maven_wrapper_before_it_can_download()
    {
        bool invoked = false;
        JavaFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            invoked = true;
            return Task.FromResult(0);
        });
        project.ResolveMavenCommand = (_, _) => Task.FromResult<string?>(Path.Combine(_projectDir.FullName, "mvnw.cmd"));

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => project.PrepareForHostRunAsync(CreateContext(offline: true), TestContext.Current.CancellationToken));

        Assert.False(invoked);
        Assert.Contains("--no-build", ex.Message);
        Assert.Contains("--offline", ex.Message);
    }

    [Theory]
    [InlineData("mvn.cmd", true)]
    [InlineData("mvnw.CMD", true)]
    [InlineData("build.bat", true)]
    [InlineData("mvn", false)]
    [InlineData("go", false)]
    public void IsBatchScript_DetectsWindowsBatchLaunchers(string fileName, bool expected)
    {
        Assert.Equal(expected, JavaFunctionsProject.IsBatchScript(fileName));
    }

    [Fact]
    public async Task ResolveMavenCommand_FindsWrapperInWorkingDirectoryFileSystem()
    {
        string wrapperName = OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw";
        string wrapperPath = Path.Combine(_projectDir.FullName, wrapperName);
        _fileSystem.AddFile(wrapperPath, string.Empty);
        JavaFunctionsProject project = new(_fileSystem.GetDirectory(_projectDir.FullName), JavaWorkloadTests.Stack);

        string? command = await project.ResolveMavenCommand(_projectDir.FullName, TestContext.Current.CancellationToken);

        Assert.Equal(wrapperPath, command);
    }

    private IDirectory CreateStagedApp(string appName = "app")
    {
        IDirectory dir = _fileSystem.GetDirectory(
            Path.Combine(_projectDir.FullName, "target", "azure-functions", appName));
        _fileSystem.AddFile(dir.GetFile("host.json").FullName, "{}");
        return dir;
    }

    private JavaFunctionsProject CreateProject(Func<string, string, Action<string>, Action<string>, CancellationToken, Task<int>> runner)
        => new(_fileSystem.GetDirectory(_projectDir.FullName), JavaWorkloadTests.Stack)
        {
            ResolveMavenCommand = (_, _) => Task.FromResult<string?>("mvn"),
            RunMavenPackage = (root, command, _, onOut, onErr, token) => runner(root, command, onOut, onErr, token),
        };

    private FunctionsProjectHostRunContext CreateContext(bool skipBuild = false, bool offline = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("java");
        return new(_fileSystem.GetDirectory(_projectDir.FullName), worker,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), skipBuild, offline);
    }

    private sealed class CapturingReporter : IFunctionsReporter
    {
        private readonly List<(string Line, FunctionsReportSeverity Severity)> _logs = [];
        private readonly object _gate = new();

        public IReadOnlyList<(string Line, FunctionsReportSeverity Severity)> Logs
        {
            get
            {
                lock (_gate)
                {
                    return _logs.ToArray();
                }
            }
        }

        public void ReportStatus(string message)
        {
        }

        public void WriteLog(string line, FunctionsReportSeverity severity = FunctionsReportSeverity.Info)
        {
            lock (_gate)
            {
                _logs.Add((line, severity));
            }
        }
    }
}
