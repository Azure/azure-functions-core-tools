// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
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
    [InlineData(true, null, "uv", true)]
    [InlineData(false, null, "pip", true)]
    [InlineData(true, "pip", "pip", true)]
    [InlineData(false, "uv", "uv", true)]
    [InlineData(false, "UV", "uv", true)]
    [InlineData(false, "uv", "uv", false)]
    [InlineData(true, "invalid", "invalid", true)]
    [InlineData(true, null, "conflict", true)]
    public async Task Init_UsesShippedPythonTemplateAndDefaults(
        bool detectedUv, string? choice, string expected, bool runnerAvailable)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-python-{Guid.NewGuid():N}");
        string output = Path.Combine(root, "My App");
        TestInteractionService interaction = new();
        RuntimeWorkloadInfo python = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.Python") with
        {
            Instance = new PythonWorkload(new StackDescriptor("python", "python", "Python")),
            TemplateRoot = Path.Combine(AppContext.BaseDirectory, "content", "templates"),
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([python]);
        IFunctionsProjectResolver resolver = Substitute.For<IFunctionsProjectResolver>();
        resolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Unrecognized("no project"));
        object? runner = null;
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
                ServiceDescriptor initializer = builder.Services.Single(service => service.ServiceType == typeof(IProjectInitializer));
                builder.Services.Remove(initializer);
                builder.Services.AddSingleton<IProjectInitializer>(services =>
                {
                    object instance = ActivatorUtilities.CreateInstance(services, initializer.ImplementationType!);
                    initializer.ImplementationType!.GetProperty("FindUv", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(instance, (Func<string?>)(() => detectedUv ? "uv" : null));
                    initializer.ImplementationType.GetProperty("GetRuntimeIdentifier", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(instance, (Func<string>)(() => "win-arm64"));
                    return (IProjectInitializer)instance;
                });

                Type runnerType = builder.Services.Single(service => service.ServiceType.Name == "IUvSyncRunner").ServiceType;
                runner = Substitute.For([runnerType], []);
                Task<(int ExitCode, bool Launched)> call = (Task<(int, bool)>)runnerType.GetMethod("RunAsync")!.Invoke(
                    runner, [Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()])!;
                call.Returns(Task.FromResult((runnerAvailable ? 0 : -1, runnerAvailable)));
                builder.Services.AddSingleton(runnerType, runner);
                builder.Services.AddSingleton(workloads);
                builder.Services.AddSingleton(resolver);
                builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(root, "home")));
                builder.Services.AddTemplating();
                builder.Services.AddSingleton<ITemplaterFactory>(services =>
                    ActivatorUtilities.CreateInstance<TemplaterFactory>(services));
            });

            string[] options = choice is null ? [] : ["--package-manager", choice];
            string[] force = expected == "invalid" ? ["--force"] : [];
            int exit = await command.Parse(["init", output, "--stack", "python", .. force, .. options])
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

            exit.Should().Be(expected == "uv" && !runnerAvailable ? 1 : 0, interaction.AllOutput);
            File.Exists(Path.Combine(output, "requirements.txt")).Should().Be(expected == "pip");
            File.Exists(Path.Combine(output, "pyproject.toml")).Should().Be(expected == "uv");
            if (expected == "uv")
            {
                File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be("3.15");
                File.ReadAllText(Path.Combine(output, "pyproject.toml")).Should().Contain("name = \"my-app\"");
                runner!.ReceivedCalls().Should().ContainSingle()
                    .Which.GetArguments()[0].Should().Be(output);
                if (!runnerAvailable)
                {
                    interaction.AllOutput.Should().Contain("Manual instructions").And.Contain("uv sync");
                }
            }
            else
            {
                runner!.ReceivedCalls().Should().BeEmpty();
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
