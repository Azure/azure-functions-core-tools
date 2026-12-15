// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using AwesomeAssertions;
using Azure.Functions.Cli.Actions.LocalActions;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.ConfigurationProfiles;
using Azure.Functions.Cli.Helpers;
using Azure.Functions.Cli.Interfaces;
using NSubstitute;
using Xunit;

namespace Azure.Functions.Cli.UnitTests.ActionsTests
{
    // Changes Environment.CurrentDirectory and GlobalCoreToolsSettings.CurrentWorkerRuntime,
    // so it runs in the non-parallel collection with the other tests that touch that state.
    [Collection("NativeWorkerRuntimeTests")]
    public class InitActionTargetFrameworkTests : IDisposable
    {
        private readonly string _testDirectory;
        private readonly string _originalDirectory;
        private readonly WorkerRuntime _originalWorkerRuntime;

        public InitActionTargetFrameworkTests()
        {
            _originalDirectory = Environment.CurrentDirectory;
            _originalWorkerRuntime = GlobalCoreToolsSettings.CurrentWorkerRuntimeOrNone;
            _testDirectory = Path.Combine(Path.GetTempPath(), "InitActionTargetFrameworkTests_" + Guid.NewGuid());
            Directory.CreateDirectory(_testDirectory);
            Environment.CurrentDirectory = _testDirectory;
        }

        public void Dispose()
        {
            Environment.CurrentDirectory = _originalDirectory;
            GlobalCoreToolsSettings.CurrentWorkerRuntime = _originalWorkerRuntime;
            try
            {
                Directory.Delete(_testDirectory, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }

        [Theory]
        [InlineData("net10.0", "net10.0")]
        [InlineData("NET10.0", "net10.0")]
        [InlineData("Net9.0", "net9.0")]
        [InlineData("NET8.0", "net8.0")]
        [InlineData("NET48", "net48")]
        [InlineData("net99.0", "net99.0")]
        [InlineData("", "")]
        [InlineData(null, null)]
        public void NormalizeTargetFramework_ReturnsCanonicalSpelling(string input, string expected)
        {
            TargetFrameworkHelper.NormalizeTargetFramework(input).Should().Be(expected);
        }

        [Theory]
        [InlineData("net10.0", "4-dotnet-isolated10.0")]
        [InlineData("NET10.0", "4-dotnet-isolated10.0")]
        [InlineData("Net9.0", "4-dotnet-isolated9.0")]
        [InlineData("NET8.0", "4-dotnet-isolated8.0")]
        public async Task DockerOnly_DotnetIsolated_UsesImageForTargetFrameworkInAnyCasing(string targetFramework, string expectedImageTag)
        {
            GlobalCoreToolsSettings.CurrentWorkerRuntime = WorkerRuntime.DotnetIsolated;
            var action = CreateAction();
            action.ParseArgs(new[] { "--docker-only", "--target-framework", targetFramework });

            await action.RunAsync();

            var dockerfile = await File.ReadAllTextAsync(Path.Combine(_testDirectory, "Dockerfile"));
            dockerfile.Should().Contain($"mcr.microsoft.com/azure-functions/dotnet-isolated:{expectedImageTag}");
            dockerfile.Should().NotContain("dotnet-isolated6.0");
        }

        [Fact]
        public async Task DockerOnly_DotnetInProc_UsesNet8ImageForUpperCaseTargetFramework()
        {
            GlobalCoreToolsSettings.CurrentWorkerRuntime = WorkerRuntime.Dotnet;
            var action = CreateAction();
            action.ParseArgs(new[] { "--docker-only", "--target-framework", "NET8.0" });

            await action.RunAsync();

            var actual = await File.ReadAllTextAsync(Path.Combine(_testDirectory, "Dockerfile"));
            actual.Should().Be(await StaticResources.DockerfileDotNet8);
        }

        [Fact]
        public async Task DockerOnly_DotnetIsolated_UnsupportedTargetFramework_Throws()
        {
            GlobalCoreToolsSettings.CurrentWorkerRuntime = WorkerRuntime.DotnetIsolated;
            var action = CreateAction();
            action.ParseArgs(new[] { "--docker-only", "--target-framework", "net99.0" });

            Func<Task> act = () => action.RunAsync();

            await act.Should().ThrowAsync<CliArgumentsException>().WithMessage("*net99.0*");
            File.Exists(Path.Combine(_testDirectory, "Dockerfile")).Should().BeFalse();
        }

        private static InitAction CreateAction()
        {
            var templatesManager = Substitute.For<ITemplatesManager>();
            var secretsManager = Substitute.For<ISecretsManager>();
            return new InitAction(templatesManager, secretsManager, new List<IConfigurationProfile>());
        }
    }
}
