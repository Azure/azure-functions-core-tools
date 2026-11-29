// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using AwesomeAssertions;
using Azure.Functions.Cli.Actions.LocalActions;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.ConfigurationProfiles;
using Azure.Functions.Cli.Helpers;
using Azure.Functions.Cli.Interfaces;
using Colors.Net;
using NSubstitute;
using Xunit;

namespace Azure.Functions.Cli.UnitTests.ActionsTests
{
    [Collection("NativeWorkerRuntimeTests")]
    public class InitActionNodeTests : IDisposable
    {
        private readonly string _testDirectory;
        private readonly string _originalDirectory;
        private readonly ProgrammingModel? _originalProgrammingModel;
        private readonly IConsoleWriter _originalOut = ColoredConsole.Out;
        private readonly IConsoleWriter _originalError = ColoredConsole.Error;
        private readonly StringBuilder _consoleOutput = new();

        public InitActionNodeTests()
        {
            _originalDirectory = Directory.GetCurrentDirectory();
            _testDirectory = Path.Combine(Path.GetTempPath(), $"func_init_node_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_testDirectory);
            Directory.SetCurrentDirectory(_testDirectory);

            // ResolveProgrammingModel caches its result in GlobalCoreToolsSettings, so each test starts from a clean value.
            _originalProgrammingModel = GlobalCoreToolsSettings.CurrentProgrammingModel;
            GlobalCoreToolsSettings.CurrentProgrammingModel = null;

            var console = Substitute.For<IConsoleWriter>();
            console.WriteLine(Arg.Any<object>()).Returns(x =>
            {
                _consoleOutput.AppendLine(x[0]?.ToString());
                return console;
            });
            console.Write(Arg.Any<object>()).Returns(x =>
            {
                _consoleOutput.Append(x[0]?.ToString());
                return console;
            });

            ColoredConsole.Out = console;
            ColoredConsole.Error = console;
        }

        public void Dispose()
        {
            ColoredConsole.Out = _originalOut;
            ColoredConsole.Error = _originalError;
            GlobalCoreToolsSettings.CurrentProgrammingModel = _originalProgrammingModel;
            Directory.SetCurrentDirectory(_originalDirectory);
            Directory.Delete(_testDirectory, recursive: true);
        }

        [Theory]
        [InlineData("typescript")]
        [InlineData("javascript")]
        public async Task RunAsync_NodeV4_PrintsFuncNewAsNextStep(string language)
        {
            await RunInitAsync("--worker-runtime", "node", "--language", language, "--model", "V4", "--skip-npm-install");

            _consoleOutput.ToString().Should().Contain("func new");
        }

        [Fact]
        public async Task RunAsync_NodeV4_SkippedNpmInstallMessageIsOnItsOwnLine()
        {
            await RunInitAsync("--worker-runtime", "node", "--language", "typescript", "--model", "V4", "--skip-npm-install");

            var lines = _consoleOutput.ToString().Split(Environment.NewLine);
            lines.Should().Contain(l => l.Contains("You skipped \"npm install\"") && !l.Contains("func new"));
        }

        [Fact]
        public async Task RunAsync_NodeV3_DoesNotPrintFuncNewAsNextStep()
        {
            await RunInitAsync("--worker-runtime", "node", "--language", "javascript", "--model", "V3", "--skip-npm-install");

            _consoleOutput.ToString().Should().NotContain("func new");
        }

        private static async Task RunInitAsync(params string[] args)
        {
            var action = new InitAction(Substitute.For<ITemplatesManager>(), Substitute.For<ISecretsManager>(), new List<IConfigurationProfile>());
            action.ParseArgs(args);

            await action.RunAsync();
        }
    }
}
