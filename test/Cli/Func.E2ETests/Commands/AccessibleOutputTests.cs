// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.TestFramework.Assertions;
using Azure.Functions.Cli.TestFramework.Commands;
using Xunit;
using Xunit.Abstractions;

namespace Azure.Functions.Cli.E2ETests.Commands
{
    public class AccessibleOutputTests(ITestOutputHelper log) : BaseE2ETests(log)
    {
        [Fact]
        public void Help_LabelsOptionsContextsAndActions()
        {
            var result = new FuncRootCommand(FuncPath, nameof(Help_LabelsOptionsContextsAndActions), Log)
                .WithWorkingDirectory(WorkingDirectory)
                .WithEnvironmentVariable("FUNC_ACCESSIBLE_OUTPUT", "1")
                .Execute(["--help"]);

            result.Should().ExitWith(0);
            result.Should().HaveStdOutContaining("Option: --verbose, Description: Enable verbose output");
            result.Should().HaveStdOutContaining("Context: azure, Description:");
            result.Should().HaveStdOutContaining("Action: pack, Description:");
        }

        [Fact]
        public void CommandHelp_LabelsArgumentsOptionsAndSubcommands()
        {
            var result = new FuncRootCommand(FuncPath, nameof(CommandHelp_LabelsArgumentsOptionsAndSubcommands), Log)
                .WithWorkingDirectory(WorkingDirectory)
                .WithEnvironmentVariable("FUNC_ACCESSIBLE_OUTPUT", "1")
                .Execute(["pack", "--help"]);

            result.Should().ExitWith(0);
            result.Should().HaveStdOutContaining("Argument: <FOLDER PATH>, Description:");
            result.Should().HaveStdOutContaining("Option: --output [-o], Description:");
            result.Should().HaveStdOutContaining("Subcommand: Python, Description:");
        }

        [Fact]
        public void Help_DefaultOutputIsPreserved()
        {
            var result = new FuncRootCommand(FuncPath, nameof(Help_DefaultOutputIsPreserved), Log)
                .WithWorkingDirectory(WorkingDirectory)
                .WithEnvironmentVariable("FUNC_ACCESSIBLE_OUTPUT", "0")
                .Execute(["--help"]);

            result.Should().ExitWith(0);
            result.Should().HaveStdOutContaining("--verbose");
            result.Should().NotHaveStdOutContaining("Option: --verbose");
        }

        [Fact]
        public async Task BundleList_LabelsEachBundle()
        {
            await File.WriteAllTextAsync(Path.Combine(WorkingDirectory, "host.json"), """
                {
                  "version": "2.0",
                  "extensionBundle": {
                    "id": "Microsoft.Azure.Functions.ExtensionBundle",
                    "version": "[4.*, 5.0.0)",
                    "downloadPath": "bundles"
                  }
                }
                """);
            var bundlePath = Path.Combine(WorkingDirectory, "bundles", "4.30.0");
            Directory.CreateDirectory(bundlePath);
            await File.WriteAllTextAsync(Path.Combine(bundlePath, "bundle.json"), "{}");

            var result = new FuncRootCommand(FuncPath, nameof(BundleList_LabelsEachBundle), Log)
                .WithWorkingDirectory(WorkingDirectory)
                .WithEnvironmentVariable("FUNC_ACCESSIBLE_OUTPUT", "1")
                .Execute(["bundles", "list"]);

            result.Should().ExitWith(0);
            result.Should().HaveStdOutContaining("Bundle: Microsoft.Azure.Functions.ExtensionBundle, Version: v4.30.0");
            result.Should().HaveStdOutContaining("Last Modified:");
            result.Should().HaveStdOutContaining("Location:");
        }
    }
}
