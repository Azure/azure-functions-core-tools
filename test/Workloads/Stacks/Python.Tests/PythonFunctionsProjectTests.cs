// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.TestHelpers.Common.IO.InMemoryFileSystem;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;
    private readonly TestFileSystem _fileSystem = new();

    public PythonFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-py-project-" + Guid.NewGuid().ToString("N")));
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
    public async Task PrepareForHostRun_creates_venv_and_installs_requirements()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        string? venvCreatedAt = null;
        string? pipUsed = null;
        string? requirementsUsed = null;

        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                venvCreatedAt = path;
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, pip, req, _, _, _) =>
            {
                pipUsed = pip;
                requirementsUsed = req;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        venvCreatedAt.Should().Be(Path.Combine(_projectDir.FullName, PythonFunctionsProject.DefaultVenvFolderName));
        pipUsed.Should().NotBeNull();
        pipUsed!.Should().Contain(PythonFunctionsProject.DefaultVenvFolderName);
        requirementsUsed.Should().Be(Path.Combine(_projectDir.FullName, "requirements.txt"));
        context.EnvironmentVariables[PythonFunctionsProject.IsolateWorkerDepsEnvVar].Should().Be("1");
    }

    [Fact]
    public async Task PrepareForHostRun_skips_venv_creation_when_already_present()
    {
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, PythonFunctionsProject.DefaultVenvFolderName));
        bool venvCreated = false;
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, _, _, _, _) =>
            {
                venvCreated = true;
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        venvCreated.Should().BeFalse();
    }

    [Fact]
    public async Task PrepareForHostRun_skips_pip_when_no_requirements()
    {
        bool pipRan = false;
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) =>
            {
                pipRan = true;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        pipRan.Should().BeFalse();
    }

    [Fact]
    public async Task PrepareForHostRun_streams_venv_output_to_reporter()
    {
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, onOut, onErr, _) =>
            {
                _fileSystem.AddDirectory(path);
                onOut("created virtual environment");
                onErr("venv warning");
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Info && e.Line == "created virtual environment");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "venv warning");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_venv_failure()
    {
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, _, _, onErr, _) =>
            {
                onErr("python not found");
                return Task.FromResult(1);
            },
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadEnvironmentVariable = _ => null,
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("venv");
        ex.Message.Should().Contain("exit 1");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "python not found");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_pip_failure()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "broken==");
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, onErr, _) =>
            {
                onErr("invalid spec");
                return Task.FromResult(2);
            },
            ReadEnvironmentVariable = _ => null,
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("pip install");
        ex.Message.Should().Contain("exit 2");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "invalid spec");
    }

    [Theory]
    [InlineData("3.10")]
    [InlineData("3.12")]
    [InlineData("3.15")]
    public async Task PrepareForHostRun_sets_worker_executable_path_and_runtime_version(string pythonVersion)
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>(pythonVersion),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        string expectedExe = PythonFunctionsProject.GetVenvExecutablePath(
            Path.Combine(_projectDir.FullName, PythonFunctionsProject.DefaultVenvFolderName),
            "python");

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar].Should().Be(expectedExe);
        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be(pythonVersion);
    }

    [Fact]
    public async Task PrepareForHostRun_rejects_unsupported_python_before_installing_requirements()
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        bool pipInvoked = false;
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) =>
            {
                pipInvoked = true;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.9"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException exception = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default))
            .Should().ThrowAsync<GracefulException>()).Which;

        exception.IsUserError.Should().BeTrue();
        exception.Message.Should().Contain("Python 3.9 is not supported");
        exception.Message.Should().Contain("Python 3.10 or later");
        pipInvoked.Should().BeFalse();
    }

    [Fact]
    public async Task PrepareForHostRun_omits_runtime_version_when_python_version_unreadable()
    {
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>(null),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.ContainsKey(PythonFunctionsProject.WorkerRuntimeVersionEnvVar).Should().BeFalse();
        context.EnvironmentVariables.ContainsKey(PythonFunctionsProject.WorkerExecutablePathEnvVar).Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRun_uses_VIRTUAL_ENV_when_set_and_skips_create()
    {
        string activatedVenv = Path.Combine(_projectDir.FullName, "my-shared-env");
        _fileSystem.AddDirectory(activatedVenv);
        bool venvCreated = false;
        string? pipUsed = null;

        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, _, _, _, _) =>
            {
                venvCreated = true;
                return Task.FromResult(0);
            },
            RunPipInstall = (_, pip, _, _, _, _) =>
            {
                pipUsed = pip;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = name => name == PythonFunctionsProject.VirtualEnvEnvVar ? activatedVenv : null,
        };
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        venvCreated.Should().BeFalse();
        pipUsed.Should().NotBeNull();
        pipUsed!.Should().Contain("my-shared-env");
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar].Should().Contain("my-shared-env");
    }

    [Theory]
    [InlineData("venv")]
    [InlineData("env")]
    [InlineData(".virtualenv")]
    public async Task PrepareForHostRun_reuses_existing_conventional_venv_folder(string folderName)
    {
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, folderName));
        bool venvCreated = false;
        string? pipUsed = null;

        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, _, _, _, _) =>
            {
                venvCreated = true;
                return Task.FromResult(0);
            },
            RunPipInstall = (_, pip, _, _, _, _) =>
            {
                pipUsed = pip;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        venvCreated.Should().BeFalse();
        pipUsed.Should().NotBeNull();
        pipUsed!.Should().Contain(folderName);
    }

    [Theory]
    [InlineData("azure-functions")]
    [InlineData("package @ https://example.com/package.whl")]
    public async Task Offline_fails_before_running_pip_or_creating_venv_when_requirements_exist(string requirement)
    {
        _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "requirements.txt"), requirement);
        bool invoked = false;
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunCreateVenv = (_, _, _, _, _) => { invoked = true; return Task.FromResult(0); },
            RunPipInstall = (_, _, _, _, _, _) => { invoked = true; return Task.FromResult(0); },
        };

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(offline: true), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        invoked.Should().BeFalse();
        ex.Message.Should().Contain("requirements.txt").And.Contain("--offline");
    }

    [Fact]
    public async Task Offline_reuses_local_venv_when_no_requirements_exist()
    {
        string venv = Path.Combine(_projectDir.FullName, ".venv");
        _fileSystem.AddDirectory(venv);
        var project = new PythonFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), PythonWorkloadTests.Stack, _fileSystem)
        {
            RunPipInstall = (_, _, _, _, _, _) => throw new InvalidOperationException("pip must not run"),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext(offline: true);

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(venv, "python"));
    }

    private FunctionsProjectHostRunContext CreateContext(bool offline = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("python");
        return new(_fileSystem.GetDirectory(_projectDir.FullName), worker,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), offline: offline);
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
