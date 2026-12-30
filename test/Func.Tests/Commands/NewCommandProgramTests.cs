// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.DotNet;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Commands;

public sealed class NewCommandProgramTests(ITestOutputHelper output)
{
    private const string DotNetConfig = """{"stack":{"runtime":"dotnet"}}""";

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("has moved", "init")]
    [InlineData("Specify a template name after 'azfunc new'.", "new", "--name", "example")]
    [InlineData("Unrecognized option '--auth-level'.", "new", "--auth-level", "anonymous")]
    [InlineData("Specify a template name after 'azfunc new create'.", "new", "create")]
    [InlineData("does not take a template name", "new", "app", "example")]
    [InlineData("The subcommand or template name must immediately follow", "new", "--name", "example", "app")]
    [InlineData("The subcommand or template name must immediately follow", "new", "--language", "node", "app")]
    [InlineData("The subcommand or template name must immediately follow", "new", "--name", "example", "HttpTrigger")]
    [InlineData("The subcommand or template name must immediately follow", "new", "create", "--name", "example", "HttpTrigger")]
    [InlineData("reserved for future use", "new", "--force", "app")]
    [InlineData("reserved for future use", "new", "app", "--force=garbage")]
    [InlineData("reserved for future use", "new", "--force=false", "create", "app")]
    [InlineData("reserved for future use", "new", "create", "app", "--force", "false")]
    public async Task Program_RejectsInvalidCreationBeforeWriting(string diagnostic, params string[] args)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("func-new-grammar-");
        string project = Path.Combine(directory.FullName, "project");
        CliConfigurationPathsOptions paths = new(Path.Combine(directory.FullName, "home"));
        WorkloadPathsOptions workloads = new(Path.Combine(directory.FullName, "workloads"));
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);
            string[] invocation = args[0] == "init" ? args : [.. args, "--output", project];

            CliProcessTestRunner.CliResult result = await new CliProcessTestRunner(output).RunAsync(
                directory.FullName, paths.Home, workloads.Home, directory.FullName, invocation, token);

            result.ExitCode.Should().Be(1, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            result.StandardError.Should().Contain(diagnostic);
            Directory.Exists(project).Should().BeFalse();
            File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(directory)).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("new")]
    [InlineData("new", "-o", "project")]
    [InlineData("new", "create")]
    public async Task Program_NewWithoutTemplate_ShowsGuidanceWithoutWriting(params string[] args)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("func-new-overview-");
        CliConfigurationPathsOptions paths = new(Path.Combine(directory.FullName, "home"));
        WorkloadPathsOptions workloads = new(Path.Combine(directory.FullName, "workloads"));
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);
            CliProcessTestRunner runner = new(output);
            CliProcessTestRunner.CliResult help = await runner.RunAsync(
                directory.FullName, paths.Home, workloads.Home, directory.FullName, ["new", "--help"], token);
            help.ExitCode.Should().Be(0);

            CliProcessTestRunner.CliResult result = await runner.RunAsync(
                directory.FullName, paths.Home, workloads.Home, directory.FullName, args, token);

            result.ExitCode.Should().Be(0, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            if (args.Contains("create"))
            {
                result.StandardOutput.Should().Contain("Usage").And.Contain("azfunc new create");
                result.StandardOutput.Should().NotContain("Installed template examples");
            }
            else
            {
                result.StandardOutput.Should().Contain("Installed template examples").And.Contain("azfunc new search <term>");
                string helpOutput = help.StandardOutput.Split(
                    $"{Environment.NewLine}A newer version of Azure Functions CLI is available",
                    StringSplitOptions.None)[0].TrimEnd();
                result.StandardOutput.Should().StartWith(helpOutput);
            }

            Directory.Exists(Path.Combine(directory.FullName, "project")).Should().BeFalse();
            File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(directory)).Should().BeFalse();
            Directory.Exists(Path.Combine(paths.Home, "templates")).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Program_New_WithoutUsableProject_LeavesTargetUnchanged(bool exists, bool force)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"func-new-process-{Guid.NewGuid():N}");
        string project = Path.Combine(directory, "project");
        string configDirectory = Path.Combine(project, ".func");
        CliConfigurationPathsOptions paths = new(Path.Combine(directory, "home"));
        WorkloadPathsOptions workloads = new(Path.Combine(directory, "workloads"));
        CliProcessTestRunner runner = new(output);
        using CancellationTokenSource cancellation = new(CliProcessTestRunner.ExecutionTimeout);

        try
        {
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "1.0.0", cancellation.Token);
            if (exists)
            {
                Directory.CreateDirectory(configDirectory);
                Directory.CreateDirectory(Path.Combine(project, "empty"));
                await File.WriteAllTextAsync(Path.Combine(configDirectory, "config.json"),
                    """{"stack":{"runtime":"node"},"custom":"keep"}""", cancellation.Token);
                await File.WriteAllTextAsync(Path.Combine(project, "host.json"), "{}", cancellation.Token);
                await File.WriteAllTextAsync(Path.Combine(project, "function.js"), "// keep", cancellation.Token);
            }

            string[] entriesBefore = exists ? Directory.GetFileSystemEntries(project, "*", SearchOption.AllDirectories) : [];
            Dictionary<string, byte[]> filesBefore = exists
                ? Directory.GetFiles(project, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes)
                : [];
            List<string> args = ["new", "HttpTrigger", "--output", project, "--non-interactive", "--name", "Example"];
            if (force)
            {
                args.Add("--force");
            }

            CliProcessTestRunner.CliResult result = await runner.RunAsync(
                directory, paths.Home, workloads.Home, directory, args, cancellation.Token);

            result.ExitCode.Should().Be(1, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            string expectedError = force ? "reserved for future use"
                : "No installed template has the name or identity";
            result.StandardError.Should().Contain(expectedError);
            Directory.Exists(project).Should().Be(exists);
            if (exists)
            {
                Directory.GetFileSystemEntries(project, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(entriesBefore);
                foreach ((string path, byte[] bytes) in filesBefore)
                {
                    (await File.ReadAllBytesAsync(path, cancellation.Token)).Should().Equal(bytes);
                }
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Program_New_AllowedScriptWritingToStdout_ReportsScriptOutput()
    {
        const string marker = "ScriptStdoutMarker";
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-new-script-stdout-");
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            CliConfigurationPathsOptions paths = new(Path.Combine(root.FullName, "home"));
            WorkloadPathsOptions workloads = new(Path.Combine(root.FullName, "workloads"));
            DirectoryInfo project = root.CreateSubdirectory("project");
            project.CreateSubdirectory(".func");
            await File.WriteAllTextAsync(CliConfigurationPathsOptions.GetProjectConfigPath(project), DotNetConfig, token);
            await File.WriteAllTextAsync(Path.Combine(project.FullName, "App.csproj"), "<Project />", token);
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);

            Type stack = typeof(DotNetWorkload);
            string assembly = Path.GetFileName(stack.Assembly.Location);
            WorkloadEntry entry = new()
            {
                PackageId = "Test.DotNet",
                PackageVersion = "1.0.0",
                EntryPoint = new EntryPointSpec { AssemblyPath = assembly, Type = stack.FullName! },
                Stack = new StackDescriptor("dotnet", "dotnet-isolated", ".NET"),
                TemplateRoot = "templates",
            };
            string payload = workloads.GetInstallDirectory(entry.PackageId, entry.PackageVersion);
            Directory.CreateDirectory(payload);
            File.Copy(stack.Assembly.Location, Path.Combine(payload, assembly));
            string templates = Path.Combine(payload, entry.TemplateRoot);
            TemplateFixtures.WriteFunctionTemplate(templates, "Test.Http", "C#", postActionId: PostActionDispatcher.RunScriptActionId);
            string configPath = Path.Combine(templates, "Test.Http", ".template.config", "template.json");
            JsonNode config = JsonNode.Parse(await File.ReadAllTextAsync(configPath, token))!;
            config["postActions"]![0]!["args"] = OperatingSystem.IsWindows()
                ? new JsonObject
                {
                    ["executable"] = "cmd.exe",
                    ["args"] = $"/d /c \"echo {marker}& echo ran>script-ran.txt\"",
                    ["redirectStandardOutput"] = "false",
                }
                : new JsonObject
                {
                    ["executable"] = "sh",
                    ["args"] = $"-c \"echo {marker}; echo ran > script-ran.txt\"",
                    ["redirectStandardOutput"] = "false",
                };
            await File.WriteAllTextAsync(configPath, config.ToJsonString(), token);
            await new WorkloadStore(workloads).SaveWorkloadAsync(entry, token);

            CliProcessTestRunner.CliResult result = await new CliProcessTestRunner(output).RunAsync(
                root.FullName, paths.Home, workloads.Home, project.FullName,
                ["new", "http", "--name", "Orders", "--allow-scripts", "yes"], token);

            result.ExitCode.Should().Be(0, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            File.Exists(Path.Combine(project.FullName, "Orders.cs")).Should().BeTrue();
            File.Exists(Path.Combine(project.FullName, "script-ran.txt")).Should().BeTrue();
            result.StandardOutput.Should().Contain(marker);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("new", "--help")]
    [InlineData("new", "app", "--help")]
    [InlineData("new", "create", "--help")]
    [InlineData("workload", "list")]
    [InlineData("version")]
    public async Task Program_CommandTree_InitializesWithoutLegacyServices(params string[] args)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"func-command-startup-{Guid.NewGuid():N}");
        CliConfigurationPathsOptions paths = new(Path.Combine(directory, "home"));
        WorkloadPathsOptions workloads = new(Path.Combine(directory, "workloads"));
        CliProcessTestRunner runner = new(output);
        using CancellationTokenSource cancellation = new(CliProcessTestRunner.ExecutionTimeout);

        try
        {
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "1.0.0", cancellation.Token);

            CliProcessTestRunner.CliResult result = await runner.RunAsync(
                directory, paths.Home, workloads.Home, directory, args, cancellation.Token);

            result.ExitCode.Should().Be(0, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            result.StandardOutput.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
