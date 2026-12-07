// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.TestHelpers.Common.IO.InMemoryFileSystem;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Go.Tests;

public class GoFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;
    private readonly TestFileSystem _fileSystem;

    public GoFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-go-project-" + Guid.NewGuid().ToString("N")));
        _fileSystem = new(files: null, currentDirectory: _projectDir.FullName);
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
    public async Task PrepareForHostRun_invokes_go_build_to_bin_app()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "go.mod"), "module example.com/myapp\n\ngo 1.24\n");

        string? observedRoot = null;
        string? observedOutput = null;
        GoFunctionsProject project = CreateProject((root, output, _, _, _) =>
        {
            observedRoot = root;
            observedOutput = output;
            return Task.FromResult(0);
        });

        FunctionsProjectHostRunContext context = CreateContext();
        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        string expectedName = OperatingSystem.IsWindows() ? "app.exe" : "app";
        observedRoot.Should().Be(_projectDir.FullName);
        observedOutput.Should().Be(Path.Combine(_projectDir.FullName, "bin", expectedName));
        // StartupDirectory must remain the project root so the host finds host.json
        // and the worker's `defaultExecutablePath = bin/app` resolves correctly.
        context.StartupDirectory.FullName.Should().Be(_projectDir.FullName);
    }

    [Fact]
    public async Task PrepareForHostRun_streams_build_output_to_reporter()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "go.mod"), "module example.com/myapp\n\ngo 1.24\n");

        GoFunctionsProject project = CreateProject((_, _, onOut, onErr, _) =>
        {
            onOut("compiling example.com/myapp");
            onErr("go: warning");
            return Task.FromResult(0);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Info && e.Line == "compiling example.com/myapp");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "go: warning");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_nonzero_exit()
    {
        GoFunctionsProject project = CreateProject((_, _, _, onErr, _) =>
        {
            onErr("compile error");
            return Task.FromResult(1);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("go build");
        ex.Message.Should().Contain("exit 1");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "compile error");
    }

    [Fact]
    public async Task PrepareForHostRun_skips_build_when_SkipBuild()
    {
        bool invoked = false;
        GoFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            invoked = true;
            return Task.FromResult(0);
        });

        FunctionsProjectHostRunContext context = CreateContext(skipBuild: true);
        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        invoked.Should().BeFalse();
        context.StartupDirectory.FullName.Should().Be(_projectDir.FullName);
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_when_go_not_installed()
    {
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.ReadGoVersion = (_, _) => Task.FromResult<(int, int)?>(null);

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("Could not find a Go installation");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_when_go_too_old()
    {
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.ReadGoVersion = (_, _) => Task.FromResult<(int, int)?>((1, 21));

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("Go 1.21 is not supported");
    }

    [Fact]
    public async Task PrepareForHostRun_runs_go_mod_tidy_before_building()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "go.mod"), "module example.com/myapp\n\ngo 1.24\n");

        var calls = new List<string>();
        GoFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            calls.Add("build");
            return Task.FromResult(0);
        });
        project.RunGoModTidy = (root, _, _, _, _) =>
        {
            calls.Add($"tidy:{root}");
            return Task.FromResult(0);
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        calls.Count.Should().Be(2);
        calls[0].Should().Be($"tidy:{_projectDir.FullName}");
        calls[1].Should().Be("build");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_when_tidy_fails()
    {
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.RunGoModTidy = (_, _, _, onErr, _) =>
        {
            onErr("module not found");
            return Task.FromResult(1);
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("go mod tidy");
        ex.Message.Should().Contain("exit 1");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "module not found");
    }

    [Fact]
    public async Task PrepareForHostRun_skips_tidy_when_SkipBuild()
    {
        bool tidyInvoked = false;
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.RunGoModTidy = (_, _, _, _, _) =>
        {
            tidyInvoked = true;
            return Task.FromResult(0);
        };

        await project.PrepareForHostRunAsync(CreateContext(skipBuild: true), TestContext.Current.CancellationToken);

        tidyInvoked.Should().BeFalse();
    }

    [Fact]
    public async Task Offline_is_forwarded_to_all_go_operations()
    {
        var observed = new List<bool>();
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.ReadGoVersion = (offline, _) => { observed.Add(offline); return Task.FromResult<(int, int)?>((1, 24)); };
        project.RunGoModTidy = (_, offline, _, _, _) => { observed.Add(offline); return Task.FromResult(0); };
        project.RunGoBuild = (_, _, offline, _, _, _) => { observed.Add(offline); return Task.FromResult(0); };

        await project.PrepareForHostRunAsync(CreateContext(offline: true), TestContext.Current.CancellationToken);

        observed.Should().Equal(true, true, true);
    }

    [Fact]
    public void Offline_disables_module_vcs_checksum_and_toolchain_downloads()
    {
        var startInfo = new ProcessStartInfo("go");
        startInfo.Environment["GONOPROXY"] = "*";
        GoFunctionsProject.ApplyOfflineEnvironment(startInfo, true);

        startInfo.Environment["GOTOOLCHAIN"].Should().Be("local");
        startInfo.Environment["GOPROXY"].Should().Be("off");
        startInfo.Environment["GONOPROXY"].Should().Be("none");
        startInfo.Environment["GOSUMDB"].Should().Be("off");
        startInfo.Environment["GOVCS"].Should().Be("*:off");
    }

    [Fact]
    public async Task Offline_module_failure_explains_how_to_proceed()
    {
        GoFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromResult(0));
        project.RunGoModTidy = (_, _, _, _, _) => Task.FromResult(1);

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(offline: true), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("modules").And.Contain("--offline");
    }

    private GoFunctionsProject CreateProject(Func<string, string, Action<string>, Action<string>, CancellationToken, Task<int>> runner)
        => new(_fileSystem.GetDirectory(_projectDir.FullName), GoWorkloadTests.Stack)
        {
            RunGoBuild = (root, output, _, onOut, onErr, token) => runner(root, output, onOut, onErr, token),
            ReadGoVersion = (_, _) => Task.FromResult<(int, int)?>((1, 24)),
            RunGoModTidy = (_, _, _, _, _) => Task.FromResult(0),
        };

    private FunctionsProjectHostRunContext CreateContext(bool skipBuild = false, bool offline = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("go");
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
