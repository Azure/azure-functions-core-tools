// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.DotNet;
using Azure.Functions.Cli.Workloads.Node;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Commands;

public sealed class NewCommandProgramTests(ITestOutputHelper output)
{
    private const string DotNetConfig = """{"stack":{"runtime":"dotnet"}}""";

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task Program_New_WithoutProject_LeavesTargetUnchanged(bool exists, bool force, bool list)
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
            List<string> args = list
                ? ["new", "--output", project, "--non-interactive"]
                : ["new", "HttpTrigger", "--output", project, "--non-interactive"];
            if (force)
            {
                args.Add("--force");
            }

            if (list)
            {
                args.AddRange(["--list", "--format", "json"]);
            }
            else
            {
                args.AddRange(["--name", "Example"]);
            }

            CliProcessTestRunner.CliResult result = await runner.RunAsync(
                directory, paths.Home, workloads.Home, directory, args, cancellation.Token);

            result.ExitCode.Should().Be(1, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            string expectedError = !exists ? "The specified path does not exist"
                : list ? "temporarily unavailable" : "does not identify an installed";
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

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("http", false, 0)]
    [InlineData("missing", false, 1)]
    [InlineData("http", true, 1)]
    [InlineData("http", false, 0, "")]
    [InlineData("http", false, 1, "Bogus")]
    [InlineData("http", false, 1, null, "os")]
    [InlineData("http", false, 1, null, "unknown")]
    [InlineData("http", false, 1, null, "model")]
    [InlineData("http", false, 1, null, "detection")]
    [InlineData("http", false, 1, null, "multiple")]
    public async Task Program_New_JsonContainsOnlyResultDespiteCachedUpdate(
        string template, bool missingNameValue, int expectedExit, string? authLevel = null, string? constraint = null)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-new-advisory-");
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            CliConfigurationPathsOptions paths = new(Path.Combine(root.FullName, "home"));
            WorkloadPathsOptions workloads = new(Path.Combine(root.FullName, "workloads"));
            DirectoryInfo project = root.CreateSubdirectory("project");
            project.CreateSubdirectory(".func");
            bool detectionFailure = constraint == "detection";
            string config = detectionFailure ? """{"stack":{"runtime":"node","language":"javascript"}}""" : DotNetConfig;
            string projectFile = detectionFailure ? "package.json" : "App.csproj";
            string projectContent = detectionFailure ? "{ invalid json" : "<Project />";
            await File.WriteAllTextAsync(CliConfigurationPathsOptions.GetProjectConfigPath(project), config, token);
            await File.WriteAllTextAsync(Path.Combine(project.FullName, projectFile), projectContent, token);
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);

            Type stack = detectionFailure ? typeof(NodeWorkload) : typeof(DotNetWorkload);
            string assembly = Path.GetFileName(stack.Assembly.Location);
            WorkloadEntry entry = new()
            {
                PackageId = "Test.DotNet",
                PackageVersion = "1.0.0",
                EntryPoint = new EntryPointSpec { AssemblyPath = assembly, Type = stack.FullName! },
                Stack = detectionFailure
                    ? new StackDescriptor("node", "node", "Node")
                    : new StackDescriptor("dotnet", "dotnet-isolated", ".NET"),
                TemplateRoot = "templates",
            };
            string payload = workloads.GetInstallDirectory(entry.PackageId, entry.PackageVersion);
            Directory.CreateDirectory(payload);
            File.Copy(stack.Assembly.Location, Path.Combine(payload, assembly));
            InstalledWorkloadPackage.WriteMetadata(payload, entry);
            string os = OperatingSystem.IsWindows() ? "Linux" : "Windows";
            string? constraints = constraint switch
            {
                "os" => $$"""{ "platform": { "type": "os", "args": "{{os}}" } }""",
                "unknown" => """{"rule":{"type":"not-registered"}}""",
                "model" or "detection" =>
                    """{"rule":{"type":"func-stack","args":{"name":"dotnet","attributes":{"programmingModel":"v4"}}}}""",
                "multiple" => $$"""
                    {
                      "platform": { "type": "os", "args": "{{os}}" },
                      "model": { "type": "func-stack", "args": { "name": "dotnet", "attributes": { "programmingModel": "v4" } } }
                    }
                    """,
                _ => null,
            };
            TemplateFixtures.WriteFunctionTemplate(
                Path.Combine(payload, entry.TemplateRoot),
                "Test.Http",
                detectionFailure ? "JavaScript" : "C#",
                authLevelChoices: ["Anonymous", "Function", "Admin"],
                constraints: constraints);
            await new WorkloadStore(workloads).SaveWorkloadAsync(entry, token);
            List<string> args = ["new", template, "--format=JSON"];
            if (authLevel is not null)
            {
                args.AddRange(["--auth-level", authLevel]);
            }

            args.Add("--name");
            if (!missingNameValue)
            {
                args.Add("Orders");
            }

            CliProcessTestRunner.CliResult result = await new CliProcessTestRunner(output)
                .RunAsync(root.FullName, paths.Home, workloads.Home, project.FullName, args, token);

            result.ExitCode.Should().Be(expectedExit, "stderr: {0}", result.StandardError);
            using var document = JsonDocument.Parse(result.StandardOutput);
            if (expectedExit == 0)
            {
                document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(0);
                document.RootElement.GetProperty("post_action_status").GetString().Should().Be("success");
                document.RootElement.GetProperty("template").GetString().Should().Be("Test.Http");
                File.ReadAllText(Path.Combine(project.FullName, "Orders.cs")).Should().Be($"class Orders {{ {authLevel ?? "Function"} }}");
            }
            else
            {
                document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(expectedExit);
                string expectedError = constraint == "os" ? "os (Restricted)"
                    : detectionFailure ? "Could not detect project attributes"
                    : constraint is not null ? "(NotEvaluated)"
                    : authLevel is not null ? "Invalid value"
                    : missingNameValue ? "--name"
                    : "No function item template";
                result.StandardError.Should().Contain(expectedError);
                document.RootElement.GetProperty("error").GetString().Should().Contain(expectedError);
                if (constraint == "model")
                {
                    document.RootElement.GetProperty("error").GetString().Should()
                        .Contain("programmingModel").And.Contain("could not detect").And.NotContain("Run 'func init'");
                }
                else if (constraint == "unknown")
                {
                    document.RootElement.GetProperty("error").GetString().Should().Contain("Report this to the template author.");
                }
                else if (constraint == "multiple")
                {
                    string error = document.RootElement.GetProperty("error").GetString()!;
                    error.Should().Contain("os (Restricted)").And.Contain("func-stack (NotEvaluated)");
                    error.Split(Environment.NewLine).Should().HaveCount(2);
                    result.StandardError.Split(Environment.NewLine)
                        .Count(line => line.StartsWith("Error:", StringComparison.Ordinal)).Should().Be(2);
                }

                File.Exists(Path.Combine(project.FullName, "Orders.cs")).Should().BeFalse();
                Directory.EnumerateFiles(project.FullName, "*", SearchOption.AllDirectories).Should().HaveCount(2);
                File.ReadAllText(CliConfigurationPathsOptions.GetProjectConfigPath(project)).Should().Be(config);
                File.ReadAllText(Path.Combine(project.FullName, projectFile)).Should().Be(projectContent);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false, true)]
    public async Task Program_New_JsonPostActions_EmitsOneResultAndKeepsFiles(bool registered, bool succeeds, bool throws, bool runScript = false)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-new-post-actions-");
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
            WorkloadStore store = new(workloads);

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
            InstalledWorkloadPackage.WriteMetadata(payload, entry);
            Guid actionId = runScript ? PostActionDispatcher.RunScriptActionId : new("B5E7292B-D023-4BD0-B02F-4F271FBD8A74");
            string templates = Path.Combine(payload, entry.TemplateRoot);
            TemplateFixtures.WriteFunctionTemplate(templates, "Test.Http", "C#", postActionId: actionId);
            string configPath = Path.Combine(templates, "Test.Http", ".template.config", "template.json");
            JsonNode config = JsonNode.Parse(await File.ReadAllTextAsync(configPath, token))!;
            config["postActions"]![0]!["args"] = new JsonObject
            {
                ["succeeds"] = succeeds ? "true" : "false",
                ["throws"] = throws ? "true" : "false",
            };
            await File.WriteAllTextAsync(configPath, config.ToJsonString(), token);
            await store.SaveWorkloadAsync(entry, token);

            if (registered)
            {
                const string fixtureAssembly = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.dll";
                WorkloadEntry fixture = new()
                {
                    PackageId = "Test.PostActions",
                    PackageVersion = "1.0.0",
                    EntryPoint = new EntryPointSpec
                    {
                        AssemblyPath = fixtureAssembly,
                        Type = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.NewCommandPostActionWorkload",
                    },
                };
                string fixturePayload = workloads.GetInstallDirectory(fixture.PackageId, fixture.PackageVersion);
                Directory.CreateDirectory(fixturePayload);
                File.Copy(Path.Combine(AppContext.BaseDirectory, "tools", "any", fixtureAssembly),
                    Path.Combine(fixturePayload, fixtureAssembly));
                InstalledWorkloadPackage.WriteMetadata(fixturePayload, fixture);
                await store.SaveWorkloadAsync(fixture, token);
            }

            CliProcessTestRunner runner = new(output);
            CliProcessTestRunner.CliResult result = await runner.RunAsync(
                root.FullName, paths.Home, workloads.Home, project.FullName,
                ["new", "http", "--format", "json", "--name", "Orders"], token);

            // A declined script succeeds as in func init; a throwing processor surfaces as an unexpected error.
            int expectedExit = runScript || (registered && succeeds && !throws) ? 0 : 1;
            result.ExitCode.Should().Be(expectedExit, "stderr: {0}", result.StandardError);
            using var document = JsonDocument.Parse(result.StandardOutput);
            JsonElement json = document.RootElement;
            json.GetProperty("success").GetBoolean().Should().Be(expectedExit == 0);
            json.GetProperty("exit_code").GetInt32().Should().Be(expectedExit);
            if (!throws)
            {
                string expectedStatus = runScript ? "cancelled" : expectedExit == 0 ? "success" : "failure";
                json.GetProperty("post_action_status").GetString().Should().Be(expectedStatus);
                json.GetProperty("files").EnumerateArray().Select(file => file.GetString()).Should().Equal("./Orders.cs");
            }

            File.ReadAllText(Path.Combine(project.FullName, "Orders.cs")).Should().Be("class Orders { Function }");
            result.StandardError.Should().Contain("Processing post-creation actions...");
            if (runScript)
            {
                result.StandardError.Should().Contain("Execution of 'Run script' post action is not allowed.");
                json.TryGetProperty("error", out _).Should().BeFalse();
            }
            else if (throws)
            {
                // Program's fallback result for an unexpected error has no function details.
                const string thrown = "An unexpected error occurred: Fixture processor failed.";
                result.StandardError.Should().Contain(thrown);
                json.GetProperty("error").GetString().Should().Be(thrown);
                json.TryGetProperty("files", out _).Should().BeFalse();
            }
            else if (expectedExit != 0)
            {
                result.StandardError.Should()
                    .Contain(registered ? "Post action failed." : $"Post action '{actionId}' is not supported.")
                    .And.Contain("Register the function manually.")
                    .And.Contain("post-creation actions did not");
                json.GetProperty("error").GetString().Should().Contain("post-creation actions did not complete");
            }
            else
            {
                json.TryGetProperty("error", out _).Should().BeFalse();
            }

            const string processorOutput = "Fixture processor output.";
            result.StandardOutput.Should().NotContain(processorOutput);
            if (registered)
            {
                result.StandardError.Should().Contain(processorOutput);
            }
            else
            {
                result.StandardError.Should().NotContain(processorOutput);
            }

            CliProcessTestRunner.CliResult plain = await runner.RunAsync(
                root.FullName, paths.Home, workloads.Home, project.FullName,
                ["new", "http", "--name", "PlainOrders"], token);
            plain.ExitCode.Should().Be(result.ExitCode);
            File.Exists(Path.Combine(project.FullName, "PlainOrders.cs")).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("json")]
    [InlineData("plain")]
    public async Task Program_New_AllowedScriptWritingToStdout_KeepsJsonResultAlone(string format)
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
            InstalledWorkloadPackage.WriteMetadata(payload, entry);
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
                ["new", "http", "--name", "Orders", "--allow-scripts", "yes", "--format", format], token);

            result.ExitCode.Should().Be(0, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
            File.Exists(Path.Combine(project.FullName, "Orders.cs")).Should().BeTrue();
            File.Exists(Path.Combine(project.FullName, "script-ran.txt")).Should().BeTrue();
            if (format == "json")
            {
                using var document = JsonDocument.Parse(result.StandardOutput);
                document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
                document.RootElement.GetProperty("post_action_status").GetString().Should().Be("success");
                result.StandardOutput.Should().NotContain(marker);
                result.StandardError.Should().Contain(marker);
            }
            else
            {
                result.StandardOutput.Should().Contain(marker);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("plain")]
    [InlineData("json")]
    public async Task Program_New_ListWithoutInitialization_ReportsUnavailable(string format)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-new-list-");
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            CliConfigurationPathsOptions paths = new(Path.Combine(root.FullName, "home"));
            WorkloadPathsOptions workloads = new(Path.Combine(root.FullName, "workloads"));
            DirectoryInfo project = root.CreateSubdirectory("project");
            Directory.CreateDirectory(paths.Home);
            await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);
            CliProcessTestRunner.CliResult result = await new CliProcessTestRunner(output).RunAsync(
                root.FullName,
                paths.Home,
                workloads.Home,
                project.FullName,
                ["new", "--list", "--format", format],
                token);

            result.ExitCode.Should().Be(1);
            result.StandardError.Should().Contain("temporarily unavailable").And.NotContain("func init");
            Directory.EnumerateFileSystemEntries(project.FullName).Should().BeEmpty();
            if (format == "json")
            {
                using var document = JsonDocument.Parse(result.StandardOutput);
                document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
                document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(1);
                document.RootElement.GetProperty("error").GetString().Should().Contain("temporarily unavailable");
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("new", "--help")]
    [InlineData("init", "--help")]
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
