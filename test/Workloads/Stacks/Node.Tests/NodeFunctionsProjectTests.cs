// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public class NodeFunctionsProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;

    public NodeFunctionsProjectTests()
    {
        _projectDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "func-node-project-" + Guid.NewGuid().ToString("N")));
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
        Directory.CreateDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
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
        Directory.CreateDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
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
        Directory.CreateDirectory(Path.Combine(_projectDir.FullName, "node_modules"));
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

    [Fact]
    public void Language_ReflectsValuePassedToConstructor()
    {
        var ts = new NodeFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), NodeWorkloadTests.Stack, NodeProjectStack.TypeScript);
        var js = new NodeFunctionsProject(WorkingDirectory.FromExplicit(_projectDir.FullName), NodeWorkloadTests.Stack, NodeProjectStack.JavaScript);

        ts.Language!.DisplayName.Should().Be("TypeScript");
        js.Language!.DisplayName.Should().Be("JavaScript");
    }

    [Theory]
    [InlineData("4")]
    [InlineData("4.x")]
    [InlineData("4.*")]
    [InlineData("4.0.0")]
    [InlineData("^4.0.0")]
    [InlineData("~4.8.1")]
    [InlineData("^4.8.1")]
    public async Task DetectAttributes_CertainV4Dependency_ReturnsDeclaredDefaults(string version)
    {
        AttributeProject project = Detector(_ => Task.FromResult<string?>(
            $$$"""{"dependencies":{"@azure/functions":"{{{version}}}"}}"""));

        IReadOnlyDictionary<string, string> attributes =
            await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().Equal(NodeWorkloadTests.Stack.Descriptor.NewProjectAttributes);
        attributes.Should().Contain("programmingModel", "v4");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"dependencies":{"@azure/functions":"^3.5.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"*"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":">=4"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^4.0.0 || ^5.0.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"4.0.0-preview.1"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":4}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"4.0.0.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"4.00.0"}}""")]
    [InlineData("""
        {"dependencies":{"@azure/functions":"^4.0.0"},"devDependencies":{"@azure/functions":"^3.0.0"}}
        """)]
    public async Task DetectAttributes_UncertainModel_ReturnsNoAttributes(string? json)
    {
        AttributeProject project = Detector(_ => Task.FromResult(json));

        IReadOnlyDictionary<string, string> attributes =
            await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
    }

    [Fact]
    public async Task DetectAttributes_DevDependency_IdentifiesV4()
    {
        AttributeProject project = Detector(_ => Task.FromResult<string?>(
            """{"devDependencies":{"@azure/functions":"^4.0.0"}}"""));

        IReadOnlyDictionary<string, string> attributes =
            await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().Contain("programmingModel", "v4");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"dependencies":[]}""")]
    public async Task DetectAttributes_InvalidJson_ReportsFileAndCorrection(string json)
    {
        AttributeProject project = Detector(_ => Task.FromResult<string?>(json));

        Func<Task<IReadOnlyDictionary<string, string>>> detect =
            () => project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        await detect.Should().ThrowAsync<InvalidDataException>()
            .WithMessage($"*{_projectDir.FullName}*package.json*Fix*");
    }

    [Fact]
    public async Task DetectAttributes_ReadFailure_PropagatesWithCancellationToken()
    {
        IOException failure = new("Cannot read package");
        AttributeProject project = Detector(token =>
        {
            token.Should().Be(TestContext.Current.CancellationToken);
            return Task.FromException<string?>(failure);
        });

        Func<Task<IReadOnlyDictionary<string, string>>> detect =
            () => project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        (await detect.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task DetectAttributes_Cancelled_DoesNotRead()
    {
        AttributeProject project = Detector(_ => throw new InvalidOperationException("Should not read"));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Func<Task<IReadOnlyDictionary<string, string>>> detect =
            () => project.DetectAttributesAsync(cancellation.Token);

        await detect.Should().ThrowAsync<OperationCanceledException>();
    }

    private AttributeProject Detector(Func<CancellationToken, Task<string?>> read)
        => new(WorkingDirectory.FromExplicit(_projectDir.FullName), read);

    private sealed class AttributeProject(WorkingDirectory directory, Func<CancellationToken, Task<string?>> read)
        : NodeFunctionsProject(directory, NodeWorkloadTests.Stack, NodeProjectStack.JavaScript)
    {
        internal override Task<string?> ReadPackageJsonAsync(CancellationToken cancellationToken)
            => read(cancellationToken);
    }

    private NodeFunctionsProject CreateProject(Func<string, IReadOnlyList<string>, Action<string>, Action<string>, CancellationToken, Task<int>> runner)
        => new(WorkingDirectory.FromExplicit(_projectDir.FullName), NodeWorkloadTests.Stack, NodeProjectStack.JavaScript)
        {
            RunNpm = runner,
        };

    private void WritePackageJson(string contents)
        => File.WriteAllText(Path.Combine(_projectDir.FullName, "package.json"), contents);

    private FunctionsProjectHostRunContext CreateContext(bool skipBuild = false)
        => new(_projectDir, "node", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
        }, skipBuild);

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
