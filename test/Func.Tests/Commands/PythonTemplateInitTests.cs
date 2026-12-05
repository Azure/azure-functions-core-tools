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
    [InlineData(null, "pip", 0, true, false)]
    [InlineData("pip", "pip", 0, false, false)]
    [InlineData("uv", "uv", 0, true, false)]
    [InlineData("UV", "uv", 0, true, true)]
    [InlineData("uv", "uv", -1, false, false)]
    [InlineData("uv", "uv", 2, true, false)]
    [InlineData("invalid", "invalid", 0, true, false)]
    [InlineData("uv", "conflict", 0, true, false)]
    public async Task Init_UsesShippedPythonTemplate(
        string? choice, string expected, int restoreExit, bool runnerAvailable, bool named)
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
            if (expected is "invalid" or "conflict")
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
            string[] force = expected == "invalid" ? ["--force"] : [];
            string[] selection = named ? ["func-python"] : ["--stack", "python"];
            int exit = await command.Parse(["init", .. selection, "--output", output, .. force, .. options, "--python-version", "3.15"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            if (expected is "invalid" or "conflict")
            {
                exit.Should().Be(1);
                File.ReadAllText(Path.Combine(output, expected == "conflict" ? "pyproject.toml" : "sentinel.txt"))
                    .Should().Be("preserve");
                File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
                runner!.ReceivedCalls().Should().BeEmpty();
                return;
            }

            bool restoreFailed = expected == "uv" && (!runnerAvailable || restoreExit != 0);
            exit.Should().Be(restoreFailed ? 1 : 0, interaction.AllOutput);
            File.Exists(Path.Combine(output, "requirements.txt")).Should().Be(expected == "pip");
            File.Exists(Path.Combine(output, "pyproject.toml")).Should().Be(expected == "uv");
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeTrue();
            if (expected == "uv")
            {
                File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be("3.15");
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
