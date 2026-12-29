// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.IO;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonFunctionsProjectTests : IDisposable
{
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly IDirectory _projectDir;
    private DirectoryInfo? _workerPayload;

    public PythonFunctionsProjectTests()
    {
        _projectDir = _fileSystem.AddDirectory("project");
    }

    public void Dispose() => _workerPayload?.Delete(recursive: true);

    [Fact]
    public async Task PrepareForHostRun_creates_venv_and_installs_requirements()
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        string? venvCreatedAt = null;
        string? pipUsed = null;
        string? requirementsUsed = null;

        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        _projectDir.GetDirectory(PythonFunctionsProject.DefaultVenvFolderName).Create();
        bool venvCreated = false;
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
    public async Task PrepareForHostRun_generic_project_reuses_activated_environment_without_uv()
    {
        WriteProjectFile("pyproject.toml", "[project]\nname = \"app\"\n");
        string activatedVenv = Path.Combine(_projectDir.FullName, "my-shared-env");
        CreateInterpreter(activatedVenv);
        bool venvCreated = false;
        bool uvSyncRan = false;
        bool pipRan = false;
        FunctionsProjectHostRunContext context = CreateContext();

        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            FindUv = () => FakeUvPath,
            RunUvSync = (_, _, _, _, _) =>
            {
                uvSyncRan = true;
                throw new InvalidOperationException("uv sync must not run");
            },
            RunUvExport = (_, _, _, _, _) => throw new InvalidOperationException("uv export must not run"),
            RunCreateVenv = (_, _, _, _, _) =>
            {
                venvCreated = true;
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) =>
            {
                pipRan = true;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.13"),
            ReadEnvironmentVariable = name => name == PythonFunctionsProject.VirtualEnvEnvVar ? activatedVenv : null,
        };

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        uvSyncRan.Should().BeFalse();
        venvCreated.Should().BeFalse();
        pipRan.Should().BeFalse();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(activatedVenv, "python"));
    }

    [Fact]
    public async Task PrepareForHostRun_streams_venv_output_to_reporter()
    {
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("venv");
        ex.Message.Should().Contain("exit 1");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "python not found");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_pip_failure()
    {
        WriteProjectFile("requirements.txt", "broken==");
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("pip install");
        ex.Message.Should().Contain("exit 2");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "invalid spec");
    }

    [Theory]
    [InlineData("3.11")]
    [InlineData("3.12")]
    [InlineData("3.15")]
    public async Task PrepareForHostRun_sets_worker_executable_path_and_runtime_version(string pythonVersion)
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        WriteProjectFile("requirements.txt", "azure-functions");
        bool pipInvoked = false;
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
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
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.10"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException exception = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        exception.IsUserError.Should().BeTrue();
        exception.Message.Should().Contain("Python 3.10 is not supported");
        exception.Message.Should().Contain("Python 3.11 or later");
        pipInvoked.Should().BeFalse();
    }

    [Fact]
    public async Task PrepareForHostRun_rejects_python_below_minimum_even_when_worker_payload_ships_it()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(DefaultRid, "3.10", "3.13");
        PythonFunctionsProject project = CreateUvProject();
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.10");
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("Python 3.10 is not supported").And.Contain("(supported: 3.13)");
    }

    [Fact]
    public async Task PrepareForHostRun_omits_runtime_version_when_python_version_unreadable()
    {
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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

        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        WriteProjectFile("requirements.txt", "azure-functions");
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
        _projectDir.GetDirectory(folderName).Create();
        bool venvCreated = false;
        string? pipUsed = null;

        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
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
        WriteProjectFile("requirements.txt", "azure-functions");

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        venvCreated.Should().BeFalse();
        pipUsed.Should().NotBeNull();
        pipUsed!.Should().Contain(folderName);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_project_runs_sync_and_never_uses_pip()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string? syncRoot = null;
        string? syncUv = null;
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvSync = (root, uv, _, _, _) =>
        {
            syncRoot = root;
            syncUv = uv;
            return Task.FromResult(0);
        };
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        syncRoot.Should().Be(_projectDir.FullName);
        syncUv.Should().Be(FakeUvPath);
        context.EnvironmentVariables[PythonFunctionsProject.IsolateWorkerDepsEnvVar].Should().Be("1");
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_sync_failure_throws_graceful_with_hint()
    {
        CreateUvProjectFiles();
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvSync = (_, _, _, onErr, _) =>
        {
            onErr("No solution found when resolving dependencies");
            return Task.FromResult(1);
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("'uv sync' failed (exit 1)");
        ex.Message.Should().Contain($"Run 'uv sync' in {_projectDir.FullName}");
        reporter.Logs.Should().Contain(e => e.Line == "No solution found when resolving dependencies");
    }

    [Theory]
    [InlineData("custom-env")]
    [InlineData(null)]
    public async Task PrepareForHostRun_uv_uses_UV_PROJECT_ENVIRONMENT(string? relative)
    {
        CreateUvProjectFiles();
        string envPath = relative is null
            ? Path.Combine(_projectDir.FullName, "abs-env")
            : Path.Combine(_projectDir.FullName, relative);
        CreateInterpreter(envPath);
        string configured = relative ?? envPath;
        PythonFunctionsProject project = CreateUvProject();
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.UvProjectEnvironmentEnvVar ? configured : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(envPath, "python"));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_ignores_VIRTUAL_ENV()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string other = Path.Combine(_projectDir.FullName, "other-env");
        CreateInterpreter(other);
        PythonFunctionsProject project = CreateUvProject();
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.VirtualEnvEnvVar ? other : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_missing_with_hashed_requirements_uses_hash_enforced_pip()
    {
        CreateUvProjectFiles();
        WriteProjectFile("requirements.txt",
            PythonFunctionsProject.UvExportHeader + "\nazure-functions==1.24.0 --hash=sha256:abc\n");
        IReadOnlyList<string>? installArguments = null;
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            FindUv = () => null,
            RunUvSync = (_, _, _, _, _) => throw new InvalidOperationException("uv sync must not run"),
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipProcess = (_, _, arguments, _, _, _) =>
            {
                installArguments = arguments;
                return Task.FromResult(0);
            },
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.12"),
            ReadEnvironmentVariable = _ => null,
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        installArguments.Should().Contain("--require-hashes");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Warning
            && e.Line.Contains("uv was not found") && e.Line.Contains(PythonFunctionsProject.UvInstallUrl));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_missing_with_local_directory_requirement_fails_before_pip_fallback()
    {
        PythonFunctionsProject project = CreatePipFallbackProject(DefaultEnvPath);
        WriteProjectFile("requirements.txt", PythonFunctionsProject.UvExportHeader + "\n../local-dep\n");
        project.RunPipProcess = (_, _, _, _, _, _) => throw new InvalidOperationException("pip must not run");
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException exception = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        exception.Message.Should().Contain("local directory dependencies")
            .And.Contain("hashable artifacts")
            .And.Contain(PythonFunctionsProject.UvInstallUrl);
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task PrepareForHostRun_uv_missing_installs_with_existing_venv_python(int probeExitCode)
    {
        PythonFunctionsProject project = CreatePipFallbackProject(DefaultEnvPath);
        string expectedPython = PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var commands = new List<IReadOnlyList<string>>();
        project.RunPipProcess = (root, python, args, _, _, token) =>
        {
            root.Should().Be(_projectDir.FullName);
            python.Should().Be(expectedPython);
            token.Should().Be(cancellationToken);
            commands.Add(args);
            return Task.FromResult(args[1] == "-c" ? probeExitCode : 0);
        };
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, cancellationToken);

        commands.Should().HaveCount(probeExitCode == 0 ? 2 : 3);
        commands[0].Take(2).Should().Equal("-I", "-c");
        commands[0][^1].Should().Be(DefaultEnvPath);
        if (probeExitCode != 0)
        {
            commands[1].Should().Equal("-I", "-m", "ensurepip");
        }

        commands[^1].Should().Equal("-I", "-m", "pip", "install", "--require-hashes", "-r", Requirements.FullName);
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar].Should().Be(expectedPython);
    }

    [Theory]
    [InlineData(-1, false, "Could not verify the virtual environment", "probe")]
    [InlineData(10, false, "Could not bootstrap pip with ensurepip", "probe,ensurepip")]
    [InlineData(10, true, "pip is missing", "probe")]
    [InlineData(0, false, "pip install", "probe,pip")]
    public async Task PrepareForHostRun_uv_missing_reports_pip_fallback_failure_without_retry(
        int probeExitCode, bool activateExternalVenv, string expectedMessage, string expectedCommands)
    {
        string envPath = activateExternalVenv ? Path.Combine(_projectDir.FullName, "shared-env") : DefaultEnvPath;
        PythonFunctionsProject project = CreatePipFallbackProject(envPath);
        project.ReadEnvironmentVariable = name =>
            activateExternalVenv && name == PythonFunctionsProject.VirtualEnvEnvVar ? envPath : null;
        string expectedPython = PythonFunctionsProject.GetVenvExecutablePath(envPath, "python");
        var commands = new List<string>();
        project.RunPipProcess = (_, python, args, _, _, _) =>
        {
            python.Should().Be(expectedPython);
            bool isProbe = args[1] == "-c";
            commands.Add(isProbe ? "probe" : args[2]);
            return Task.FromResult(isProbe ? probeExitCode : 2);
        };
        FunctionsProjectHostRunContext context = CreateContext();

        Func<Task> act = () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        GracefulException ex = (await act.Should().ThrowAsync<GracefulException>()).Which;
        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain(expectedMessage).And.Contain(envPath);
        commands.Should().Equal(expectedCommands.Split(','));
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_missing_without_requirements_throws()
    {
        CreateUvProjectFiles();
        PythonFunctionsProject project = CreateUvProject();
        project.FindUv = () => null;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("uv was not found on PATH");
        ex.Message.Should().Contain(PythonFunctionsProject.UvInstallUrl);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("[project]\nname = \"app\"\n\n[tool.uv]\nmanaged = false\n", true)]
    [InlineData("[project]\nname = \"app\"\n\n[tool.uv.pip]\nindex-url = \"https://example.test/simple\"\n", false)]
    public async Task PrepareForHostRun_pip_project_with_uv_available_never_calls_uv(string? pyProject, bool hasUvLock)
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        if (pyProject is not null)
        {
            WriteProjectFile("pyproject.toml", pyProject);
        }

        if (hasUvLock)
        {
            WriteProjectFile("uv.lock", "version = 1");
        }

        bool pipRan = false;
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            FindUv = () => FakeUvPath,
            RunUvSync = (_, _, _, _, _) => throw new InvalidOperationException("uv sync must not run"),
            RunUvExport = (_, _, _, _, _) => throw new InvalidOperationException("uv export must not run"),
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
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.12"),
            ReadEnvironmentVariable = _ => null,
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        pipRan.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRun_uv_missing_interpreter_throws_with_path()
    {
        CreateUvProjectFiles();
        IDirectory emptyEnv = _projectDir.GetDirectory("empty-env");
        emptyEnv.Create();
        PythonFunctionsProject project = CreateUvProject();
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.UvProjectEnvironmentEnvVar ? emptyEnv.FullName : null;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain($"No Python interpreter found at {PythonFunctionsProject.GetVenvExecutablePath(emptyEnv.FullName, "python")}");
        ex.Message.Should().Contain(PythonFunctionsProject.UvProjectEnvironmentEnvVar);
    }

    [Fact]
    public async Task PrepareForHostRun_python_below_fallback_range_throws_with_pin_hint()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.9");

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain($"Python 3.9 is not supported by the Azure Functions Python worker on {DefaultRid}");
        ex.Message.Should().Contain("uv python pin 3.14");
    }

    [Fact]
    public async Task PrepareForHostRun_python_unsupported_on_win_arm64_throws_with_platform_pin_hint()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.GetRuntimeIdentifier = () => "win-arm64";

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("Python 3.13 is not supported by the Azure Functions Python worker on win-arm64 (supported: 3.15)");
        ex.Message.Should().Contain("uv python pin 3.15");
    }

    [Fact]
    public async Task PrepareForHostRun_pip_project_rejects_worker_unsupported_python_before_install()
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        string workerDir = CreateWorkerPayload("win-arm64", "3.15");
        PythonFunctionsProject project = new(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => "win-arm64",
            RunCreateVenv = (_, path, _, _, _) =>
            {
                _fileSystem.AddDirectory(path);
                return Task.FromResult(0);
            },
            RunPipInstall = (_, _, _, _, _, _) => throw new InvalidOperationException("pip install must not run"),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.13"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        GracefulException exception = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        exception.Message.Should().Contain("Python 3.13 is not supported").And.Contain("(supported: 3.15)");
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Fact]
    public async Task PrepareForHostRun_python_315_on_win_arm64_is_supported()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.GetRuntimeIdentifier = () => "win-arm64";
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.15");
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.15");
    }

    [Fact]
    public async Task PrepareForHostRun_worker_payload_versions_override_fallback_table()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload("win-arm64", "3.15");
        PythonFunctionsProject project = CreateUvProject();
        project.GetRuntimeIdentifier = () => "win-arm64";
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.16");
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        // Above the fallback table this would only warn; a readable payload is authoritative.
        ex.Message.Should().Contain("Python 3.16 is not supported").And.Contain("(supported: 3.15)");
    }

    [Fact]
    public async Task PrepareForHostRun_worker_payload_enumeration_propagates_unrelated_errors()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        var failure = new InvalidOperationException("Unexpected enumeration failure");
        project.EnumerateWorkerVersionDirectories = _ => throw failure;
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = CreateWorkerPayload(DefaultRid);

        InvalidOperationException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<InvalidOperationException>()).Which;

        error.Should().BeSameAs(failure);
    }

    [Theory]
    [InlineData(false, "linux-x64", "3.13", "3.12")]
    [InlineData(true, "linux-x64", "3.13", "3.12")]
    [InlineData(true, "win-arm64", "3.15", "3.16")]
    public async Task PrepareForHostRun_inaccessible_worker_payload_uses_full_platform_fallback(
        bool disappearsMidEnumeration, string rid, string pythonVersion, string partialVersion)
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(rid, partialVersion);
        PythonFunctionsProject project = CreateUvProject();
        project.GetRuntimeIdentifier = () => rid;
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>(pythonVersion);
        project.EnumerateWorkerVersionDirectories = disappearsMidEnumeration
            ? EnumerateThenDisappear
            : _ => throw new UnauthorizedAccessException("Worker directory is inaccessible");
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be(pythonVersion);

        IEnumerable<string> EnumerateThenDisappear(string directory)
        {
            yield return Path.Combine(directory, partialVersion);
            throw new DirectoryNotFoundException("Worker directory disappeared mid-enumeration");
        }
    }

    [Fact]
    public async Task PrepareForHostRun_disappearing_worker_version_during_probe_uses_full_platform_fallback()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(DefaultRid, "3.12");
        string missingVersion = Path.Combine(workerDir, "3.14");
        PythonFunctionsProject project = CreateUvProject();
        project.EnumerateWorkerVersionDirectories = _ => [Path.Combine(workerDir, "3.12"), missingVersion];
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.13");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareForHostRun_failed_worker_file_probe_discards_valid_versions_already_found(bool accessDenied)
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(DefaultRid, "3.12", "3.14");
        string readableVersion = Path.Combine(workerDir, "3.12");
        string failingVersion = Path.Combine(workerDir, "3.14");
        List<string> probedPaths = [];
        PythonFunctionsProject project = CreateUvProject();
        project.EnumerateWorkerVersionDirectories = _ => [readableVersion, failingVersion];
        project.ReadWorkerPayloadAttributes = path =>
        {
            probedPaths.Add(path);
            return path.StartsWith(failingVersion, StringComparison.Ordinal)
                ? throw (accessDenied ? new UnauthorizedAccessException("Cannot access worker file") : new IOException("Cannot stat worker file"))
                : File.GetAttributes(path);
        };
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        (string os, string architecture) = PythonSupportedVersions.GetWorkerPlatform(DefaultRid);
        probedPaths.Should().Equal(
            Path.Combine(readableVersion, os, architecture, "worker.py"),
            Path.Combine(failingVersion, os, architecture, "worker.py"));
        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.13");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareForHostRun_missing_worker_file_does_not_invalidate_other_versions(bool platformDirectoryExists)
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(DefaultRid, "3.12");
        string versionDirectory = Path.Combine(workerDir, "3.14");
        (string os, string architecture) = PythonSupportedVersions.GetWorkerPlatform(DefaultRid);
        Directory.CreateDirectory(platformDirectoryExists ? Path.Combine(versionDirectory, os, architecture) : versionDirectory);
        PythonFunctionsProject project = CreateUvProject();
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        GracefulException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.Message.Should().Contain("Python 3.13 is not supported").And.Contain("(supported: 3.12)");
    }

    [Fact]
    public async Task PrepareForHostRun_worker_payload_versions_accept_listed_version()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        string workerDir = CreateWorkerPayload(DefaultRid, "3.12", "3.17");
        PythonFunctionsProject project = CreateUvProject();
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.17");
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.17");
        reporter.Logs.Should().NotContain(e => e.Severity == FunctionsReportSeverity.Warning);
    }

    [Fact]
    public async Task PrepareForHostRun_pip_project_gets_platform_version_check()
    {
        WriteProjectFile("requirements.txt", "azure-functions\n");
        CreateInterpreter(DefaultEnvPath);
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => "win-arm64",
            FindUv = () => null,
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.13"),
            ReadEnvironmentVariable = _ => null,
        };

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("on win-arm64").And.Contain("Recreate the virtual environment");
    }

    [Fact]
    public async Task PrepareForHostRun_python_above_fallback_table_warns_and_continues()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.16");
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.16");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Warning && e.Line.Contains("Python 3.16 is newer"));
    }

    [Fact]
    public async Task PrepareForHostRun_python_version_unreadable_warns()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>(null);
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.ContainsKey(PythonFunctionsProject.WorkerRuntimeVersionEnvVar).Should().BeFalse();
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Warning && e.Line.Contains("Could not determine the Python version"));
    }

    [Fact]
    public async Task PrepareForHostRun_supported_python_version_produces_no_warning()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.13");
        reporter.Logs.Should().NotContain(e => e.Severity == FunctionsReportSeverity.Warning);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_writes_missing_requirements()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject(exportOutput: ExportContent);

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(ExportContent);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_overwrites_uv_generated_file_when_changed()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        WriteProjectFile("requirements.txt", PythonFunctionsProject.UvExportHeader + " via the following command:\nold==1.0\n");
        PythonFunctionsProject project = CreateUvProject(exportOutput: ExportContent);

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(ExportContent);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_does_not_rewrite_identical_file()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-py-export-");
        try
        {
            // The in-memory backend updates the timestamp when a writable stream closes, even without a write.
            string path = Path.Combine(root.FullName, "requirements.txt");
            File.WriteAllText(path, ExportContent);
            DateTime stamp = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, stamp);
            IFile requirements = Substitute.For<IFile>();
            requirements.Exists.Returns(true);
            requirements.Open(Arg.Any<FileStreamOptions>()).Returns(call => File.Open(path, call.Arg<FileStreamOptions>()));
            IDirectory directory = Substitute.For<IDirectory>();
            directory.FileSystem.Returns(_fileSystem);
            directory.FullName.Returns(_projectDir.FullName);
            directory.Parent.Returns(_projectDir.Parent);
            directory.GetFile(Arg.Any<string>()).Returns(call => _projectDir.GetFile(call.Arg<string>()));
            directory.GetFile("requirements.txt").Returns(requirements);
            PythonFunctionsProject project = CreateUvProject(exportOutput: ExportContent, directory: directory);

            await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

            requirements.Received().Open(Arg.Is<FileStreamOptions>(options => options.Access == FileAccess.ReadWrite));
            File.GetLastWriteTimeUtc(path).Should().Be(stamp);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_leaves_user_authored_file_and_warns()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        const string userContent = "# my pins\nazure-functions==1.0\n";
        WriteProjectFile("requirements.txt", userContent);
        bool exportRan = false;
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvExport = (_, _, _, _, _) =>
        {
            exportRan = true;
            return Task.FromResult((0, ExportContent));
        };
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        exportRan.Should().BeFalse();
        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(userContent);
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Warning && e.Line.Contains("was not generated by uv"));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_does_not_overwrite_file_created_during_export()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        const string userContent = "# authored while uv export was running\nazure-functions==1.0\n";
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvExport = (_, _, _, _, _) =>
        {
            WriteProjectFile("requirements.txt", userContent);
            return Task.FromResult((0, ExportContent));
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(userContent);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_failure_stops_startup()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvExport = (_, _, _, _, _) => Task.FromResult((2, string.Empty));
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException exception = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        Requirements.Exists.Should().BeFalse();
        exception.Message.Should().Contain("'uv export' failed (exit 2)");
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_requests_non_editable_project_output()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvExport = (workingDirectory, _, arguments, _, _) =>
        {
            workingDirectory.Should().Be(_projectDir.FullName);
            arguments.Should().Contain("--no-editable");
            arguments.Should().Contain("--no-emit-project");
            arguments.Should().NotContain("--no-hashes");
            arguments.Should().ContainInOrder("--directory", ".", "--project", ".");
            arguments.Should().NotContain(argument => Path.IsPathRooted(argument));
            return Task.FromResult((0, ExportContent));
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);
        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Contain("--hash=sha256:");
    }

    [Fact]
    public async Task PrepareForHostRun_uv_export_replaces_absolute_project_header_once()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        const string dependencies = "azure-functions==1.24.0 --hash=sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n";
        string otherMachine = Path.Combine(Path.GetTempPath(), "other-machine", "app");
        WriteProjectFile("requirements.txt", $"{PythonFunctionsProject.UvExportHeader} via the following command:\n#    uv export --frozen --project {otherMachine}\n{dependencies}");
        int exports = 0;
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvExport = (_, _, arguments, _, _) =>
        {
            exports++;
            return Task.FromResult((0, $"{PythonFunctionsProject.UvExportHeader} via the following command:\n#    uv {string.Join(' ', arguments)}\n{dependencies}"));
        };

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);
        string migrated = await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken);
        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        exports.Should().Be(2);
        migrated.Should().Contain("--directory . --project .").And.NotContain(otherMachine).And.NotContain(_projectDir.FullName).And.EndWith(dependencies);
        (await Requirements.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(migrated);
    }

    [Fact]
    public async Task PrepareForHostRun_uv_local_directory_export_does_not_create_pip_requirements_or_fail_uv_sync()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        const string output = PythonFunctionsProject.UvExportHeader + "\n../local-dep\n";
        PythonFunctionsProject project = CreateUvProject(exportOutput: output);
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        Requirements.Exists.Should().BeFalse();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"));
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Warning
            && e.Line.Contains("local directory dependency")
            && e.Line.Contains("hashable artifacts"));
    }

    [Fact]
    public async Task PrepareForHostRun_uv_local_directory_export_removes_stale_generated_requirements()
    {
        CreateUvProjectFiles();
        CreateInterpreter(DefaultEnvPath);
        WriteProjectFile("requirements.txt", ExportContent);
        PythonFunctionsProject project = CreateUvProject(
            exportOutput: PythonFunctionsProject.UvExportHeader + "\n../local-dep\n");

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        Requirements.Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData("apps/function-app", "./apps/function-app/", false, null)]
    [InlineData("apps/function-app", "apps/*", true, null)]
    [InlineData("apps/serverless/function-app", "apps/**/function-[ax]p?", false, "project-env")]
    [InlineData("apps/function-app", "apps/**/function-[!x]p?", false, null)]
    public async Task PrepareForHostRun_rejects_uv_workspace_members_before_preparation(
        string appRelativePath, string pattern, bool staleVenv, string? relativeEnvironment)
    {
        IDirectory app = CreateWorkspaceApp(appRelativePath, $"members = [ '{pattern}' ]");
        IDirectory appVenv = app.GetDirectory(".venv");
        if (staleVenv)
        {
            CreateInterpreter(appVenv.FullName);
        }

        PythonFunctionsProject project = CreatePreflightOnlyProject(app);
        project.ReadEnvironmentVariable = name =>
            name == PythonFunctionsProject.UvProjectEnvironmentEnvVar ? relativeEnvironment : null;
        FunctionsProjectHostRunContext context = CreateContext(app);

        GracefulException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("non-root member").And.Contain(app.FullName).And.Contain(_projectDir.FullName)
            .And.Contain("independent uv project").And.Contain("explicitly exclude");
        appVenv.Exists.Should().Be(staleVenv);
        app.GetFile("requirements.txt").Exists.Should().BeFalse();
        context.EnvironmentVariables.Keys.Should().Equal("FUNCTIONS_WORKER_RUNTIME");
    }

    [Theory]
    [InlineData("[tool.uv]\nworkspace.members = ['apps/*']", "apps/function-app", "project = { name = 'function-app', version = '0.1.0' }")]
    [InlineData("[tool.uv]\nworkspace = { members = ['apps/*'], exclude = ['apps/excluded'] }", "apps/function-app", "project = { name = 'function-app', version = '0.1.0' }")]
    [InlineData("tool = { uv = { workspace.members = [\"apps/func\\u0074ion#app\"] } }", "apps/function#app", "project = { name = 'function-app', version = '0.1.0' }")]
    [InlineData("[tool.uv]\nworkspace.members = ['apps/*']", "apps/function-app", "project.name = 'function-app'\nproject.version = '0.1.0'")]
    public async Task PrepareForHostRun_rejects_members_declared_with_equivalent_workspace_keys(
        string workspaceManifest, string memberPath, string projectManifest)
    {
        IDirectory app = CreateWorkspaceApp(memberPath, string.Empty);
        WriteProjectFile("pyproject.toml", workspaceManifest);
        _fileSystem.AddFile(app.GetFile("pyproject.toml").FullName, projectManifest);
        PythonFunctionsProject project = CreatePreflightOnlyProject(app);
        FunctionsProjectHostRunContext context = CreateContext(app);

        GracefulException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.Message.Should().Contain("non-root member").And.Contain(app.FullName);
        context.EnvironmentVariables.Keys.Should().Equal("FUNCTIONS_WORKER_RUNTIME");
    }

    [Theory]
    [InlineData("apps/function-app", "members = ['apps/*']\nexclude = [\n  'apps/function-*', # explicitly excluded\n]\n", false)]
    [InlineData("apps/serverless/function-app", "members = ['apps/**']\nexclude = ['apps/*-app']", false)]
    [InlineData("apps/serverless/function-app", "members = ['apps/*']", false)]
    [InlineData("apps/function-app", "members = ['apps/other-*']", false)]
    [InlineData("apps/function-app", "members = ['apps/*']", true)]
    public async Task PrepareForHostRun_nonmembers_keep_their_own_uv_environment(
        string appRelativePath, string workspaceSettings, bool interveningProject)
    {
        IDirectory app = CreateWorkspaceApp(appRelativePath, workspaceSettings);
        if (interveningProject)
        {
            _fileSystem.AddFile(app.Parent!.GetFile("pyproject.toml").FullName, "[project]\nname = 'intermediate'");
        }

        _fileSystem.AddEmptyFile(app.GetFile("uv.lock").FullName);
        string environment = Path.Combine(app.FullName, "project-env");
        CreateInterpreter(environment);
        string? syncRoot = null;
        PythonFunctionsProject project = CreateUvProject(directory: app);
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.UvProjectEnvironmentEnvVar ? "project-env" : null;
        project.RunUvSync = (root, _, _, _, _) =>
        {
            syncRoot = root;
            return Task.FromResult(0);
        };
        FunctionsProjectHostRunContext context = CreateContext(app);

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        syncRoot.Should().Be(app.FullName);
        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(environment, "python"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PrepareForHostRun_unreadable_project_manifest_stops_before_preparation(bool hasUvLock, bool failsAfterReading)
    {
        string manifest = WriteProjectFile("pyproject.toml", "[tool.uv]\nmanaged = false").FullName;
        if (hasUvLock)
        {
            WriteProjectFile("uv.lock", string.Empty);
        }

        Exception failure = failsAfterReading
            ? new FileNotFoundException("Manifest disappeared during read", manifest)
            : new UnauthorizedAccessException("Manifest is inaccessible");
        var detector = new PythonPackageManagerDetector(_ => failsAfterReading
            ? new FailingManifestReader(failure, "[tool.uv]", "managed = false")
            : throw failure);
        var stack = new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, detector);
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir, stack);
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.InnerException.Should().BeSameAs(failure);
        error.Message.Should().Contain(manifest).And.Contain("Restore access").And.Contain("retry");
        context.EnvironmentVariables.Keys.Should().Equal("FUNCTIONS_WORKER_RUNTIME");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareForHostRun_unreadable_workspace_manifest_stops_before_preparation(bool failsAfterReading)
    {
        IDirectory app = CreateWorkspaceApp("apps/function-app", "members = ['apps/*']");
        string manifest = _projectDir.GetFile("pyproject.toml").FullName;
        var failure = new IOException("Workspace manifest could not be read");
        var detector = new PythonPackageManagerDetector(file => file.FullName == manifest
            ? failsAfterReading
                ? new FailingManifestReader(failure, "[tool.uv.workspace]", "members = ['apps/*']")
                : throw failure
            : new StreamReader(file.OpenRead()));
        var stack = new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, detector);
        PythonFunctionsProject project = CreatePreflightOnlyProject(app, stack);
        FunctionsProjectHostRunContext context = CreateContext(app);

        GracefulException error = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.InnerException.Should().BeSameAs(failure);
        error.Message.Should().Contain(manifest).And.Contain("Restore access").And.Contain("retry");
        context.EnvironmentVariables.Keys.Should().Equal("FUNCTIONS_WORKER_RUNTIME");
    }

    [Fact]
    public async Task PrepareForHostRun_queries_stack_attributes_for_each_run()
    {
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        stack.GetProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<PythonProjectAttributes>(new PythonProjectAttributes(PythonPackageManager.Uv, false)));
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreateUvProject(stack: stack);
        using CancellationTokenSource cancellation = new();
        int syncs = 0;
        project.RunUvSync = (_, _, _, _, token) =>
        {
            token.Should().Be(cancellation.Token);
            syncs++;
            return Task.FromResult(0);
        };

        await project.PrepareForHostRunAsync(CreateContext(), cancellation.Token);
        await project.PrepareForHostRunAsync(CreateContext(), cancellation.Token);

        syncs.Should().Be(2);
        await stack.Received(2).GetProjectAttributesAsync(
            Arg.Is<IDirectory>(directory => directory.FullName == _projectDir.FullName), cancellation.Token);
    }

    [Fact]
    public async Task PrepareForHostRun_unreadable_programming_model_stops_before_preparation()
    {
        ProjectAttributeResolutionException failure = new("Cannot read the Python entry point.", new IOException());
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        stack.GetProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromException<PythonProjectAttributes>(failure));
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir, stack);
        FunctionsProjectHostRunContext context = CreateContext();

        GracefulException error = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.InnerException.Should().BeSameAs(failure);
        error.Message.Should().Be(failure.Message);
        context.EnvironmentVariables.Keys.Should().Equal("FUNCTIONS_WORKER_RUNTIME");
    }

    [Fact]
    public async Task PrepareForHostRun_rejects_workspace_members_from_stack_attributes()
    {
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        stack.GetProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<PythonProjectAttributes>(new PythonProjectAttributes(null, true)));
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir, stack);

        GracefulException error = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("non-root member").And.Contain(_projectDir.FullName);
    }

    private const string FakeUvPath = "/fake/uv";

    private const string DefaultRid = "linux-x64";

    private const string ExportContent = PythonFunctionsProject.UvExportHeader + " via the following command:\n#    uv export --frozen\nazure-functions==1.24.0 --hash=sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n";

    private string DefaultEnvPath => Path.Combine(_projectDir.FullName, PythonFunctionsProject.DefaultVenvFolderName);

    private IFile Requirements => _projectDir.GetFile("requirements.txt");

    private IFile WriteProjectFile(string name, string content) => _fileSystem.AddFile(_projectDir.GetFile(name).FullName, content);

    private void CreateUvProjectFiles()
    {
        WriteProjectFile("pyproject.toml", "[project]\nname = \"app\"\n");
        WriteProjectFile("uv.lock", "version = 1\n");
    }

    private IDirectory CreateWorkspaceApp(string appRelativePath, string workspaceSettings)
    {
        IDirectory app = _projectDir.GetDirectory(appRelativePath);
        WriteProjectFile("pyproject.toml", $"[tool.uv.workspace]\n{workspaceSettings}\n");
        // No local uv marker: workspace members are often managed only by the outer workspace.
        _fileSystem.AddFile(app.GetFile("pyproject.toml").FullName, "[project]\nname = 'function-app'\n");
        return app;
    }

    private static PythonFunctionsProject CreatePreflightOnlyProject(IDirectory directory, PythonProjectStack? stack = null)
        => new(directory, stack ?? PythonWorkloadTests.Stack, new(), new(), new())
        {
            FindUv = () => throw new InvalidOperationException("Preparation must stop before looking up uv"),
            RunCreateVenv = (_, _, _, _, _) => throw new InvalidOperationException("Preparation must not create a venv"),
            RunUvSync = (_, _, _, _, _) => throw new InvalidOperationException("Preparation must not sync with uv"),
            RunUvExport = (_, _, _, _, _) => throw new InvalidOperationException("Preparation must not export requirements"),
            RunPipInstall = (_, _, _, _, _, _) => throw new InvalidOperationException("Preparation must not install with pip"),
            RunPipProcess = (_, _, _, _, _, _) => throw new InvalidOperationException("Preparation must not probe or bootstrap pip"),
            ReadPythonVersion = (_, _) => throw new InvalidOperationException("Preparation must not inspect an interpreter"),
        };

    private PythonFunctionsProject CreatePipFallbackProject(string envPath)
    {
        CreateUvProjectFiles();
        WriteProjectFile("requirements.txt", string.Empty);
        CreateInterpreter(envPath);
        return new(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            FindUv = () => null,
            RunCreateVenv = (_, _, _, _, _) => throw new InvalidOperationException("The selected venv must not be recreated"),
            RunUvSync = (_, _, _, _, _) => throw new InvalidOperationException("uv sync must not run"),
            RunUvExport = (_, _, _, _, _) => throw new InvalidOperationException("uv export must not run"),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.13"),
            ReadEnvironmentVariable = _ => null,
        };
    }

    private void CreateInterpreter(string envPath)
    {
        string python = PythonFunctionsProject.GetVenvExecutablePath(envPath, "python");
        _fileSystem.AddEmptyFile(python);
    }

    // Lays out `<version>/<os>/<architecture>/worker.py` the way the host expects, plus a decoy folder.
    private string CreateWorkerPayload(string rid, params string[] versions)
    {
        string workerDir = (_workerPayload ??= Directory.CreateTempSubdirectory("func-py-worker-")).FullName;
        (string os, string architecture) = PythonSupportedVersions.GetWorkerPlatform(rid);
        foreach (string version in versions)
        {
            string dir = Directory.CreateDirectory(Path.Combine(workerDir, version, os, architecture)).FullName;
            File.WriteAllText(Path.Combine(dir, "worker.py"), string.Empty);
        }

        Directory.CreateDirectory(Path.Combine(workerDir, "3.11", "OTHER", "X64"));
        return workerDir;
    }

    // uv-mode project whose pip/venv seams fail the test if invoked.
    private PythonFunctionsProject CreateUvProject(string exportOutput = "", IDirectory? directory = null, PythonProjectStack? stack = null)
        => new(directory ?? _projectDir, stack ?? PythonWorkloadTests.Stack, new(), new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            FindUv = () => FakeUvPath,
            RunUvSync = (_, _, _, _, _) => Task.FromResult(0),
            RunUvExport = (_, _, _, _, _) => Task.FromResult((0, exportOutput)),
            RunCreateVenv = (_, _, _, _, _) => throw new InvalidOperationException("venv must not be created for uv projects"),
            RunPipInstall = (_, _, _, _, _, _) => throw new InvalidOperationException("pip must not run for uv projects"),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.13"),
            ReadEnvironmentVariable = _ => null,
        };

    [Theory]
    [InlineData(false, "azure-functions")]
    [InlineData(true, "package @ https://example.com/package.whl")]
    public async Task Offline_reuses_existing_venv_without_syncing_requirements(bool activateVenv, string requirement)
    {
        WriteProjectFile("requirements.txt", requirement);
        CreateInterpreter(DefaultEnvPath);
        string envPath = DefaultEnvPath;
        if (activateVenv)
        {
            envPath = Path.Combine(_projectDir.FullName, "custom-env");
            CreateInterpreter(envPath);
        }

        string python = PythonFunctionsProject.GetVenvExecutablePath(envPath, "python");
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir);
        project.GetRuntimeIdentifier = () => DefaultRid;
        project.ReadEnvironmentVariable = name => activateVenv && name == PythonFunctionsProject.VirtualEnvEnvVar ? envPath : null;
        project.ReadPythonVersion = (path, _) => Task.FromResult<string?>(path == python ? "3.13" : null);
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext(offline: true);
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar].Should().Be(python);
        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.13");
        reporter.Logs.Should().Contain(log => log.Line.Contains("Skipped Python dependency synchronization") && log.Line.Contains("--offline"));
    }

    [Fact]
    public async Task Offline_requires_existing_venv_when_requirements_exist()
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir);
        project.ReadEnvironmentVariable = _ => null;
        FunctionsProjectHostRunContext context = CreateContext(offline: true);

        GracefulException ex = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("existing Python virtual environment").And.Contain("'azfunc run' without --offline");
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Offline_rejects_venv_without_usable_interpreter(bool interpreterExists)
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        _fileSystem.AddDirectory(DefaultEnvPath);
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir);
        project.ReadEnvironmentVariable = _ => null;
        if (interpreterExists)
        {
            CreateInterpreter(DefaultEnvPath);
            project.ReadPythonVersion = (_, _) => Task.FromResult<string?>(null);
        }

        FunctionsProjectHostRunContext context = CreateContext(offline: true);

        GracefulException ex = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"))
            .And.Contain("'azfunc run' without --offline");
        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.WorkerExecutablePathEnvVar);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Offline_uv_project_fails_before_sync_or_export_even_with_no_build(bool skipBuild)
    {
        CreateUvProjectFiles();
        PythonFunctionsProject project = CreateUvProject();
        project.RunUvSync = (_, _, _, _, _) => throw new InvalidOperationException("uv sync must not run");
        project.RunUvExport = (_, _, _, _, _) => throw new InvalidOperationException("uv export must not run");

        GracefulException ex = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(CreateContext(offline: true, skipBuild: skipBuild), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("uv").And.Contain("--offline");
    }

    [Fact]
    public async Task Offline_uv_fallback_fails_even_with_existing_venv()
    {
        CreateUvProjectFiles();
        WriteProjectFile("requirements.txt", "azure-functions");
        CreateInterpreter(DefaultEnvPath);
        PythonFunctionsProject project = CreatePreflightOnlyProject(_projectDir);
        project.FindUv = () => null;
        project.ReadEnvironmentVariable = _ => null;

        GracefulException ex = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(CreateContext(offline: true), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("requirements.txt").And.Contain("--offline");
    }

    [Fact]
    public async Task Offline_reuses_local_venv_when_no_requirements_exist()
    {
        IDirectory venv = _projectDir.GetDirectory(".venv");
        venv.Create();
        var project = new PythonFunctionsProject(_projectDir, PythonWorkloadTests.Stack, new(), new(), new())
        {
            RunPipInstall = (_, _, _, _, _, _) => throw new InvalidOperationException("pip must not run"),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>("3.11"),
            ReadEnvironmentVariable = _ => null,
        };
        FunctionsProjectHostRunContext context = CreateContext(offline: true);

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerExecutablePathEnvVar]
            .Should().Be(PythonFunctionsProject.GetVenvExecutablePath(venv.FullName, "python"));
    }

    [Theory]
    [InlineData(true, "win-x64")]
    [InlineData(false, "win-arm64")]
    public async Task PrepareForHostRun_prepends_selected_python315_base_folder_to_host_path(bool uv, string rid)
    {
        string baseRuntime = CreateBaseRuntime();
        string? probed = null;
        PythonFunctionsProject project = uv ? CreateUvProject() : CreatePipProject();
        if (uv)
        {
            CreateUvProjectFiles();
            CreateInterpreter(DefaultEnvPath);
        }

        ConfigureNativeWorker(project, rid, (python, _) =>
        {
            probed = python;
            return Task.FromResult<string?>(baseRuntime);
        });
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PathEnvVar ? @"C:\Windows;C:\Other" : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        probed.Should().Be(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"));
        context.EnvironmentVariables[PythonFunctionsProject.PathEnvVar].Should().Be(baseRuntime + @";C:\Windows;C:\Other");
    }

    [Fact]
    public async Task PrepareForHostRun_prepends_python315_base_folder_to_host_path_override()
    {
        string baseRuntime = CreateBaseRuntime();
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => Task.FromResult<string?>(baseRuntime));
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PathEnvVar ? @"C:\Inherited" : null;
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables["Path"] = @"C:\Host";

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PathEnvVar].Should().Be(baseRuntime + @";C:\Host");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task PrepareForHostRun_sets_host_path_to_python315_base_folder_when_path_is_empty(string? inherited)
    {
        string baseRuntime = CreateBaseRuntime();
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => Task.FromResult<string?>(baseRuntime));
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PathEnvVar ? inherited : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PathEnvVar].Should().Be(baseRuntime);
    }

    [Fact]
    public async Task PrepareForHostRun_leaves_path_unchanged_when_python315_base_folder_is_already_first()
    {
        string baseRuntime = CreateBaseRuntime();
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => Task.FromResult<string?>(baseRuntime));
        project.ReadEnvironmentVariable = name =>
            name == PythonFunctionsProject.PathEnvVar ? baseRuntime.ToUpperInvariant() + Path.DirectorySeparatorChar + @";C:\Other" : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PathEnvVar);
    }

    [Fact]
    public async Task PrepareForHostRun_moves_python315_base_folder_to_front_when_listed_later()
    {
        string baseRuntime = CreateBaseRuntime();
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => Task.FromResult<string?>(baseRuntime));
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PathEnvVar
            ? @"C:\OtherPython315;" + baseRuntime.ToUpperInvariant() + Path.DirectorySeparatorChar + @";C:\Windows;""" + baseRuntime + @""""
            : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PathEnvVar].Should().Be(baseRuntime + @";C:\OtherPython315;C:\Windows");
    }

    [Fact]
    public async Task PrepareForHostRun_warns_without_changing_paths_when_python315_probe_output_is_malformed()
    {
        PythonProcessRunner processes = Substitute.For<PythonProcessRunner>();
        processes.RunCapturingAsync(default!, default!, default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromResult((0, "sitecustomize says hello\n")));
        PythonFunctionsProject project = CreatePipProject(processes);
        project.GetRuntimeIdentifier = () => "win-x64";
        FunctionsProjectHostRunContext context = CreateContext();
        var reporter = new CapturingReporter();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PathEnvVar)
            .And.NotContainKey(PythonFunctionsProject.PythonPathEnvVar);
        reporter.Logs.Where(log => log.Severity == FunctionsReportSeverity.Warning).Should().HaveCount(2);
    }

    [Fact]
    public async Task PrepareForHostRun_propagates_unexpected_python315_probe_failures()
    {
        var failure = new InvalidOperationException("Unexpected runner failure");
        PythonProcessRunner processes = Substitute.For<PythonProcessRunner>();
        processes.RunCapturingAsync(default!, default!, default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromException<(int, string)>(failure));
        PythonFunctionsProject project = CreatePipProject(processes);

        InvalidOperationException error = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<InvalidOperationException>()).Which;

        error.Should().BeSameAs(failure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative")]
    [InlineData("missing-dll")]
    [InlineData("separator")]
    public async Task PrepareForHostRun_warns_without_changing_path_when_python315_base_folder_is_unusable(string? result)
    {
        string? basePrefix = result switch
        {
            "relative" => "python",
            "missing-dll" => _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, "no-dll")).FullName,
            "separator" => CreateBaseRuntime("python;base"),
            _ => null,
        };
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => Task.FromResult(basePrefix));
        FunctionsProjectHostRunContext context = CreateContext();
        var reporter = new CapturingReporter();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PathEnvVar);
        reporter.Logs.Should().ContainSingle(log => log.Severity == FunctionsReportSeverity.Warning
            && log.Line.Contains(PythonFunctionsProject.NativeWorkerPythonDll)
            && log.Line.Contains(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python")));
    }

    [Fact]
    public async Task PrepareForHostRun_propagates_cancellation_from_python315_base_folder_probe()
    {
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, "win-x64", (_, _) => throw new OperationCanceledException());

        await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("win-x64", "3.13")]
    [InlineData("win-x64", null)]
    [InlineData("linux-x64", "3.13")]
    public async Task PrepareForHostRun_does_not_probe_or_change_paths_for_unaffected_runs(string rid, string? version)
    {
        PythonFunctionsProject project = CreatePipProject();
        ConfigureNativeWorker(project, rid, (_, _) => throw new InvalidOperationException("The interpreter must not be probed"));
        project.ReadPythonVersion = (_, _) => Task.FromResult(version);
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PathEnvVar)
            .And.NotContainKey(PythonFunctionsProject.PythonPathEnvVar);
    }

    [Theory]
    [InlineData(true, "win-x64")]
    [InlineData(false, "win-x64")]
    [InlineData(true, "linux-x64")]
    [InlineData(false, "osx-arm64")]
    public async Task PrepareForHostRun_prepends_python315_venv_site_packages_to_pythonpath(bool uv, string rid)
    {
        string sitePackages = CreateSitePackages();
        string? probed = null;
        PythonFunctionsProject project = uv ? CreateUvProject() : CreatePipProject();
        if (uv)
        {
            CreateUvProjectFiles();
            CreateInterpreter(DefaultEnvPath);
        }

        ConfigurePythonPaths(project, rid, (python, _) =>
        {
            probed = python;
            return Task.FromResult<PythonInterpreterPaths?>(new(CreateBaseRuntime(), [sitePackages]));
        });
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        probed.Should().Be(PythonFunctionsProject.GetVenvExecutablePath(DefaultEnvPath, "python"));
        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar].Should().Be(sitePackages);
        if (!rid.StartsWith("win-", StringComparison.Ordinal))
        {
            context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PathEnvVar);
        }
    }

    [Fact]
    public async Task PrepareForHostRun_prepends_python315_venv_site_packages_to_local_settings_pythonpath()
    {
        string sitePackages = CreateSitePackages();
        string user = Path.Combine(_projectDir.FullName, "user");
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, DefaultRid, (_, _) => Task.FromResult<PythonInterpreterPaths?>(new(string.Empty, [sitePackages])));
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PythonPathEnvVar ? "inherited" : null;
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar] = user;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar].Should().Be(sitePackages + Path.PathSeparator + user);
    }

    [Fact]
    public async Task PrepareForHostRun_prepends_each_python315_venv_site_packages_folder_to_inherited_pythonpath()
    {
        string sitePackages = CreateSitePackages();
        string platformSitePackages = CreateSitePackages(Path.Combine("lib64", "site-packages"));
        string inherited = "first" + Path.PathSeparator + "second";
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, DefaultRid,
            (_, _) => Task.FromResult<PythonInterpreterPaths?>(new(string.Empty, [sitePackages, platformSitePackages])));
        project.ReadEnvironmentVariable = name => name == PythonFunctionsProject.PythonPathEnvVar ? inherited : null;
        FunctionsProjectHostRunContext context = CreateContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar]
            .Should().Be(string.Join(Path.PathSeparator, sitePackages, platformSitePackages, "first", "second"));
    }

    [Fact]
    public async Task PrepareForHostRun_leaves_pythonpath_unchanged_when_python315_venv_site_packages_is_already_listed()
    {
        string sitePackages = CreateSitePackages();
        string configured = "other" + Path.PathSeparator + sitePackages + Path.DirectorySeparatorChar;
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, DefaultRid, (_, _) => Task.FromResult<PythonInterpreterPaths?>(new(string.Empty, [sitePackages])));
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar] = configured;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.PythonPathEnvVar].Should().Be(configured);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("none")]
    [InlineData("relative")]
    [InlineData("missing")]
    [InlineData("separator")]
    public async Task PrepareForHostRun_warns_without_changing_pythonpath_when_python315_site_packages_is_unusable(string? result)
    {
        IReadOnlyList<string>? sitePackages = result switch
        {
            "none" => [],
            "relative" => ["site-packages"],
            "missing" => [Path.Combine(_projectDir.FullName, "missing", "site-packages")],
            "separator" => [CreateSitePackages("a" + Path.PathSeparator + "site-packages")],
            _ => null,
        };
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, DefaultRid, (_, _) => Task.FromResult(
            sitePackages is null ? null : new PythonInterpreterPaths(string.Empty, sitePackages)));
        FunctionsProjectHostRunContext context = CreateContext();
        var reporter = new CapturingReporter();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables.Should().NotContainKey(PythonFunctionsProject.PythonPathEnvVar);
        reporter.Logs.Should().ContainSingle(log => log.Severity == FunctionsReportSeverity.Warning
            && log.Line.Contains("site-packages") && log.Line.Contains(DefaultEnvPath));
    }

    [Theory]
    [InlineData("3.15", ".py", 260, true, true)]
    [InlineData("3.15", ".PYD", 261, true, true)]
    [InlineData("3.15", ".dll", 260, true, true)]
    [InlineData("3.15", ".py", 259, true, false)]
    [InlineData("3.15", ".proto", 300, false, false)]
    [InlineData("3.13", ".py", 300, true, false)]
    [InlineData("3.13", ".py", 260, false, true)]
    [InlineData("3.13", ".py", 259, false, false)]
    [InlineData("3.13", ".pyc", 300, false, false)]
    [InlineData("3.13", ".pyd", 260, true, true)]
    [InlineData("3.13", ".pyd", 259, true, false)]
    public async Task PrepareForHostRun_checks_windows_worker_payload_path_lengths_before_install(
        string version, string extension, int length, bool longPathsEnabled, bool fails)
    {
        string workerDir = CreateWorkerPayload("win-x64", version);
        (string os, string architecture) = PythonSupportedVersions.GetWorkerPlatform("win-x64");
        string payload = Path.Combine(workerDir, version, os, architecture);
        string longFile = payload + Path.DirectorySeparatorChar;
        longFile += new string('a', length - longFile.Length - extension.Length) + extension;
        string? enumerated = null;
        bool installed = false;
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, "win-x64", (_, _) => Task.FromResult<PythonInterpreterPaths?>(null));
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>(version);
        project.IsLongPathSupportEnabled = () => longPathsEnabled;
        project.RunPipInstall = (_, _, _, _, _, _) =>
        {
            installed = true;
            return Task.FromResult(0);
        };
        project.EnumerateWorkerPayloadFiles = directory =>
        {
            enumerated = directory;
            return [Path.Combine(payload, "worker.py"), longFile];
        };
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = workerDir;

        Func<Task> run = () => project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        if (fails)
        {
            GracefulException error = (await run.Should().ThrowAsync<GracefulException>()).Which;
            error.IsUserError.Should().BeTrue();
            error.Message.Should().Contain($"Python {version} worker").And.Contain(longFile)
                .And.Contain($"{length} characters").And.Contain("limit is 259").And.Contain("FUNC_CLI_WORKLOADS_HOME");
            installed.Should().BeFalse();
        }
        else
        {
            await run.Should().NotThrowAsync();
            installed.Should().BeTrue();
        }

        enumerated.Should().Be(payload);
    }

    [Theory]
    [InlineData("linux-x64", false)]
    [InlineData("win-x64", true)]
    public async Task PrepareForHostRun_skips_worker_payload_path_check_off_windows_or_without_payload(string rid, bool withoutPayload)
    {
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, rid, (_, _) => Task.FromResult<PythonInterpreterPaths?>(null));
        project.EnumerateWorkerPayloadFiles = _ => throw new InvalidOperationException("The payload must not be scanned");
        FunctionsProjectHostRunContext context = CreateContext();
        if (!withoutPayload)
        {
            context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = CreateWorkerPayload(rid, "3.15");
        }

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.15");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareForHostRun_skips_worker_payload_path_check_when_enumeration_fails(bool accessDenied)
    {
        PythonFunctionsProject project = CreatePipProject();
        ConfigurePythonPaths(project, "win-x64", (_, _) => Task.FromResult<PythonInterpreterPaths?>(null));
        project.EnumerateWorkerPayloadFiles = _ => accessDenied
            ? throw new UnauthorizedAccessException("Cannot read the payload")
            : throw new IOException("Cannot read the payload");
        FunctionsProjectHostRunContext context = CreateContext();
        context.EnvironmentVariables[PythonFunctionsProject.WorkerDirectoryEnvVar] = CreateWorkerPayload("win-x64", "3.15");

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.EnvironmentVariables[PythonFunctionsProject.WorkerRuntimeVersionEnvVar].Should().Be("3.15");
    }

    private string CreateSitePackages(string? relativePath = null)
        => _fileSystem.AddDirectory(Path.Combine(DefaultEnvPath, relativePath ?? Path.Combine("Lib", "site-packages"))).FullName;

    private string CreateBaseRuntime(string name = "python base")
    {
        string directory = _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, name)).FullName;
        _fileSystem.AddFile(Path.Combine(directory, PythonFunctionsProject.NativeWorkerPythonDll), string.Empty);
        return directory;
    }

    private PythonFunctionsProject CreatePipProject(PythonProcessRunner? processes = null)
    {
        WriteProjectFile("requirements.txt", "azure-functions");
        _fileSystem.AddDirectory(DefaultEnvPath);
        return new(_projectDir, PythonWorkloadTests.Stack, new(), processes ?? new(), new())
        {
            GetRuntimeIdentifier = () => DefaultRid,
            RunCreateVenv = (_, _, _, _, _) => throw new InvalidOperationException("The existing venv must not be recreated"),
            RunPipInstall = (_, _, _, _, _, _) => Task.FromResult(0),
            ReadPythonVersion = (_, _) => Task.FromResult<string?>(PythonFunctionsProject.NativeWorkerPythonVersion),
            ReadEnvironmentVariable = _ => null,
        };
    }

    private void ConfigureNativeWorker(
        PythonFunctionsProject project, string rid, Func<string, CancellationToken, Task<string?>> readBasePrefix)
        => ConfigurePythonPaths(project, rid, async (python, cancellationToken) =>
            await readBasePrefix(python, cancellationToken) is string basePrefix
                ? new PythonInterpreterPaths(basePrefix, [CreateSitePackages()])
                : null);

    private static void ConfigurePythonPaths(
        PythonFunctionsProject project, string rid, Func<string, CancellationToken, Task<PythonInterpreterPaths?>> readPaths)
    {
        project.GetRuntimeIdentifier = () => rid;
        project.ReadPythonVersion = (_, _) => Task.FromResult<string?>(PythonFunctionsProject.NativeWorkerPythonVersion);
        project.ReadPythonPaths = readPaths;
    }

    private FunctionsProjectHostRunContext CreateContext(IDirectory? directory = null, bool offline = false, bool skipBuild = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("python");
        return new(directory ?? _projectDir, worker, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            skipBuild: skipBuild, offline: offline);
    }

    private sealed class FailingManifestReader(Exception failure, params string[] lines) : TextReader
    {
        private int _index;

        public override string ReadLine() => _index < lines.Length ? lines[_index++] : throw failure;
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
