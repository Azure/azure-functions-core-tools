// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Abstractions;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Azure.Functions.Cli.Actions.HostActions;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Helpers;
using Azure.Functions.Cli.Interfaces;
using Colors.Net;
using Microsoft.Azure.WebJobs.Script;
using Microsoft.Azure.WebJobs.Script.Configuration;
using Microsoft.Extensions.Configuration;
using Moq;
using NSubstitute;
using Xunit;

namespace Azure.Functions.Cli.UnitTests.ActionsTests
{
    [Collection("NativeWorkerRuntimeTests")]
    public class StartHostActionTests
    {
        [Theory]
        [InlineData(WorkerRuntime.Go)]
        [InlineData(WorkerRuntime.Python)]
        [InlineData(WorkerRuntime.Custom)]
        [InlineData(WorkerRuntime.None)]
        public void AddGoWorkerConfigurationDefaults_SetsWindowsGoExecutablePathOnly(WorkerRuntime runtime)
        {
            var originalRuntime = GlobalCoreToolsSettings.CurrentWorkerRuntimeOrNone;
            try
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = runtime;
                var builder = new ConfigurationBuilder();

                StartHostAction.AddGoWorkerConfigurationDefaults(builder);

                var expected = OperatingSystem.IsWindows() && runtime == WorkerRuntime.Go
                    ? Path.Combine("bin", "app.exe")
                    : null;
                builder.Build()["languageWorkers:native:defaultExecutablePath"].Should().Be(expected);
            }
            finally
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = originalRuntime;
            }
        }

        [Theory]
        [InlineData("bin/custom-worker.exe", true)]
        [InlineData("bin/custom-worker.exe", false)]
        [InlineData(@"C:\custom worker\worker.exe", true)]
        [InlineData(@"C:\custom worker\worker.exe", false)]
        [InlineData("bin/app", true)]
        [InlineData("bin/app", false)]
        public void AddGoWorkerConfigurationDefaults_PreservesExplicitPath(string executablePath, bool configureFirst)
        {
            var originalRuntime = GlobalCoreToolsSettings.CurrentWorkerRuntimeOrNone;
            try
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = WorkerRuntime.Go;
                var builder = new ConfigurationBuilder();
                var settings = new Dictionary<string, string>
                {
                    ["languageWorkers:native:defaultExecutablePath"] = executablePath
                };

                if (configureFirst)
                {
                    builder.AddInMemoryCollection(settings);
                }

                StartHostAction.AddGoWorkerConfigurationDefaults(builder);

                if (!configureFirst)
                {
                    builder.AddInMemoryCollection(settings);
                }

                builder.Build()["languageWorkers:native:defaultExecutablePath"].Should().Be(executablePath);
            }
            finally
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = originalRuntime;
            }
        }

        [Theory]
        [InlineData("languageWorkers:native:defaultExecutablePath")]
        [InlineData("languageWorkers__native__defaultExecutablePath")]
        public void AddGoWorkerConfigurationDefaults_PreservesEnvironmentPath(string settingName)
        {
            var originalRuntime = GlobalCoreToolsSettings.CurrentWorkerRuntimeOrNone;
            var settingNames = new[]
            {
                "languageWorkers:native:defaultExecutablePath",
                "languageWorkers__native__defaultExecutablePath"
            };
            var originalValues = settingNames.ToDictionary(name => name, Environment.GetEnvironmentVariable);
            const string executablePath = "bin/custom-worker.exe";
            try
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = WorkerRuntime.Go;
                foreach (var name in settingNames)
                {
                    Environment.SetEnvironmentVariable(name, null);
                }

                Environment.SetEnvironmentVariable(settingName, executablePath);
                var builder = new ConfigurationBuilder();

                StartHostAction.AddGoWorkerConfigurationDefaults(builder);
                builder.AddEnvironmentVariables();

                builder.Build()["languageWorkers:native:defaultExecutablePath"].Should().Be(executablePath);
            }
            finally
            {
                GlobalCoreToolsSettings.CurrentWorkerRuntime = originalRuntime;
                foreach (var setting in originalValues)
                {
                    Environment.SetEnvironmentVariable(setting.Key, setting.Value);
                }
            }
        }

        [SkippableFact]
        public async Task CheckNonOptionalSettings_ThrowsOnMissingAzureWebJobsStorageAndManagedIdentity()
        {
            Skip.IfNot(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                reason: "Environment.CurrentDirectory throws in linux in test cases for some reason. Revisit this once we figure out why it's failing");

            var fileSystem = GetFakeFileSystem(
            [
                ("x:\\folder1", "{'bindings': [{'type': 'blobTrigger'}]}"),
                ("x:\\folder2", "{'bindings': [{'type': 'httpTrigger'}]}")
            ]);

            fileSystem.File.Exists(Arg.Is<string>(s => s.EndsWith("local.settings.json"))).Returns(true);

            using (FileSystemHelpers.Override(fileSystem))
            {
                Exception exception = null;
                try
                {
                    await StartHostAction.CheckNonOptionalSettings(new Dictionary<string, string>(), "x:\\", false);
                }
                catch (Exception e)
                {
                    exception = e;
                }

                exception.Should().NotBeNull();
                exception.Should().BeOfType<CliException>();
                exception!.Message.Should().Contain($"Missing value for AzureWebJobsStorage in local.settings.json. " +
                    $"This is required for all triggers other than {string.Join(", ", Common.Constants.TriggersWithoutStorage)}.");
            }
        }

        [Fact]
        public async Task CheckNonOptionalSettings_DoesntThrowMissingConnectionUsingManagedIdentity()
        {
            var fileSystem = GetFakeFileSystem(
            [
                ("x:\\folder1", "{'bindings': [{'type': 'serviceBusTrigger', 'connection': 'myServiceBusConnection'}]}"),
                ("x:\\folder2", "{'bindings': [{'type': 'eventHubTrigger', 'connection': 'myEventHubConnection'}]}"),
                ("x:\\folder3", "{'bindings': [{'type': 'blobTrigger', 'connection': 'myBlobStorage'}]}"),
                ("x:\\folder4", "{'bindings': [{'type': 'queueTrigger', 'connection': 'myQueueStorage'}]}")
            ]);

            var secrets = new Dictionary<string, string>()
            {
                { "AzureWebJobsStorage", "myuri" },
                { "myServiceBusConnection", "myuri" },
                { "myEventHubConnection__fullyQualifiedNamespace", "myEHNamespace.servicebus.windows.net" },
                { "myBlobStorage__blobServiceUri", "myuri" },
                { "myQueueStorage__accountName", "myAccountName" }
            };

            using (FileSystemHelpers.Override(fileSystem))
            {
                Exception exception = null;
                try
                {
                    await StartHostAction.CheckNonOptionalSettings(secrets, "x:\\");
                }
                catch (Exception e)
                {
                    exception = e;
                }

                exception.Should().BeNull();
            }
        }

        [SkippableFact]
        public async Task CheckNonOptionalSettings_DoesntThrowMissingStorageUsingManagedIdentity()
        {
            Skip.IfNot(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                reason: "Environment.CurrentDirectory throws in linux in test cases for some reason. Revisit this once we figure out why it's failing");

            var fileSystem = GetFakeFileSystem(
            [
                ("x:\\folder1", "{'bindings': [{'type': 'blobTrigger'}]}"),
                ("x:\\folder2", "{'bindings': [{'type': 'httpTrigger'}]}")
            ]);

            fileSystem.File.Exists(Arg.Is<string>(s => s.EndsWith("local.settings.json"))).Returns(true);

            var secrets = new Dictionary<string, string>()
            {
                { "AzureWebJobsStorage:blobServiceUri", "myuri" },
                { "AzureWebJobsStorage__queueServiceUri", "queueuri" }
            };

            using (FileSystemHelpers.Override(fileSystem))
            {
                Exception exception = null;
                try
                {
                    await StartHostAction.CheckNonOptionalSettings(secrets, "x:\\");
                }
                catch (Exception e)
                {
                    exception = e;
                }

                exception.Should().BeNull();
            }
        }

        [SkippableFact]
        public async Task CheckNonOptionalSettings_DoesntThrowOnMissingAzureWebJobsStorage()
        {
            Skip.IfNot(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                reason: "Environment.CurrentDirectory throws in linux in test cases for some reason. Revisit this once we figure out why it's failing");

            var fileSystem = GetFakeFileSystem(
            [
                ("x:\\folder1", "{'bindings': [{'type': 'blobTrigger'}]}"),
                ("x:\\folder2", "{'bindings': [{'type': 'httpTrigger'}]}")
            ]);

            fileSystem.File.Exists(Arg.Is<string>(s => s.EndsWith("local.settings.json"))).Returns(true);

            var secrets = new Dictionary<string, string>()
            {
                { "AzureWebJobsStorage:blobServiceUri", "myuri" },
                { "AzureWebJobsStorage__queueServiceUri", "queueuri" }
            };

            using (FileSystemHelpers.Override(fileSystem))
            {
                Exception exception = null;
                try
                {
                    await StartHostAction.CheckNonOptionalSettings(secrets, "x:\\", false);
                }
                catch (Exception e)
                {
                    exception = e;
                }

                exception.Should().BeNull();
            }
        }

        [Fact]
        public async Task CheckNonOptionalSettingsPrintsWarningForMissingSettings()
        {
            // Use an OS-appropriate fake root
            var root = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "x:\\"
                : "/tmp/funcs/";

            // Build cross-platform folder paths
            var folder1 = Path.Combine(root, "folder1");
            var folder2 = Path.Combine(root, "folder2");

            var fileSystem = GetFakeFileSystem(
            [
                (folder1, "{'bindings': [{'type': 'httpTrigger', 'connection': 'blah'}]}"),
                (folder2, "{'bindings': [{'type': 'httpTrigger', 'connection': ''}]}")
            ]);

            fileSystem.File.Exists(Arg.Is<string>(s => s.EndsWith("local.settings.json"))).Returns(true);

            using (FileSystemHelpers.Override(fileSystem))
            {
                // Capture console output via ColoredConsole
                var output = new StringBuilder();
                var console = Substitute.For<IConsoleWriter>();
                console.WriteLine(Arg.Do<object>(o => output.AppendLine(o?.ToString()))).Returns(console);
                console.Write(Arg.Do<object>(o => output.Append(o?.ToString()))).Returns(console);

                var oldOut = ColoredConsole.Out;
                var oldErr = ColoredConsole.Error;

                try
                {
                    ColoredConsole.Out = console;
                    ColoredConsole.Error = console;

                    // Act
                    await StartHostAction.CheckNonOptionalSettings(new Dictionary<string, string>(), root, false);

                    // Assert
                    output.ToString().Should().Contain("Warning: Cannot find value named 'blah'");

                    // Match either slash or backslash in the path, regardless of OS
                    var escapedFolder2 = Regex.Escape(folder2);
                    var regex = new Regex($@"Warning: 'connection' property in '{escapedFolder2}[/\\]function\.json' is empty\.");
                    regex.IsMatch(output.ToString()).Should().BeTrue("Output should match the expected pattern");
                }
                finally
                {
                    ColoredConsole.Out = oldOut;
                    ColoredConsole.Error = oldErr;
                }
            }
        }

        private static IFileSystem GetFakeFileSystem(IEnumerable<(string Folder, string FunctionJsonContent)> list)
        {
            var fileSystem = Substitute.For<IFileSystem>();

            fileSystem.Directory.GetDirectories(Arg.Any<string>())
                .Returns(list.Select(t => t.Folder).ToArray());

            // Only function.json files exist where we expect them; other files can be true if your SUT probes
            fileSystem.File.Exists(Arg.Any<string>()).Returns(ci =>
            {
                var p = ci.Arg<string>();
                return list.Any(t => string.Equals(p, Path.Combine(t.Folder, "function.json"), StringComparison.OrdinalIgnoreCase));
            });

            foreach ((var folder, var fileContent) in list)
            {
                var functionJsonPath = Path.Combine(folder, "function.json");
                byte[] bytes = Encoding.UTF8.GetBytes(fileContent);

                // Fresh stream every call for this path
                fileSystem.File
                    .Open(Arg.Is(functionJsonPath), Arg.Any<FileMode>(), Arg.Any<FileAccess>(), Arg.Any<FileShare>())
                    .Returns(ci => new MemoryStream(bytes, writable: false));
            }

            return fileSystem;
        }

        [Theory]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", null, null, false, "default")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", null, null, true, "default")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "0", null, false, "default")]
        [InlineData(WorkerRuntime.Dotnet, "WORKFLOWAPP", "0", null, true, "default")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "1", null, true, "inproc8")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "1", null, false, "inproc6")]
        [InlineData(WorkerRuntime.Dotnet, null, null, null, true, "inproc8")]
        [InlineData(WorkerRuntime.Dotnet, null, "0", null, false, "inproc6")]
        [InlineData(WorkerRuntime.Dotnet, "functionapp", "0", null, true, "inproc8")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "0", "DEFAULT", true, "DEFAULT")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "1", "inproc8", true, "inproc8")]
        [InlineData(WorkerRuntime.Dotnet, "workflowapp", "0", "inproc6", false, "inproc6")]
        [InlineData(WorkerRuntime.DotnetIsolated, "workflowapp", "1", null, true, "default")]
        [InlineData(WorkerRuntime.Node, "workflowapp", "1", null, false, "default")]
        public async Task ResolveHostRuntimeAsync_SelectsExpectedHost(
            WorkerRuntime workerRuntime,
            string appKind,
            string redirect,
            string hostRuntime,
            bool net8Enabled,
            string expected)
        {
            await WithLogicAppSettingsAsync(appKind, redirect, async action =>
            {
                action.HostRuntime = hostRuntime;

                var result = await action.ResolveHostRuntimeAsync(workerRuntime, () => Task.FromResult(net8Enabled));

                Assert.Equal(expected, result);
            });
        }

        [Theory]
        [InlineData("1", "default", "LOGICAPP_INPROC_REDIRECT")]
        [InlineData("0", "unsupported", "Valid values")]
        [InlineData("invalid", null, "must be '0', '1', or absent")]
        [InlineData("true", "default", "must be '0', '1', or absent")]
        public async Task ResolveHostRuntimeAsync_RejectsInvalidLogicAppConfiguration(
            string redirect,
            string hostRuntime,
            string expectedMessage)
        {
            await WithLogicAppSettingsAsync("workflowapp", redirect, async action =>
            {
                action.HostRuntime = hostRuntime;

                var exception = await Assert.ThrowsAsync<CliException>(
                    () => action.ResolveHostRuntimeAsync(WorkerRuntime.Dotnet, () => Task.FromResult(true)));

                Assert.Contains(expectedMessage, exception.Message);
            });
        }

        [Theory]
        [InlineData("workflowapp", "1", null, "0", "default")]
        [InlineData("workflowapp", "0", null, "1", "inproc8")]
        [InlineData("workflowapp", "0", "functionapp", null, "inproc8")]
        [InlineData("functionapp", "1", "WORKFLOWAPP", "0", "default")]
        public async Task ResolveHostRuntimeAsync_EnvironmentOverridesLocalLogicAppSettings(
            string appKind,
            string redirect,
            string environmentAppKind,
            string environmentRedirect,
            string expected)
        {
            await WithLogicAppSettingsAsync(
                appKind,
                redirect,
                async action =>
                {
                    var result = await action.ResolveHostRuntimeAsync(WorkerRuntime.Dotnet, () => Task.FromResult(true));

                    Assert.Equal(expected, result);
                },
                environmentAppKind,
                environmentRedirect);
        }

        [Theory]
        [InlineData("0", null, null, "default")]
        [InlineData("1", null, null, "inproc8")]
        [InlineData("0", "workflowapp", "1", "inproc8")]
        [InlineData("0", "functionapp", "0", "inproc8")]
        public async Task ResolveHostRuntimeAsync_NormalizesRoutingKeysWhenApplyingLocalSettings(
            string localRedirect,
            string environmentAppKind,
            string environmentRedirect,
            string expected)
        {
            await WithLogicAppSettingsAsync(
                "workflowapp",
                localRedirect,
                async action =>
                {
                    Assert.Equal(expected, await action.ResolveHostRuntimeAsync(WorkerRuntime.Dotnet, () => Task.FromResult(true)));

                    action.UpdateEnvironmentVariables(new Dictionary<string, string>
                    {
                        [Constants.AppKind.ToLowerInvariant()] = "workflowapp",
                        [Constants.LogicAppInProcRedirect.ToLowerInvariant()] = localRedirect
                    });

                    var environmentKeys = Environment.GetEnvironmentVariables().Keys.Cast<string>();
                    Assert.Contains(Constants.AppKind, environmentKeys);
                    Assert.Contains(Constants.LogicAppInProcRedirect, environmentKeys);
                    Assert.Equal(environmentAppKind ?? "workflowapp", SystemEnvironment.Instance.GetEnvironmentVariable(Constants.AppKind));
                    Assert.Equal(environmentRedirect ?? localRedirect, SystemEnvironment.Instance.GetEnvironmentVariable(Constants.LogicAppInProcRedirect));
                    Assert.Equal(expected, await action.ResolveHostRuntimeAsync(WorkerRuntime.Dotnet, () => Task.FromResult(true)));
                },
                environmentAppKind,
                environmentRedirect);
        }

        [Fact]
        public void UpdateEnvironmentVariables_PreservesUnrelatedSettingName()
        {
            const string settingName = "CoreTools_Test_CustomSetting";
            var originalValue = Environment.GetEnvironmentVariable(settingName);
            try
            {
                Environment.SetEnvironmentVariable(settingName, null);
                var action = new StartHostAction(new Mock<ISecretsManager>().Object, new Mock<IProcessManager>().Object);

                action.UpdateEnvironmentVariables(new Dictionary<string, string>
                {
                    [settingName] = "local-value"
                });

                Assert.Contains(settingName, Environment.GetEnvironmentVariables().Keys.Cast<string>());
                Assert.Equal("local-value", Environment.GetEnvironmentVariable(settingName));
            }
            finally
            {
                Environment.SetEnvironmentVariable(settingName, originalValue);
            }
        }

        private static async Task WithLogicAppSettingsAsync(
            string appKind,
            string redirect,
            Func<StartHostAction, Task> test,
            string environmentAppKind = null,
            string environmentRedirect = null)
        {
            var settingNames = new[]
            {
                Constants.AppKind,
                Constants.AppKind.ToLowerInvariant(),
                Constants.LogicAppInProcRedirect,
                Constants.LogicAppInProcRedirect.ToLowerInvariant()
            };
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var originalValues = settingNames.Distinct(comparer).ToDictionary(name => name, Environment.GetEnvironmentVariable);
            try
            {
                foreach (var name in originalValues.Keys)
                {
                    Environment.SetEnvironmentVariable(name, null);
                }

                Environment.SetEnvironmentVariable(Constants.AppKind, environmentAppKind);
                Environment.SetEnvironmentVariable(Constants.LogicAppInProcRedirect, environmentRedirect);
                var settings = new Dictionary<string, string>
                {
                    [Constants.AppKind.ToLowerInvariant()] = appKind,
                    [Constants.LogicAppInProcRedirect.ToLowerInvariant()] = redirect
                };
                var secretsManager = new Mock<ISecretsManager>();
                secretsManager.Setup(manager => manager.GetSecrets(false)).Returns(settings);
                var action = new StartHostAction(secretsManager.Object, new Mock<IProcessManager>().Object);

                await test(action);
            }
            finally
            {
                foreach (var setting in originalValues)
                {
                    Environment.SetEnvironmentVariable(setting.Key, setting.Value);
                }
            }
        }

        [Theory]

        // In-proc target, in-proc 8 argument, project configured for .NET 8. Succeeds.
        [InlineData(WorkerRuntime.Dotnet, DotnetConstants.InProc8HostRuntime, true, false)]

        // In-proc target, in-proc 8 argument, project NOT configured for .NET 8. Fails.
        [InlineData(WorkerRuntime.Dotnet, DotnetConstants.InProc8HostRuntime, false, true)]

        // In-proc target, in-proc 6 argument, project NOT configured for .NET 8. Succeeds.
        [InlineData(WorkerRuntime.Dotnet, DotnetConstants.InProc6HostRuntime, false, false)]

        // In-proc target,'default' argument, project configured for .NET 8. Fails.
        [InlineData(WorkerRuntime.Dotnet, "default", true, true)]

        // Isolated target,'default' argument, project NOT configured for .NET 8. Succeeds.
        [InlineData(WorkerRuntime.DotnetIsolated, "default", true, false)]

        // Isolated target,'default' argument, project configured for .NET 8. Succeeds.
        [InlineData(WorkerRuntime.DotnetIsolated, "default", false, false)]

        // Isolated target,in-proc 8 argument, project configured for .NET 8. Fails.
        [InlineData(WorkerRuntime.DotnetIsolated, DotnetConstants.InProc8HostRuntime, true, true)]

        // Isolated target,in-proc 6 argument, project not configured for .NET 8. Fails.
        [InlineData(WorkerRuntime.DotnetIsolated, DotnetConstants.InProc6HostRuntime, false, true)]

        // Unsupported runtime targets.
        [InlineData(WorkerRuntime.DotnetIsolated, "somevalue", false, true)]
        [InlineData(WorkerRuntime.Dotnet, "somevalue", false, true)]

        // Non .NET worker runtimes.
        [InlineData(WorkerRuntime.Python, "default", false, false)]
        [InlineData(WorkerRuntime.Java, "default", false, false)]
        [InlineData(WorkerRuntime.Node, "default", false, false)]
        [InlineData(WorkerRuntime.Python, DotnetConstants.InProc6HostRuntime, false, true)]
        [InlineData(WorkerRuntime.Java, DotnetConstants.InProc6HostRuntime, false, true)]
        [InlineData(WorkerRuntime.Node, DotnetConstants.InProc6HostRuntime, false, true)]
        [InlineData(WorkerRuntime.Python, DotnetConstants.InProc8HostRuntime, false, true)]
        [InlineData(WorkerRuntime.Java, DotnetConstants.InProc8HostRuntime, false, true)]
        [InlineData(WorkerRuntime.Node, DotnetConstants.InProc8HostRuntime, false, true)]
        public async Task ValidateHostRuntimeAsync_MatchesExpectedResults(WorkerRuntime currentRuntime, string hostRuntimeArgument, bool validNet8Configuration, bool expectException)
        {
            try
            {
                Mock<IProcessManager> processManager = new();
                Mock<ISecretsManager> secretsManager = new();

                var startHostAction = new StartHostAction(secretsManager.Object, processManager.Object)
                {
                    HostRuntime = hostRuntimeArgument
                };

                await startHostAction.ValidateHostRuntimeAsync(currentRuntime, () => Task.FromResult(validNet8Configuration));
            }
            catch (CliException)
            {
                if (!expectException)
                {
                    throw;
                }

                return;
            }

            Assert.False(expectException, "Expected validation failure.");
        }

        [Theory]
        [InlineData(WorkerRuntime.Dotnet, false)]
        [InlineData(WorkerRuntime.DotnetIsolated, false)]
        [InlineData(WorkerRuntime.Node, true)]
        [InlineData(WorkerRuntime.Python, true)]
        [InlineData(WorkerRuntime.Java, true)]
        [InlineData(WorkerRuntime.Powershell, true)]
        [InlineData(WorkerRuntime.Custom, true)]
        [InlineData(WorkerRuntime.None, true)]
        public void RequiresExtensionBundles_ReturnsExpectedResult(WorkerRuntime runtime, bool expected)
        {
            var result = StartHostAction.RequiresExtensionBundles(runtime);
            result.Should().Be(expected);
        }

        [Fact]
        public async Task GetConfigurationSettings_OverwritesAzFuncEnvironment_WhenAlreadyInSecrets()
        {
            // Arrange
            var secretsDict = new Dictionary<string, string>
            {
                ["AZURE_FUNCTIONS_ENVIRONMENT"] = "UserEnv"
            };

            var mockSecretsManager = new Mock<ISecretsManager>();
            mockSecretsManager.Setup(s => s.GetSecrets(false))
                              .Returns(() => new Dictionary<string, string>(secretsDict));

            // Return an empty set of connection strings of the expected type
            mockSecretsManager.Setup(s => s.GetConnectionStrings())
                              .Returns(Array.Empty<ConnectionString>);

            // Set up file system mock to avoid the project root directory error
            var fileSystem = Substitute.For<IFileSystem>();
            fileSystem.File.Exists(Arg.Any<string>()).Returns(true);
            fileSystem.Directory.GetDirectories(Arg.Any<string>()).Returns(Array.Empty<string>());

            GlobalCoreToolsSettings.Init(mockSecretsManager.Object, []);

            using (FileSystemHelpers.Override(fileSystem))
            {
                var action = new StartHostAction(mockSecretsManager.Object, Mock.Of<IProcessManager>())
                {
                    DotNetIsolatedDebug = false,
                    EnableJsonOutput = false,
                    VerboseLogging = false,
                    HostRuntime = "default"
                };

                // Act
                var result = await action.GetConfigurationSettings("some/path", new Uri("https://example.com"));

                // Assert
                Assert.Equal("Development", result["AZURE_FUNCTIONS_ENVIRONMENT"]);
            }
        }

        [Fact]
        public void ConfigureHostLoggingForUserLogLevel_SetsEnvironmentVariable_WhenNeitherEnvVarNorHostJsonAreSet()
        {
            // Arrange
            var hostJsonConfig = TestUtilities.CreateSetupWithConfiguration(new Dictionary<string, string>());
            var loggingFilterHelper = new LoggingFilterHelper(hostJsonConfig, false, "Debug");

            // Clear environment variable if it exists
            string envVarName = Constants.FunctionLogLevel;
            string originalValue = Environment.GetEnvironmentVariable(envVarName);
            Environment.SetEnvironmentVariable(envVarName, null);

            try
            {
                // Act
                StartHostAction.ConfigureHostLoggingForUserLogLevel(loggingFilterHelper, hostJsonConfig);

                // Assert
                string actualValue = Environment.GetEnvironmentVariable(envVarName);
                Assert.Equal("Debug", actualValue);
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(envVarName, originalValue);
            }
        }

        [Fact]
        public void ConfigureHostLoggingForUserLogLevel_DoesNotSetEnvironmentVariable_WhenEnvVarAlreadySet()
        {
            // Arrange
            var hostJsonConfig = TestUtilities.CreateSetupWithConfiguration(new Dictionary<string, string>());
            var loggingFilterHelper = new LoggingFilterHelper(hostJsonConfig, false, "Debug");

            string envVarName = Constants.FunctionLogLevel;
            string originalValue = Environment.GetEnvironmentVariable(envVarName);
            Environment.SetEnvironmentVariable(envVarName, "Warning");

            try
            {
                // Act
                StartHostAction.ConfigureHostLoggingForUserLogLevel(loggingFilterHelper, hostJsonConfig);

                // Assert - should preserve existing env var value
                string actualValue = Environment.GetEnvironmentVariable(envVarName);
                Assert.Equal("Warning", actualValue);
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(envVarName, originalValue);
            }
        }

        [Fact]
        public void ConfigureHostLoggingForUserLogLevel_DoesNotSetEnvironmentVariable_WhenHostJsonHasFunctionLogLevel()
        {
            // Arrange
            var hostJsonSettings = new Dictionary<string, string>
            {
                [ConfigurationPath.Combine(ConfigurationSectionNames.JobHost, "logging:logLevel:Function")] = "Error"
            };
            var hostJsonConfig = TestUtilities.CreateSetupWithConfiguration(hostJsonSettings);
            var loggingFilterHelper = new LoggingFilterHelper(hostJsonConfig, false, "Debug");

            string envVarName = Constants.FunctionLogLevel;
            string originalValue = Environment.GetEnvironmentVariable(envVarName);
            Environment.SetEnvironmentVariable(envVarName, null);

            try
            {
                // Act
                StartHostAction.ConfigureHostLoggingForUserLogLevel(loggingFilterHelper, hostJsonConfig);

                // Assert - should not set env var since host.json has the setting
                string actualValue = Environment.GetEnvironmentVariable(envVarName);
                Assert.Null(actualValue);
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(envVarName, originalValue);
            }
        }

        [Fact]
        public void ConfigureHostLoggingForUserLogLevel_AlwaysSetsPythonDebugLogging()
        {
            // Arrange
            var hostJsonConfig = TestUtilities.CreateSetupWithConfiguration(new Dictionary<string, string>());
            var loggingFilterHelper = new LoggingFilterHelper(hostJsonConfig, false, "Information");

            string pythonEnvVar = "PYTHON_ENABLE_DEBUG_LOGGING";
            string originalValue = Environment.GetEnvironmentVariable(pythonEnvVar);
            Environment.SetEnvironmentVariable(pythonEnvVar, null);

            try
            {
                // Act
                StartHostAction.ConfigureHostLoggingForUserLogLevel(loggingFilterHelper, hostJsonConfig);

                // Assert
                string actualValue = Environment.GetEnvironmentVariable(pythonEnvVar);
                Assert.Equal("1", actualValue);
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(pythonEnvVar, originalValue);
            }
        }

        [Fact]
        public void ConfigureHostLoggingForUserLogLevel_DoesNotOverridePythonDebugLogging_WhenAlreadySet()
        {
            // Arrange
            var hostJsonConfig = TestUtilities.CreateSetupWithConfiguration(new Dictionary<string, string>());
            var loggingFilterHelper = new LoggingFilterHelper(hostJsonConfig, false, "Information");

            string pythonEnvVar = "PYTHON_ENABLE_DEBUG_LOGGING";
            string originalValue = Environment.GetEnvironmentVariable(pythonEnvVar);
            Environment.SetEnvironmentVariable(pythonEnvVar, "0");

            try
            {
                // Act
                StartHostAction.ConfigureHostLoggingForUserLogLevel(loggingFilterHelper, hostJsonConfig);

                // Assert - should preserve existing value
                string actualValue = Environment.GetEnvironmentVariable(pythonEnvVar);
                Assert.Equal("0", actualValue);
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(pythonEnvVar, originalValue);
            }
        }

        [Fact]
        public void GetCurrentWorkerRuntimeLanguage_NativeWithGoMod_ResolvesToGo()
        {
            string envVar = Constants.FunctionsWorkerRuntime;
            string original = Environment.GetEnvironmentVariable(envVar);
            Environment.SetEnvironmentVariable(envVar, "native");

            var fileSystem = Substitute.For<IFileSystem>();
            fileSystem.File.Exists(Arg.Is<string>(p => p.EndsWith("go.mod"))).Returns(true);

            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetSecrets()).Returns(new Dictionary<string, string>());

            try
            {
                using (FileSystemHelpers.Override(fileSystem))
                {
                    var resolved = WorkerRuntimeLanguageHelper.GetCurrentWorkerRuntimeLanguage(secretsManager.Object);

                    resolved.Should().Be(WorkerRuntime.Go);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(envVar, original);
            }
        }

        [Fact]
        public void GetCurrentWorkerRuntimeLanguage_NativeWithoutGoMod_Throws()
        {
            string envVar = Constants.FunctionsWorkerRuntime;
            string original = Environment.GetEnvironmentVariable(envVar);
            Environment.SetEnvironmentVariable(envVar, "native");

            var fileSystem = Substitute.For<IFileSystem>();
            fileSystem.File.Exists(Arg.Any<string>()).Returns(false);

            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetSecrets()).Returns(new Dictionary<string, string>());

            try
            {
                using (FileSystemHelpers.Override(fileSystem))
                {
                    Action act = () => WorkerRuntimeLanguageHelper.GetCurrentWorkerRuntimeLanguage(secretsManager.Object);

                    act.Should().Throw<CliException>()
                        .Which.Message.Should().Contain("native");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(envVar, original);
            }
        }

        [Fact]
        public void GetCurrentWorkerRuntimeLanguage_NonNativeRuntime_ReturnsRuntime()
        {
            string envVar = Constants.FunctionsWorkerRuntime;
            string original = Environment.GetEnvironmentVariable(envVar);
            Environment.SetEnvironmentVariable(envVar, "python");

            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetSecrets()).Returns(new Dictionary<string, string>());

            try
            {
                var resolved = WorkerRuntimeLanguageHelper.GetCurrentWorkerRuntimeLanguage(secretsManager.Object);

                resolved.Should().Be(WorkerRuntime.Python);
            }
            finally
            {
                Environment.SetEnvironmentVariable(envVar, original);
            }
        }

        [Fact]
        public void ParseArgs_NoAddressAndNoConfig_DefaultsToLoopback()
        {
            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetHostStartSettings()).Returns(new HostStartSettings());

            var action = new StartHostAction(secretsManager.Object, Mock.Of<IProcessManager>());
            action.ParseArgs(Array.Empty<string>());

            action.Address.Should().Be("127.0.0.1");
            action.ResolveBindAddress().Should().Be(IPAddress.Loopback);
        }

        [Fact]
        public void ParseArgs_ExplicitAddress_OverridesDefault()
        {
            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetHostStartSettings()).Returns(new HostStartSettings());

            var action = new StartHostAction(secretsManager.Object, Mock.Of<IProcessManager>());
            action.ParseArgs(["--address", "0.0.0.0"]);

            action.Address.Should().Be("0.0.0.0");
            action.ResolveBindAddress().Should().Be(IPAddress.Any);
        }

        [Fact]
        public void ParseArgs_ConfigAddress_UsedWhenNoFlag()
        {
            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetHostStartSettings())
                .Returns(new HostStartSettings { LocalHttpAddress = "0.0.0.0" });

            var action = new StartHostAction(secretsManager.Object, Mock.Of<IProcessManager>());
            action.ParseArgs(Array.Empty<string>());

            action.Address.Should().Be("0.0.0.0");
            action.ResolveBindAddress().Should().Be(IPAddress.Any);
        }

        [Fact]
        public void ResolveBindAddress_InvalidAddress_ThrowsCliException()
        {
            var secretsManager = new Mock<ISecretsManager>();
            secretsManager.Setup(s => s.GetHostStartSettings()).Returns(new HostStartSettings());

            var action = new StartHostAction(secretsManager.Object, Mock.Of<IProcessManager>())
            {
                Address = "not-an-ip"
            };

            Action act = () => action.ResolveBindAddress();
            act.Should().Throw<CliException>().WithMessage("*not-an-ip*");
        }
    }
}
