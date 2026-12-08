// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Python;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands;

public sealed class PythonTemplateInitTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Init_UvProjectInParentWorkspace_FailsAfterScaffoldingWithoutSync(bool explicitUv)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-python-workspace-{Guid.NewGuid():N}");
        string output = Path.Combine(root, "apps", "my-app");
        TestInteractionService interaction = new();
        RuntimeWorkloadInfo python = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.Python") with
        {
            Instance = new PythonWorkload(new StackDescriptor("python", "python", "Python")),
            TemplateRoot = Path.Combine(AppContext.BaseDirectory, "test-templates", "python"),
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([python]);
        IFunctionsProjectResolver resolver = Substitute.For<IFunctionsProjectResolver>();
        resolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Unrecognized("no project"));
        object? runner = null;
        ITemplaterFactory? templaterFactory = null;
        try
        {
            Directory.CreateDirectory(root);
            string workspaceManifest = "[tool.uv.workspace]\nmembers = [\"apps/*\"]\n";
            File.WriteAllText(Path.Combine(root, "pyproject.toml"), workspaceManifest);

            FuncRootCommand command = TestParser.CreateRootWithWorkload(interaction, python, builder =>
            {
                python.Instance.Configure(builder);
                Type runnerType = builder.Services.Single(service => service.ServiceType.Name == "IUvSyncRunner").ServiceType;
                runner = Substitute.For([runnerType], []);
                builder.Services.AddSingleton(runnerType, runner);
                builder.Services.AddSingleton(workloads);
                builder.Services.AddSingleton(resolver);
                builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(root, "home")));
                builder.Services.AddTemplating();
                builder.Services.AddSingleton<ITemplaterFactory>(services =>
                    templaterFactory = ActivatorUtilities.CreateInstance<TemplaterFactory>(services));
            });

            string[] options = explicitUv ? ["--package-manager", "uv"] : [];
            int exit = await command.Parse([
                "init", "--stack", "python", "--output", output, .. options, "--python-version", "3.15",
            ]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exit.Should().NotBe(0, interaction.AllOutput);
            File.ReadAllText(Path.Combine(root, "pyproject.toml")).Should().Be(workspaceManifest);
            File.Exists(Path.Combine(output, "function_app.py")).Should().BeTrue();
            File.Exists(Path.Combine(output, "host.json")).Should().BeTrue();
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeTrue();
            File.ReadAllText(Path.Combine(output, "pyproject.toml")).Should().Contain("name = \"my-app\"");
            File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be("3.15");
            runner!.ReceivedCalls().Should().BeEmpty();
            interaction.AllOutput.Should().Contain("non-root member of a uv workspace")
                .And.Contain("independent uv project")
                .And.Contain("exclude")
                .And.Contain("[tool.uv.workspace]");
            string manualInstructions = interaction.Lines.Single(line => line.StartsWith("Manual instructions:", StringComparison.Ordinal));
            manualInstructions.Should().StartWith("Manual instructions: Resolve any errors above")
                .And.Contain("uv sync");
        }
        finally
        {
            (templaterFactory as IDisposable)?.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(null, "uv", 0, true, false, null, false, "3.15")]
    [InlineData(null, "uv", 0, true, true, null, false, null)]
    [InlineData(null, "uv", -1, false, false, null, false, "3.15")]
    [InlineData("pip", "pip", 0, false, false, null, false, "3.15")]
    [InlineData("uv", "uv", 0, true, false, null, false, "3.15")]
    [InlineData("uv", "uv", 0, true, false, null, false, null)]
    [InlineData("UV", "uv", 0, true, true, null, false, "3.15")]
    [InlineData("uv", "uv", -1, false, false, null, false, "3.15")]
    [InlineData("uv", "uv", 2, true, false, null, false, "3.15")]
    [InlineData("invalid", "invalid", 0, true, false, null, false, "3.15")]
    [InlineData("uv", "conflict", 0, true, false, null, false, "3.15")]
    [InlineData(null, "uv", 0, true, true, "uv.lock", false, "3.15")]
    [InlineData(null, "uv", 0, true, false, "pyproject.toml", true, "3.15")]
    [InlineData(null, "conflict", 0, true, false, "pyproject.toml", false, "3.15")]
    [InlineData("pip", "pip", 0, true, false, "uv.lock", false, "3.15")]
    [InlineData("pip", "pip", 0, true, false, "pyproject.toml", true, "3.15")]
    [InlineData(null, "pip", 0, true, false, "poetry.lock", false, "3.15")]
    [InlineData("uv", "uv", 0, true, false, "poetry.lock", false, "3.15")]
    [InlineData(null, "pip", 0, true, false, "requirements.txt", true, "3.15")]
    [InlineData("uv", "uv", 0, true, false, "requirements.txt", false, "3.15")]
    public async Task Init_UsesShippedPythonTemplate(
        string? choice, string expected, int restoreExit, bool runnerAvailable, bool named, string? evidence, bool reinitialize, string? pythonVersion)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-python-{Guid.NewGuid():N}");
        string output = Path.Combine(root, "My App");
        TestInteractionService interaction = new();
        RuntimeWorkloadInfo python = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.Python") with
        {
            Instance = new PythonWorkload(new StackDescriptor("python", "python", "Python")),
            TemplateRoot = Path.Combine(AppContext.BaseDirectory, "test-templates", "python"),
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([python]);
        IFunctionsProjectResolver resolver = Substitute.For<IFunctionsProjectResolver>();
        resolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Unrecognized("no project"));
        object? runner = null;
        ITemplaterFactory? templaterFactory = null;
        try
        {
            if (evidence is not null)
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, evidence), evidence == "pyproject.toml" ? "[tool.uv]\n" : "existing");
            }

            if (expected == "invalid" || (expected == "conflict" && evidence is null))
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, expected == "conflict" ? "pyproject.toml" : "sentinel.txt"), "preserve");
            }

            FuncRootCommand command = TestParser.CreateRootWithWorkload(interaction, python, builder =>
            {
                python.Instance.Configure(builder);
                Type runnerType = builder.Services.Single(service => service.ServiceType.Name == "IUvSyncRunner").ServiceType;
                runner = Substitute.For([runnerType], []);
                var call = (Task<(int, bool)>)runnerType.GetMethod("RunAsync")!.Invoke(
                    runner, [Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()])!;
                call.Returns(Task.FromResult((restoreExit, runnerAvailable)));
                builder.Services.AddSingleton(runnerType, runner);
                builder.Services.AddSingleton(workloads);
                builder.Services.AddSingleton(resolver);
                builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(root, "home")));
                builder.Services.AddTemplating();
                builder.Services.AddSingleton<ITemplaterFactory>(services =>
                    templaterFactory = ActivatorUtilities.CreateInstance<TemplaterFactory>(services));
            });

            string[] options = choice is null ? [] : ["--package-manager", choice];
            string[] force = expected == "invalid" || reinitialize ? ["--force"] : [];
            string[] selection = named ? ["func-python"] : ["--stack", "python"];
            string[] versionOption = pythonVersion is null ? [] : ["--python-version", pythonVersion];
            int exit = await command.Parse(["init", .. selection, "--output", output, .. force, .. options, .. versionOption])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            if (expected is "invalid" or "conflict")
            {
                exit.Should().Be(1);
                File.ReadAllText(Path.Combine(output, expected == "conflict" ? "pyproject.toml" : "sentinel.txt"))
                    .Should().Be(evidence == "pyproject.toml" ? "[tool.uv]\n" : "preserve");
                File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
                runner!.ReceivedCalls().Should().BeEmpty();
                return;
            }

            bool restoreFailed = expected == "uv" && (!runnerAvailable || restoreExit != 0);
            exit.Should().Be(restoreFailed ? 1 : 0, interaction.AllOutput);
            File.Exists(Path.Combine(output, "requirements.txt"))
                .Should().Be(expected == "pip" || (!reinitialize && evidence == "requirements.txt"));
            File.Exists(Path.Combine(output, "pyproject.toml")).Should().Be(expected == "uv");
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeTrue();
            if (!reinitialize && evidence is not null)
            {
                File.ReadAllText(Path.Combine(output, evidence)).Should().Be("existing");
            }

            if (expected == "uv")
            {
                File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be(pythonVersion ?? "3.15");
                File.ReadAllText(Path.Combine(output, "pyproject.toml")).Should().Contain("name = \"my-app\"");
                runner!.ReceivedCalls().Should().ContainSingle()
                    .Which.GetArguments()[0].Should().Be(output);
                if (restoreFailed)
                {
                    interaction.AllOutput.Should().Contain("Manual instructions").And.Contain("uv sync");
                }
            }
            else
            {
                File.Exists(Path.Combine(output, ".python-version")).Should().BeFalse();
                runner!.ReceivedCalls().Should().BeEmpty();
            }
        }
        finally
        {
            (templaterFactory as IDisposable)?.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
