// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Azure.Functions.Cli.Workloads.Templates.Node.Tests;

public sealed class NodeTemplateBuildTests : IDisposable
{
    private const string OptInVariable = "FUNC_NODE_TEMPLATE_BUILD_TESTS";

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

    [NpmFact]
    [Trait("Category", "Integration")]
    public async Task TypeScript_Rebuild_RemovesDeletedFunctions()
    {
        string project = await CreateProjectAsync("typescript");
        string? nodeModules = Environment.GetEnvironmentVariable("NODE_TEMPLATE_TEST_NODE_MODULES");
        if (!string.IsNullOrEmpty(nodeModules))
        {
            CopyDirectory(nodeModules, Path.Combine(project, "node_modules"));
        }
        else
        {
            await RunAsync("npm", project, "install", "--no-audit", "--no-fund");
        }

        string source = Path.Combine(project, "src", "functions", "HelloWorld.ts");
        string output = Path.Combine(project, "dist", "src", "functions", "HelloWorld.js");
        await RunAsync("npm", project, "run", "build");
        File.Exists(output).Should().BeTrue();

        File.Delete(source);
        await RunAsync("npm", project, "run", "build");
        File.Exists(output).Should().BeFalse();
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (string directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static async Task RunAsync(string command, string workingDirectory, params string[] arguments)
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
        using Process process = Process.Start(startInfo)!;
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
        process.ExitCode.Should().Be(0, $"{command} {string.Join(' ', arguments)} must succeed:{Environment.NewLine}{log}");
    }

    private async Task<string> CreateProjectAsync(string language)
    {
        Directory.CreateDirectory(_root);
        string template = Path.Combine(AppContext.BaseDirectory, "content", "templates", language, "project");
        string hive = Path.Combine(_root, "hive");
        string project = Path.Combine(_root, "project");
        await RunAsync("dotnet", _root, "new", "install", template, "--debug:custom-hive", hive);
        await RunAsync("dotnet", _root, "new", "func-node", "--name", "app", "--output", project, "--debug:custom-hive", hive);
        return project;
    }

    private sealed class NpmFactAttribute : FactAttribute
    {
        public NpmFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable(OptInVariable) != "1")
            {
                Skip = $"Set {OptInVariable}=1 to build a generated TypeScript project. Requires Node.js, npm, and access to the npm registry (or NODE_TEMPLATE_TEST_NODE_MODULES).";
            }
        }
    }
}
