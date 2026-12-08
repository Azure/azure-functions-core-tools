// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;
using Azure.Functions.Cli.Workers;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests;

public class DotNetSourceProjectTests : IDisposable
{
    private readonly DirectoryInfo _projectDir;
    private readonly TestFileSystem _fileSystem;
    private readonly IDotnetCliRunner _dotnetCli = Substitute.For<IDotnetCliRunner>();

    public DotNetSourceProjectTests()
    {
        _projectDir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "func-dotnet-source-" + Guid.NewGuid().ToString("N")));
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

    [Theory]
    [InlineData("net10.0", "csproj")]
    [InlineData("net11.0", "csproj")]
    [InlineData("net11.0", "fsproj")]
    public async Task PrepareForHostRunAsync_builds_and_sets_startup_directory_from_target_result(string framework, string projectExtension)
    {
        string projectFile = Path.Combine(_projectDir.FullName, $"MyApp.{projectExtension}");
        File.WriteAllText(projectFile, "<Project></Project>");

        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "Debug", framework, "MyApp.dll");
        string json = BuildTargetResultJson(assemblyPath, "Build");

        SetupStreamingBuild("--getTargetResult:Build", json);

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        string expectedDir = Path.GetDirectoryName(assemblyPath)!;
        context.StartupDirectory.FullName.TrimEnd(Path.DirectorySeparatorChar).Should().Be(expectedDir);
    }

    [Fact]
    public async Task Offline_build_disables_implicit_restore()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");
        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "MyApp.dll");
        SetupStreamingBuild("--getTargetResult:Build", BuildTargetResultJson(assemblyPath, "Build"));

        await CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(offline: true), TestContext.Current.CancellationToken);

        await _dotnetCli.Received(1).RunStreamingAsync(
            Arg.Is<IReadOnlyList<string>>(args => args.Contains("--no-restore")),
            _projectDir.FullName,
            Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PrepareForHostRunAsync_UsesWorkingDirectoryFileSystemForBuildResult()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "MyApp.dll");
        SetupStreamingBuild("--getTargetResult:Build", BuildTargetResultJson(assemblyPath, "Build"));
        DotNetSourceProject project = new(_fileSystem.GetDirectory(_projectDir.FullName), projectFile, _dotnetCli,
            DotNetWorkloadTests.Stack);
        FunctionsProjectHostRunContext context = CreateHostRunContext();

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        context.StartupDirectory.FullName.Should().Be(Path.GetDirectoryName(assemblyPath));
        context.StartupDirectory.FileSystem.Should().BeSameAs(_fileSystem);
    }

    [Fact]
    public void ParseTargetResult_UsesWorkingDirectoryFileSystemForExistingAssembly()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "MyApp.dll");
        _fileSystem.AddFile(assemblyPath, string.Empty);
        DotNetSourceProject project = new(_fileSystem.GetDirectory(_projectDir.FullName), projectFile, _dotnetCli,
            DotNetWorkloadTests.Stack);

        IDirectory directory = project.ParseTargetResult(
            BuildTargetResultJson(assemblyPath, "GetTargetPath"), "GetTargetPath", requireAssemblyExists: true);

        directory.FileSystem.Should().BeSameAs(_fileSystem);
        directory.FullName.Should().Be(Path.GetDirectoryName(assemblyPath));
    }

    [Fact]
    public async Task Offline_skip_build_resolves_existing_output_without_restore()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");
        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "MyApp.dll");
        _fileSystem.AddFile(assemblyPath, string.Empty);
        SetupTargetPathResult(BuildTargetResultJson(assemblyPath, "GetTargetPath"));

        await CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(skipBuild: true, offline: true), TestContext.Current.CancellationToken);

        await _dotnetCli.Received(1).RunAsync(
            Arg.Is<IReadOnlyList<string>>(args => args.Contains("--getTargetResult:GetTargetPath") && args.Contains("--no-restore")),
            _projectDir.FullName,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PrepareForHostRunAsync_streams_build_output_to_reporter()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "Debug", "net10.0", "MyApp.dll");
        string json = BuildTargetResultJson(assemblyPath, "Build");

        SetupStreamingBuild(
            "--getTargetResult:Build",
            json,
            outputLines: ["  MyApp -> MyApp.dll", "Build succeeded."],
            errorLines: ["warning XYZ: heads up"]);

        var reporter = new CapturingReporter();
        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext();
        context.Reporter = reporter;

        await project.PrepareForHostRunAsync(context, TestContext.Current.CancellationToken);

        reporter.Logs.Should().Contain(entry => entry.Severity == FunctionsReportSeverity.Info && entry.Line == "Build succeeded.");
        reporter.Logs.Should().Contain(entry => entry.Severity == FunctionsReportSeverity.Error && entry.Line == "warning XYZ: heads up");
        await _dotnetCli.Received(1).RunStreamingAsync(
            Arg.Is<IReadOnlyList<string>>(args => args.Contains("--getTargetResult:Build")),
            _projectDir.FullName,
            Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("net10.0", "csproj")]
    [InlineData("net11.0", "csproj")]
    [InlineData("net11.0", "fsproj")]
    public async Task PrepareForHostRunAsync_skip_build_uses_get_target_path(string framework, string projectExtension)
    {
        string projectFile = Path.Combine(_projectDir.FullName, $"MyApp.{projectExtension}");
        File.WriteAllText(projectFile, "<Project></Project>");

        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "Debug", framework, "MyApp.dll");
        string json = BuildTargetResultJson(assemblyPath, "GetTargetPath");

        // --no-build trusts existing output, so the assembly must actually be on disk.
        _fileSystem.AddFile(assemblyPath, string.Empty);

        SetupTargetPathResult(json);

        var reporter = new CapturingReporter();
        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext(skipBuild: true);
        context.Reporter = reporter;
        using var cts = new CancellationTokenSource();

        await project.PrepareForHostRunAsync(context, cts.Token);

        await _dotnetCli.Received(1).RunAsync(
            Arg.Is<IReadOnlyList<string>>(args => args.Contains("--getTargetResult:GetTargetPath") && !args.Contains("--getTargetResult:Build")),
            _projectDir.FullName,
            cts.Token);
        reporter.Logs.Should().BeEmpty();

        await _dotnetCli.DidNotReceive().RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<string?>(),
            Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(),
            Arg.Any<CancellationToken>());

        string expectedDir = Path.GetDirectoryName(assemblyPath)!;
        context.StartupDirectory.FullName.TrimEnd(Path.DirectorySeparatorChar).Should().Be(expectedDir);
    }

    [Fact]
    public async Task PrepareForHostRunAsync_skip_build_throws_when_assembly_missing()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        // Resolve a valid target path, but never create the assembly on disk.
        string assemblyPath = Path.Combine(_projectDir.FullName, "bin", "Debug", "net10.0", "MyApp.dll");
        string json = BuildTargetResultJson(assemblyPath, "GetTargetPath");

        SetupTargetPathResult(json);

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext(skipBuild: true);

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("--no-build");
        ex.Message.Should().Contain("MyApp");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRunAsync_skip_build_propagates_cli_failure()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        var failure = new DotnetCliException(1, "Target path resolution failed", "MSBuild diagnostic", "build MyApp.csproj");
        _dotnetCli
            .When(x => x.RunAsync(
                Arg.Is<IReadOnlyList<string>>(args => args.Contains("--getTargetResult:GetTargetPath")),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>()))
            .Do(_ => throw failure);

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext(skipBuild: true);

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("Could not resolve .NET build output");
        ex.Message.Should().Contain("exit 1");
        ex.Message.Should().Contain("Target path resolution failed");
        ex.Message.Should().Contain("MSBuild diagnostic");
        ex.InnerException.Should().BeSameAs(failure);
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRunAsync_throws_when_target_result_is_empty()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        SetupStreamingBuild("--getTargetResult:Build", "   \n");

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext();

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("output directory");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRunAsync_propagates_build_failure()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        SetupStreamingFailure(
            "--getTargetResult:Build",
            new DotnetCliException(1, "Build failed", "", "build MyApp.csproj"));

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext();

        GracefulException ex = (await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, default)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("dotnet build");
        ex.Message.Should().Contain("exit 1");
        ex.Message.Should().Contain("Run 'dotnet build' in the project folder for details.");
        ex.Message.Should().NotContain("MSBuild crashed");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareForHostRunAsync_surfaces_deduplicated_diagnostic_before_crash()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        string diagnostic = $"{projectFile}(166,5): error NETSDK1045: The current .NET SDK does not support targeting .NET 10.0. [MyApp.csproj]";
        string[] outputLines = [diagnostic, diagnostic];
        string[] errorLines =
        [
            "MSBUILD : error MSB1025: An internal failure occurred while running MSBuild.",
            "Unhandled exception: System.Collections.Generic.KeyNotFoundException: The given key 'Build' was not present in the dictionary.",
            "   at Microsoft.Build.CommandLine.MSBuildApp.Execute(String[] commandLine)"
        ];
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(-532462766, "", "", "build MyApp.csproj"),
            outputLines, errorLines);
        var reporter = new CapturingReporter();
        FunctionsProjectHostRunContext context = CreateHostRunContext();
        context.Reporter = reporter;

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(context, default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be($"'dotnet build' failed: {diagnostic}");
        ex.Message.Should().NotContain("KeyNotFoundException");
        ex.Message.Should().NotContain("more error");
        reporter.Logs.Should().Equal(
            outputLines.Select(line => (line, FunctionsReportSeverity.Info))
                .Concat(errorLines.Select(line => (line, FunctionsReportSeverity.Error))));
    }

    [Theory]
    [InlineData("Unhandled exception: System.Collections.Generic.KeyNotFoundException: The given key 'Build' was not present in the dictionary.")]
    [InlineData("MSBUILD : error MSB1025: An internal failure occurred while running MSBuild.")]
    public async Task PrepareForHostRunAsync_reports_msbuild_crash_without_actionable_diagnostics(string line)
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(-532462766, "", "", "build MyApp.csproj"),
            outputLines: [line]);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be("'dotnet build' failed (exit -532462766): MSBuild crashed before reporting a build result. Run 'dotnet build' in the project folder for details.");
    }

    [Fact]
    public async Task PrepareForHostRunAsync_surfaces_first_of_multiple_diagnostics()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(1, "", "", "build MyApp.csproj"),
            outputLines: ["Program.cs(1,1): error CS1002: ; expected", "Program.cs(2,1): error CS0103: The name 'missing' does not exist in the current context"]);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be("'dotnet build' failed: Program.cs(1,1): error CS1002: ; expected (+1 more error(s)). Run 'dotnet build' in the project folder for details.");
        ex.Message.Should().NotContain("see build output above");
    }

    [Fact]
    public async Task PrepareForHostRunAsync_keeps_same_diagnostic_at_different_locations_distinct()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(1, "", "", "build MyApp.csproj"),
            outputLines: ["Program.cs(1,1): error CS1002: ; expected", "Program.cs(2,1): error CS1002: ; expected", "Program.cs(2,1): error CS1002: ; expected"]);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be("'dotnet build' failed: Program.cs(1,1): error CS1002: ; expected (+1 more error(s)). Run 'dotnet build' in the project folder for details.");
    }

    [Theory]
    [InlineData("MyApp.csproj : error NU1301: Unable to load the service index for source.")]
    [InlineData("error CS1002: ; expected")]
    public async Task PrepareForHostRunAsync_surfaces_stderr_diagnostic(string line)
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(1, "", "", "build MyApp.csproj"),
            errorLines: [line]);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be($"'dotnet build' failed: {line}");
    }

    [Theory]
    [InlineData("MyApp.csproj(1,1): error : A required build input is missing.")]
    [InlineData("error : A required build input is missing.")]
    [InlineData("  error : A required build input is missing.")]
    public async Task PrepareForHostRunAsync_surfaces_uncoded_diagnostic(string line)
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(1, "", "", "build MyApp.csproj"),
            outputLines: [line]);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be($"'dotnet build' failed: {line.Trim()}");
    }

    [Fact]
    public async Task PrepareForHostRunAsync_deduplicates_concurrent_stdout_and_stderr_diagnostics()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        string[] repeatedDiagnostics = [.. Enumerable.Repeat("error CS1002: ; expected", 100)];
        SetupStreamingFailure("--getTargetResult:Build", new DotnetCliException(1, "", "", "build MyApp.csproj"),
            outputLines: [.. repeatedDiagnostics, "error CS0103: Unknown name"],
            errorLines: [.. repeatedDiagnostics, "error NU1301: Unable to load the service index"],
            concurrentOutput: true);

        GracefulException ex = (await FluentActions.Awaiting(() => CreateProject(projectFile).PrepareForHostRunAsync(CreateHostRunContext(), default))
            .Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Be("'dotnet build' failed: error CS1002: ; expected (+2 more error(s)). Run 'dotnet build' in the project folder for details.");
    }

    [Fact]
    public async Task PrepareForHostRunAsync_throws_on_null_context()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        DotNetSourceProject project = CreateProject(projectFile);

        await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(null!, default)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task PrepareForHostRunAsync_respects_cancellation()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        DotNetSourceProject project = CreateProject(projectFile);
        FunctionsProjectHostRunContext context = CreateHostRunContext();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await FluentActions.Awaiting(() => project.PrepareForHostRunAsync(context, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void ParseTargetResult_throws_on_invalid_json_with_inner_exception()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        DotNetSourceProject project = CreateProject(projectFile);

        GracefulException ex = FluentActions.Invoking(() => project.ParseTargetResult("not json at all", "Build")).Should().ThrowExactly<GracefulException>().Which;

        ex.Message.Should().Contain("not valid JSON");
        ex.InnerException.Should().BeAssignableTo<System.Text.Json.JsonException>();
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public void ParseTargetResult_throws_when_no_items()
    {
        string projectFile = Path.Combine(_projectDir.FullName, "MyApp.csproj");
        File.WriteAllText(projectFile, "<Project></Project>");

        DotNetSourceProject project = CreateProject(projectFile);
        string json = """
            {
              "TargetResults": {
                "Build": {
                  "Result": "Success",
                  "Items": []
                }
              }
            }
            """;

        GracefulException ex = FluentActions.Invoking(() => project.ParseTargetResult(json, "Build")).Should().ThrowExactly<GracefulException>().Which;

        ex.Message.Should().Contain("output directory");
        ex.IsUserError.Should().BeTrue();
    }

    [Theory]
    [InlineData("MyApp.csproj", "C#")]
    [InlineData("MyApp.fsproj", "F#")]
    [InlineData("MyApp.FsProj", "F#")]
    public void Language_FromProjectFileExtension(string projectFileName, string expectedLanguage)
    {
        string projectFile = Path.Combine(_projectDir.FullName, projectFileName);
        DotNetSourceProject project = CreateProject(projectFile);

        project.Language!.DisplayName.Should().Be(expectedLanguage);
    }

    private DotNetSourceProject CreateProject(string projectFile)
        => new(_fileSystem.GetDirectory(_projectDir.FullName), projectFile, _dotnetCli,
            DotNetWorkloadTests.Stack);

    private FunctionsProjectHostRunContext CreateHostRunContext(bool skipBuild = false, bool offline = false)
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("dotnet");
        return new(_fileSystem.GetDirectory(_projectDir.FullName), worker,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), skipBuild, offline);
    }

    private void SetupTargetPathResult(string json)
    {
        _dotnetCli
            .When(x => x.RunAsync(
                Arg.Is<IReadOnlyList<string>>(args => args.Contains("--getTargetResult:GetTargetPath")),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>()))
            .Do(callInfo => _fileSystem.AddFile(GetResultFilePath(callInfo.ArgAt<IReadOnlyList<string>>(0)), json));
    }

    private void SetupStreamingBuild(string targetResultArg, string json, string[]? outputLines = null, string[]? errorLines = null)
    {
        _dotnetCli
            .When(x => x.RunStreamingAsync(
                Arg.Is<IReadOnlyList<string>>(args => args.Contains(targetResultArg)),
                Arg.Any<string?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<CancellationToken>()))
            .Do(callInfo =>
            {
                IReadOnlyList<string> args = callInfo.ArgAt<IReadOnlyList<string>>(0);
                Action<string>? onOutput = callInfo.ArgAt<Action<string>?>(2);
                Action<string>? onError = callInfo.ArgAt<Action<string>?>(3);

                foreach (string line in outputLines ?? [])
                {
                    onOutput?.Invoke(line);
                }

                foreach (string line in errorLines ?? [])
                {
                    onError?.Invoke(line);
                }

                // Mirror MSBuild's --getResultOutputFile behavior: the structured result is written to the
                // file path supplied in the arguments rather than to stdout.
                _fileSystem.AddFile(GetResultFilePath(args), json);
            });
    }

    private void SetupStreamingFailure(string targetResultArg, Exception exception, string[]? outputLines = null, string[]? errorLines = null, bool concurrentOutput = false)
    {
        _dotnetCli
            .RunStreamingAsync(
                Arg.Is<IReadOnlyList<string>>(args => args.Contains(targetResultArg)),
                Arg.Any<string?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                Action<string>? onOutput = callInfo.ArgAt<Action<string>?>(2);
                Action<string>? onError = callInfo.ArgAt<Action<string>?>(3);

                if (concurrentOutput)
                {
                    await Task.WhenAll(
                        Task.Run(() => WriteLines(onOutput, outputLines)),
                        Task.Run(() => WriteLines(onError, errorLines)));
                }
                else
                {
                    WriteLines(onOutput, outputLines);
                    WriteLines(onError, errorLines);
                }

                throw exception;
            });

        static void WriteLines(Action<string>? callback, string[]? lines)
        {
            foreach (string line in lines ?? [])
            {
                callback?.Invoke(line);
            }
        }
    }

    private static string GetResultFilePath(IReadOnlyList<string> args)
    {
        const string prefix = "--getResultOutputFile:";
        string arg = args.First(a => a.StartsWith(prefix, StringComparison.Ordinal));
        return arg[prefix.Length..];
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

    private static string BuildTargetResultJson(string assemblyFullPath, string targetName)
    {
        string escapedFullPath = assemblyFullPath.Replace("\\", "\\\\");
        return $$"""
            {
              "TargetResults": {
                "{{targetName}}": {
                  "Result": "Success",
                  "Items": [
                    {
                      "Identity": "{{escapedFullPath}}",
                      "FullPath": "{{escapedFullPath}}",
                      "Filename": "MyApp",
                      "Extension": ".dll"
                    }
                  ]
                }
              }
            }
            """;
    }
}
