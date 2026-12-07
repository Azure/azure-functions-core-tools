// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.TestHelpers.Common.IO.InMemoryFileSystem;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public class NodeFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;
    private readonly TestFileSystem _fileSystem = new();
    private readonly INpmCliRunner _npmCli = Substitute.For<INpmCliRunner>();

    public NodeFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-node-project-" + Guid.NewGuid().ToString("N")));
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
    public async Task PrepareForHostRun_without_package_json_is_noop()
    {
        bool invoked = false;
        NodeFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            invoked = true;
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        invoked.Should().BeFalse();
    }

    [Fact]
    public async Task PrepareForHostRun_runs_npm_install_when_node_modules_missing()
    {
        WritePackageJson("""{ "name": "x", "version": "1.0.0" }""");
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        commands.Should().ContainSingle();
        commands[0].Should().Equal(["install"]);
    }

    [Fact]
    public async Task PrepareForHostRun_skips_install_when_node_modules_present()
    {
        WritePackageJson("""{ "name": "x", "version": "1.0.0" }""");
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        commands.Should().BeEmpty();
    }

    [Fact]
    public async Task PrepareForHostRun_runs_build_script_when_declared()
    {
        WritePackageJson("""{ "name": "x", "scripts": { "build": "tsc" } }""");
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken);

        commands.Should().ContainSingle();
        commands[0].Should().Equal(["run", "build"]);
    }

    [Fact]
    public async Task PrepareForHostRun_streams_output_to_reporter()
    {
        WritePackageJson("""{ "name": "x", "version": "1.0.0" }""");
        NodeFunctionsProject project = CreateProject((_, _, onOut, onErr, _) =>
        {
            onOut("added 42 packages");
            onErr("npm warn deprecated");
            return Task.FromResult(0);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Info && e.Line == "added 42 packages");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "npm warn deprecated");
    }

    [Fact]
    public async Task PrepareForHostRun_throws_graceful_on_install_failure()
    {
        WritePackageJson("""{ "name": "x" }""");
        NodeFunctionsProject project = CreateProject((_, _, _, onErr, _) =>
        {
            onErr("ENOENT");
            return Task.FromResult(1);
        });
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("install");
        ex.Message.Should().Contain("exit 1");
        reporter.Logs.Should().Contain(e => e.Severity == FunctionsReportSeverity.Error && e.Line == "ENOENT");
    }

    [Fact]
    public async Task PrepareForHostRun_skips_build_script_when_SkipBuild()
    {
        WritePackageJson("""{ "name": "x", "scripts": { "build": "tsc" } }""");
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(skipBuild: true), TestContext.Current.CancellationToken);

        commands.Should().BeEmpty();
    }

    [Fact]
    public async Task PrepareForHostRun_still_runs_install_when_SkipBuild()
    {
        WritePackageJson("""{ "name": "x", "scripts": { "build": "tsc" } }""");
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(skipBuild: true), TestContext.Current.CancellationToken);

        commands.Should().ContainSingle();
        commands[0].Should().Equal(["install"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Offline_requires_existing_node_modules_even_when_build_is_skipped(bool skipBuild)
    {
        WritePackageJson("""{ "name": "x", "dependencies": { "x": "git+https://example.com/x.git" } }""");
        bool invoked = false;
        NodeFunctionsProject project = CreateProject((_, _, _, _, _) =>
        {
            invoked = true;
            return Task.FromResult(0);
        });

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(CreateContext(skipBuild, offline: true), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        invoked.Should().BeFalse();
        ex.Message.Should().Contain("npm install").And.Contain("--offline");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Offline_allows_project_build_when_dependencies_exist_unless_skipped(bool skipBuild)
    {
        WritePackageJson("""{ "name": "x", "scripts": { "build": "tsc" } }""");
        _fileSystem.AddDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
        var commands = new List<IReadOnlyList<string>>();
        NodeFunctionsProject project = CreateProject((_, args, _, _, _) =>
        {
            commands.Add(args);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(skipBuild, offline: true), TestContext.Current.CancellationToken);

        if (skipBuild)
        {
            commands.Should().BeEmpty();
        }
        else
        {
            commands.Should().ContainSingle().Which.Should().Equal("run", "build");
        }
    }

    [Fact]
    public void Language_ReflectsValuePassedToConstructor()
    {
        var ts = new NodeFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), NodeWorkloadTests.Stack,
            NodeProjectStack.TypeScript, _npmCli);
        var js = new NodeFunctionsProject(
            _fileSystem.GetDirectory(_projectDir.FullName), NodeWorkloadTests.Stack,
            NodeProjectStack.JavaScript, _npmCli);

        ts.Language!.DisplayName.Should().Be("TypeScript");
        js.Language!.DisplayName.Should().Be("JavaScript");
    }

    [Fact]
    public async Task PrepareForHostRun_ForwardsWorkingDirectoryAndCancellation()
    {
        WritePackageJson("""{ "scripts": { "build": "tsc" } }""");
        using CancellationTokenSource cancellation = new();
        NodeFunctionsProject project = CreateProject((directory, _, _, _, token) =>
        {
            directory.Should().Be(_projectDir.FullName);
            token.Should().Be(cancellation.Token);
            return Task.FromResult(0);
        });

        await project.PrepareForHostRunAsync(CreateContext(), cancellation.Token);

        _npmCli.ReceivedCalls().Should().HaveCount(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrepareForHostRun_ExpectedStartupFailure_ThrowsGracefulException(bool osFailure)
    {
        WritePackageJson("{}");
        Exception failure = osFailure ? new Win32Exception(2) : new InvalidOperationException("Cannot start npm");
        NodeFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromException<int>(failure));

        GracefulException exception = (await FluentActions.Awaiting(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<GracefulException>()).Which;

        exception.InnerException.Should().BeSameAs(failure);
        exception.IsUserError.Should().BeTrue();
        exception.Message.Should().Contain("npm install");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrepareForHostRun_CancellationOrUnexpectedFailure_Propagates(bool cancel)
    {
        WritePackageJson("""{ "scripts": { "build": "tsc" } }""");
        Exception failure = cancel ? new OperationCanceledException() : new IOException("Unexpected failure");
        NodeFunctionsProject project = CreateProject((_, _, _, _, _) => Task.FromException<int>(failure));

        Exception? exception = await Record.ExceptionAsync(
            () => project.PrepareForHostRunAsync(CreateContext(), TestContext.Current.CancellationToken));

        exception.Should().BeSameAs(failure);
        _npmCli.ReceivedCalls().Should().ContainSingle();
    }

    [Fact]
    public void Constructor_NullDependencies_Throws()
    {
        IDirectory directory = _fileSystem.GetDirectory(_projectDir.FullName);
        FluentActions.Invoking(() => new NodeFunctionsProject(null!, NodeWorkloadTests.Stack, NodeProjectStack.JavaScript, _npmCli))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new NodeFunctionsProject(directory, null!, NodeProjectStack.JavaScript, _npmCli))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new NodeFunctionsProject(directory, NodeWorkloadTests.Stack, null!, _npmCli))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new NodeFunctionsProject(directory, NodeWorkloadTests.Stack, NodeProjectStack.JavaScript, null!))
            .Should().Throw<ArgumentNullException>();
    }

    private NodeFunctionsProject CreateProject(Func<string, IReadOnlyList<string>, Action<string>, Action<string>, CancellationToken, Task<int>> runner)
    {
        _npmCli.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
                runner(call.Arg<string>(), call.Arg<IReadOnlyList<string>>(),
                    call.ArgAt<Action<string>>(2), call.ArgAt<Action<string>>(3), call.Arg<CancellationToken>()));
        return new(_fileSystem.GetDirectory(_projectDir.FullName), NodeWorkloadTests.Stack,
            NodeProjectStack.JavaScript, _npmCli);
    }

    private void WritePackageJson(string contents)
        => _fileSystem.AddFile(Path.Combine(_projectDir.FullName, "package.json"), contents);

    private FunctionsProjectHostRunContext CreateContext(bool skipBuild = false, bool offline = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("node");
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
