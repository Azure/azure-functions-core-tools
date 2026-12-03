// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;

    public PythonFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-py-project-" + Guid.NewGuid().ToString("N")));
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
    public async Task DetectAttributes_V2EntryPoint_ReturnsDeclaredDefaults()
    {
        File.WriteAllText(Path.Combine(_projectDir.FullName, "function_app.py"), "import azure.functions as func");
        PythonFunctionsProject project = new(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack);

        IReadOnlyDictionary<string, string> attributes = await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().Equal(PythonProjectStack.V2Attributes);
        attributes.Should().Contain("programmingModel", "v2");
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "Timer/function.json")]
    [InlineData(true, "function.json")]
    [InlineData(true, "Timer/function.json")]
    [InlineData(true, "functions/nested/function.json")]
    public async Task DetectAttributes_InsufficientOrMixedEvidence_ReturnsNoAttributes(bool entryPoint, string? legacy)
    {
        if (entryPoint)
        {
            File.WriteAllText(Path.Combine(_projectDir.FullName, "function_app.py"), string.Empty);
        }

        if (legacy is not null)
        {
            string path = Path.Combine(_projectDir.FullName, legacy);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }

        PythonFunctionsProject project = new(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack);

        IReadOnlyDictionary<string, string> attributes = await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
    }

    [Fact]
    public async Task DetectAttributes_FunctionFolderWithPythonEntryPoint_ReturnsV1()
    {
        DirectoryInfo folder = _projectDir.CreateSubdirectory("Http");
        File.WriteAllText(Path.Combine(folder.FullName, "__init__.py"), "def main(req): pass");
        File.WriteAllText(Path.Combine(folder.FullName, "function.json"), """{"bindings":[]}""");
        PythonFunctionsProject project = new(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack);

        (await project.DetectAttributesAsync(TestContext.Current.CancellationToken)).Should().Contain("programmingModel", "v1");
    }

    [Fact]
    public async Task DetectAttributes_ReadFailure_PropagatesWithToken()
    {
        IOException failure = new("Cannot enumerate project");
        AttributeProject project = new(WorkingDirectory.FromExplicit(_projectDir.FullName), token =>
        {
            token.Should().Be(TestContext.Current.CancellationToken);
            throw failure;
        });
        Func<Task<IReadOnlyDictionary<string, string>>> detect = () => project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        (await detect.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task DetectAttributes_Cancelled_DoesNotInspectFiles()
    {
        AttributeProject project = new(WorkingDirectory.FromExplicit(_projectDir.FullName),
            _ => throw new InvalidOperationException("Should not inspect"));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Func<Task<IReadOnlyDictionary<string, string>>> detect = () => project.DetectAttributesAsync(cancellation.Token);

        await detect.Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class AttributeProject(WorkingDirectory directory, Func<CancellationToken, bool> inspect)
        : PythonFunctionsProject(directory, PythonWorkloadTests.Stack)
    {
        internal override IReadOnlyDictionary<string, string> DetectModelAttributes(CancellationToken cancellationToken)
            => inspect(cancellationToken) ? PythonProjectStack.V2Attributes : PythonProjectStack.V1Attributes;
    }

    [Fact]
    public async Task PrepareForHostRun_creates_venv_and_installs_requirements()
    {
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        string? venvCreatedAt = null;
        string? pipUsed = null;
        string? requirementsUsed = null;

        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                venvCreatedAt = path;
                Directory.CreateDirectory(path);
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
        Directory.CreateDirectory(Path.Combine(_projectDir.FullName, PythonFunctionsProject.DefaultVenvFolderName));
        bool venvCreated = false;
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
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
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                Directory.CreateDirectory(path);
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
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, onOut, onErr, _) =>
            {
                Directory.CreateDirectory(path);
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
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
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
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "broken==");
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                Directory.CreateDirectory(path);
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
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                Directory.CreateDirectory(path);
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
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
        bool pipInvoked = false;
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                Directory.CreateDirectory(path);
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
        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
        {
            RunCreateVenv = (_, path, _, _, _) =>
            {
                Directory.CreateDirectory(path);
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
        Directory.CreateDirectory(activatedVenv);
        bool venvCreated = false;
        string? pipUsed = null;

        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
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
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");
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
        Directory.CreateDirectory(Path.Combine(_projectDir.FullName, folderName));
        bool venvCreated = false;
        string? pipUsed = null;

        var project = new PythonFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), PythonWorkloadTests.Stack)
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
        File.WriteAllText(Path.Combine(_projectDir.FullName, "requirements.txt"), "azure-functions");

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        venvCreated.Should().BeFalse();
        pipUsed.Should().NotBeNull();
        pipUsed!.Should().Contain(folderName);
    }

    private FunctionsProjectHostRunContext CreateContext()
        => new(_projectDir, "python", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["FUNCTIONS_WORKER_RUNTIME"] = "python",
        });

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
