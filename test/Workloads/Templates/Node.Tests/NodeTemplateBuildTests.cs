// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Node.Tests;

public sealed class NodeTemplateBuildTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-node-template-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("javascript")]
    [InlineData("typescript")]
    public async Task DotnetNew_SkipsNpmRestore(string language)
    {
        string project = await CreateProjectAsync(language);

        File.Exists(Path.Combine(project, "package.json")).Should().BeTrue();
        Directory.Exists(Path.Combine(project, "node_modules")).Should().BeFalse();
        File.Exists(Path.Combine(project, "package-lock.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_MissingTool_ReportsSetupGuidance()
    {
        Directory.CreateDirectory(_root);
        const string Guidance = "Install Node.js with npm and add both to PATH.";
        Func<Task> run = () => RunAsync(
            Path.Combine(_root, "missing-tool"), _root, ["--version"], Guidance);

        (await run.Should().ThrowAsync<InvalidOperationException>().WithMessage(Guidance))
            .Which.InnerException.Should().BeOfType<Win32Exception>();
    }

    [NpmFact]
    [Trait("Category", "Integration")]
    [Trait("Category", "Node")]
    public async Task TypeScript_Rebuild_RemovesDeletedFunctions()
    {
        string project = await CreateProjectAsync("typescript");
        await using TemplateTestHost host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"), usePhysicalFileSystem: true);
        string[] coreTriggers =
        [
            "blobtrigger", "eventgridblobtrigger", "queuetrigger", "eventgridtrigger",
            "eventhubtrigger", "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger"
        ];
        foreach (string shortName in coreTriggers)
        {
            ITemplateInfo template = await host.GetTemplateAsync(shortName, "TypeScript", TestContext.Current.CancellationToken);
            ITemplateCreationResult result = await host.InstantiateAsync(
                template, shortName, outputDirectory: project, cancellationToken: TestContext.Current.CancellationToken);
            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        }

        const string SetupGuidance = "Install Node.js LTS with npm from https://nodejs.org/ and add node and npm to PATH. Verify 'node --version' and 'npm --version' work in this terminal.";
        await RunAsync("node", project, ["--version"], SetupGuidance);
        await RunAsync("npm", project, ["--version"], SetupGuidance);
        string? nodeModules = Environment.GetEnvironmentVariable("NODE_TEMPLATE_TEST_NODE_MODULES");
        if (!string.IsNullOrEmpty(nodeModules))
        {
            CopyDirectory(nodeModules, Path.Combine(project, "node_modules"));
        }
        else
        {
            await RunAsync("npm", project, ["install", "--no-audit", "--no-fund"]);
        }

        string source = Path.Combine(project, "src", "functions", "HelloWorld.ts");
        string output = Path.Combine(project, "dist", "src", "functions", "HelloWorld.js");
        await RunAsync("npm", project, ["run", "build"]);
        File.Exists(output).Should().BeTrue();
        foreach (string shortName in coreTriggers)
        {
            File.Exists(Path.Combine(project, "dist", "src", "functions", $"{shortName}.js")).Should().BeTrue();
        }

        File.Delete(source);
        await RunAsync("npm", project, ["run", "build"]);
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public void CopyDirectory_PreservesRelativeFileAndDirectorySymlinks()
    {
        string source = Path.Combine(_root, "source");
        string destination = Path.Combine(_root, "destination");
        string package = Path.Combine(source, "typescript", "bin");
        string bin = Path.Combine(source, ".bin");
        Directory.CreateDirectory(package);
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(package, "tsc"), "original");
        string fileTarget = Path.Combine("..", "typescript", "bin", "tsc");
        try
        {
            File.CreateSymbolicLink(Path.Combine(bin, "tsc"), fileTarget);
            Directory.CreateSymbolicLink(Path.Combine(source, "linked-package"), "typescript");
            File.CreateSymbolicLink(Path.Combine(bin, "missing"), "missing-target");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
        }

        CopyDirectory(source, destination);

        new FileInfo(Path.Combine(destination, ".bin", "tsc")).LinkTarget.Should().Be(fileTarget);
        new DirectoryInfo(Path.Combine(destination, "linked-package")).LinkTarget.Should().Be("typescript");
        new FileInfo(Path.Combine(destination, ".bin", "missing")).LinkTarget.Should().Be("missing-target");
        File.WriteAllText(Path.Combine(source, "typescript", "bin", "tsc"), "changed");
        File.ReadAllText(Path.Combine(destination, ".bin", "tsc")).Should().Be("original");
        File.ReadAllText(Path.Combine(destination, "linked-package", "bin", "tsc")).Should().Be("original");
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (FileSystemInfo entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            string path = Path.Combine(destination, entry.Name);
            if (entry.LinkTarget is string target)
            {
                if (entry is DirectoryInfo)
                {
                    Directory.CreateSymbolicLink(path, target);
                }
                else
                {
                    File.CreateSymbolicLink(path, target);
                }
            }
            else if (entry is DirectoryInfo)
            {
                CopyDirectory(entry.FullName, path);
            }
            else
            {
                File.Copy(entry.FullName, path);
            }
        }
    }

    private static async Task RunAsync(string command, string workingDirectory, string[] arguments, string? setupGuidance = null)
    {
        // npm's Windows launcher is a batch script, which must run through cmd.exe.
        ProcessStartInfo startInfo = OperatingSystem.IsWindows() && command == "npm"
            ? new("cmd.exe") { ArgumentList = { "/d", "/c", "npm.cmd" } }
            : new(command);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.WorkingDirectory = workingDirectory;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start().Should().BeTrue($"{command} must start. {setupGuidance}");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            throw new InvalidOperationException(setupGuidance ?? $"{command} was not found. Install it and add it to PATH.", exception);
        }

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> standardError = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        string log = await standardOutput + await standardError;
        process.ExitCode.Should().Be(0, $"{command} {string.Join(' ', arguments)} must succeed. {setupGuidance}{Environment.NewLine}{log}");
    }

    private async Task<string> CreateProjectAsync(string language)
    {
        Directory.CreateDirectory(_root);
        string template = Path.Combine(AppContext.BaseDirectory, "content", "templates", language, "project");
        string hive = Path.Combine(_root, "hive");
        string project = Path.Combine(_root, "project");
        await RunAsync("dotnet", _root, ["new", "install", template, "--debug:custom-hive", hive]);
        await RunAsync("dotnet", _root, ["new", "func-node", "--name", "app", "--output", project, "--debug:custom-hive", hive]);
        return project;
    }

    private sealed class NpmFactAttribute : FactAttribute
    {
        public NpmFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
            => Explicit = true;
    }
}
