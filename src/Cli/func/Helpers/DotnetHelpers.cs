// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.RegularExpressions;
using Azure.Functions.Cli.Common;
using Colors.Net;
using Microsoft.Azure.WebJobs.Extensions.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Azure.Functions.Cli.Common.OutputTheme;

namespace Azure.Functions.Cli.Helpers
{
    public static partial class DotnetHelpers
    {
        private const string InProcTemplateBasePackId = "Microsoft.Azure.WebJobs";
        private const string IsolatedTemplateBasePackId = "Microsoft.Azure.Functions.Worker";

        /// <summary>
        /// Gets or sets test hook to intercept 'dotnet new' invocations for unit tests.
        /// If null, real process execution is used.
        /// </summary>
        internal static Func<string, Task<int>> RunDotnetNewFunc { get; set; } = null;

        private static Task<int> RunDotnetNewAsync(string args)
            => (RunDotnetNewFunc is not null)
                ? RunDotnetNewFunc(args)
                : new Executable("dotnet", args).RunAsync();

        public static void EnsureDotnet()
        {
            try
            {
                _ = DotnetMuxer.GetMuxerPath();
            }
            catch (InvalidOperationException ex)
            {
                throw new CliException(
                    "Unable to locate the .NET SDK. Install the .NET SDK from https://aka.ms/dotnet-download or configure PATH | DOTNET_ROOT | DOTNET_HOST_PATH so that 'dotnet' is discoverable.",
                    ex);
            }
        }

        /// <summary>
        /// Function that determines TargetFramework of a project even when it's defined outside of the .csproj file,
        /// e.g. in Directory.Build.props.
        /// </summary>
        /// <param name="workingDirectory">Directory containing the .csproj file.</param>
        /// <returns>Target framework, e.g. net8.0.</returns>
        /// <exception cref="CliException">Unable to determine target framework.</exception>
        public static async Task<string> DetermineTargetFrameworkAsync(string workingDirectory)
        {
            EnsureDotnet();

            string projectFilePath = ProjectHelpers.FindProjectFile(workingDirectory);

            string args =
                $"msbuild \"{projectFilePath}\" " +
                "-nologo -v:q -restore:false " +
                "-getProperty:TargetFrameworks " +
                "-getProperty:TargetFramework";

            var exe = new Executable(
                "dotnet",
                args,
                workingDirectory: workingDirectory,
                environmentVariables: new Dictionary<string, string> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" });

            var stdOut = new StringBuilder();
            var stdErr = new StringBuilder();

            int exit = await exe.RunAsync(s => stdOut.Append(s), s => stdErr.Append(s));
            if (exit != 0)
            {
                throw new CliException(
                    $"Unable to evaluate target framework for '{projectFilePath}'.\nError output:\n{stdErr}");
            }

            string output = stdOut.ToString();

            var uniqueTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in TargetFrameworkHelper.TfmRegex.Matches(output))
            {
                if (m.Success && !string.IsNullOrEmpty(m.Value))
                {
                    uniqueTfms.Add(m.Value);
                }
            }

            if (uniqueTfms.Count == 0)
            {
                throw new CliException(
                    $"Could not parse target framework from msbuild output for '{projectFilePath}'.\nStdout:\n{output}\nStderr:\n{stdErr}");
            }

            if (uniqueTfms.Count == 1)
            {
                return uniqueTfms.First();
            }

            ColoredConsole.WriteLine("Multiple target frameworks detected.");
            SelectionMenuHelper.DisplaySelectionWizardPrompt("target framework");
            return SelectionMenuHelper.DisplaySelectionWizard(uniqueTfms.ToArray());
        }

        public static async Task DeployDotnetProject(string name, bool force, WorkerRuntime workerRuntime, string targetFramework = "", string language = "")
        {
            await TemplateOperationAsync(
                async () =>
                {
                    var frameworkString = string.IsNullOrEmpty(targetFramework)
                        ? string.Empty
                        : $"--Framework \"{targetFramework}\"";

                    var languageString = string.IsNullOrEmpty(language)
                        ? string.Empty
                        : $"--language \"{language}\"";

                    var connectionString = $"--StorageConnectionStringValue \"{Constants.StorageEmulatorConnectionString}\"";
                    var templateOptions = GetTemplateCreationOptions(workerRuntime);
                    var exe = new Executable("dotnet", $"new func {frameworkString} {languageString} --AzureFunctionsVersion v4 --name {name} {connectionString} {(force ? "--force" : string.Empty)}{templateOptions}");
                    var exitCode = await exe.RunAsync(o => { }, e => ColoredConsole.Error.WriteLine(ErrorColor(e)));
                    if (exitCode != 0)
                    {
                        throw new CliException("Error creating project template");
                    }
                },
                workerRuntime);
        }

        public static async Task DeployDotnetFunction(string templateName, string functionName, string namespaceStr, string language, WorkerRuntime workerRuntime, AuthorizationLevel? httpAuthorizationLevel = null)
        {
            if (GlobalCoreToolsSettings.IsVerbose)
            {
                ColoredConsole.WriteLine(VerboseColor($"{Environment.NewLine}Creating dotnet function..."));
            }

            await TemplateOperationAsync(
                async () =>
                {
                    // In .NET 6.0, the 'dotnet new' command requires the short name.
                    string templateShortName = GetTemplateShortName(templateName);
                    string exeCommandArguments = $"new {templateShortName} --name {functionName} --namespace {namespaceStr} --language {language}";
                    if (httpAuthorizationLevel != null)
                    {
                        if (templateName.Equals(Constants.HttpTriggerTemplateName, StringComparison.OrdinalIgnoreCase))
                        {
                            exeCommandArguments += $" --AccessRights {httpAuthorizationLevel}";
                        }
                        else
                        {
                            throw new CliException(Constants.AuthLevelErrorMessage);
                        }
                    }

                    var exe = new Executable("dotnet", exeCommandArguments + GetTemplateCreationOptions(workerRuntime));
                    string dotnetNewErrorMessage = string.Empty;
                    var exitCode = await exe.RunAsync(o => { }, e =>
                    {
                        dotnetNewErrorMessage = string.Concat(dotnetNewErrorMessage, Environment.NewLine, e);
                    });

                    if (exitCode != 0)
                    {
                        // Only print the error message from dotnet new command when command was not successful to avoid confusing people.
                        if (!string.IsNullOrWhiteSpace(dotnetNewErrorMessage))
                        {
                            ColoredConsole.Error.WriteLine(ErrorColor(dotnetNewErrorMessage));
                        }

                        throw new CliException("Error creating function.");
                    }
                },
                workerRuntime);
        }

        internal static string GetTemplateShortName(string templateName) => templateName.ToLowerInvariant() switch
        {
            "blobtrigger" => "blob",
            "eventgridblobtrigger" => "eventgridblob",
            "cosmosdbtrigger" => "cosmos",
            "connectortriggeroffice365onnewemailv3" => "connector-office365-onnewemailv3",
            "connectortriggersharepointgetonnewfileitems" => "connector-sharepoint-getonnewfileitems",
            "connectortriggerteamsonnewchannelmessage" => "connector-teams-onnewchannelmessage",
            "connectortriggeronedriveonnewfilesv2" => "connector-onedrive-onnewfilesv2",
            "connectortriggerdataversesubscribeonnewitems" => "connector-dataverse-subscribeonnewitems",
            "durablefunctionsorchestration" => "durable",
            "eventgridtrigger" => "eventgrid",
            "eventgridcloudeventtrigger" => "eventgridcloudevent",
            "eventhubtrigger" => "eventhub",
            "httptrigger" => "http",
            "iothubtrigger" => "iothub",
            "kafkatrigger" => "kafka",
            "kafkaoutput" => "kafkao",
            "mcptooltrigger" => "mcptooltrigger",
            "mcpresourcetrigger" => "mcpresourcetrigger",
            "mcpprompttrigger" => "mcpprompttrigger",
            "queuetrigger" => "queue",
            "sendgrid" => "sendgrid",
            "servicebusqueuetrigger" => "squeue",
            "servicebustopictrigger" => "stopic",
            "timertrigger" => "timer",
            _ => throw new ArgumentException($"Unknown template '{templateName}'", nameof(templateName))
        };

        internal static IEnumerable<string> GetTemplates(WorkerRuntime workerRuntime, string language = "")
        {
            if (workerRuntime == WorkerRuntime.DotnetIsolated)
            {
                if (language.Equals("F#", StringComparison.OrdinalIgnoreCase))
                {
                    return
                    [
                        "HttpTrigger",
                        "BlobTrigger",
                        "QueueTrigger",
                        "TimerTrigger",
                        "EventHubTrigger",
                        "EventGridTrigger",
                        "CosmosDBTrigger"
                    ];
                }

                return
                [
                    "McpToolTrigger",
                    "McpResourceTrigger",
                    "McpPromptTrigger",
                    "QueueTrigger",
                    "HttpTrigger",
                    "BlobTrigger",
                    "EventGridBlobTrigger",
                    "TimerTrigger",
                    "EventHubTrigger",
                    "ServiceBusQueueTrigger",
                    "ServiceBusTopicTrigger",
                    "EventGridTrigger",
                    "CosmosDBTrigger",
                    "DurableFunctionsOrchestration",
                    "DurableFunctionsEntityClass",
                    "DurableFunctionsEntityFunction",
                    "ConnectorTriggerOffice365OnNewEmailV3",
                    "ConnectorTriggerSharePointGetOnNewFileItems",
                    "ConnectorTriggerTeamsOnNewChannelMessage",
                    "ConnectorTriggerOneDriveOnNewFilesV2",
                    "ConnectorTriggerDataverseSubscribeOnNewItems"
                ];
            }

            return
            [
                "QueueTrigger",
                "HttpTrigger",
                "BlobTrigger",
                "TimerTrigger",
                "KafkaTrigger",
                "KafkaOutput",
                "DurableFunctionsOrchestration",
                "DurableFunctionsEntityClass",
                "DurableFunctionsEntityFunction",
                "SendGrid",
                "EventHubTrigger",
                "ServiceBusQueueTrigger",
                "ServiceBusTopicTrigger",
                "EventGridTrigger",
                "EventGridCloudEventTrigger",
                "CosmosDBTrigger",
                "IotHubTrigger",
            ];
        }

        public static bool CanDotnetBuild()
        {
            EnsureDotnet();

            // dotnet build will only search for .csproj files within the current directory (when no .csproj file is passed), so we limit our search to that directory only
            var csProjFiles = FileSystemHelpers.GetFiles(Environment.CurrentDirectory, searchPattern: "*.csproj", searchOption: SearchOption.TopDirectoryOnly).ToList();
            var fsProjFiles = FileSystemHelpers.GetFiles(Environment.CurrentDirectory, searchPattern: "*.fsproj", searchOption: SearchOption.TopDirectoryOnly).ToList();

            // If the project name is extensions only then is extensions.csproj a valid csproj file
            if (!Path.GetFileName(Environment.CurrentDirectory).Equals("extensions"))
            {
                csProjFiles.Remove("extensions.csproj");
                fsProjFiles.Remove("extensions.fsproj");
            }

            if (csProjFiles.Count + fsProjFiles.Count > 1)
            {
                throw new CliException($"Can't determine Project to build. Expected 1 .csproj or .fsproj but found {csProjFiles.Count + fsProjFiles.Count}");
            }

            return csProjFiles.Count + fsProjFiles.Count == 1;
        }

        public static async Task BuildAndChangeDirectory(string outputPath, string cliParams, bool honorProjectOutputPath = false)
        {
            if (CanDotnetBuild())
            {
                string projectOutputPath = honorProjectOutputPath
                    ? await GetRedirectedOutputDirectoryAsync(Environment.CurrentDirectory)
                    : null;

                await BuildDotnetProject(projectOutputPath is null ? outputPath : null, cliParams);
                Environment.CurrentDirectory = projectOutputPath ?? Path.Combine(Environment.CurrentDirectory, outputPath);
            }
            else if (StaticSettings.IsDebug)
            {
                ColoredConsole.WriteLine("Could not find a valid .csproj file. Skipping the build.");
            }
        }

        /// <summary>
        /// Gets the directory MSBuild builds the project into when the project redirects its build output,
        /// e.g. with UseArtifactsOutput or an OutputPath defined in Directory.Build.props.
        /// </summary>
        /// <param name="projectDirectory">Directory containing the project file.</param>
        /// <returns>The output directory, or null when the project builds into its own bin folder or the directory can't be determined.</returns>
        internal static async Task<string> GetRedirectedOutputDirectoryAsync(string projectDirectory)
        {
            var exe = new Executable(
                "dotnet",
                "msbuild -nologo -v:q -restore:false -getProperty:UseArtifactsOutput -getProperty:TargetFrameworks -getProperty:MSBuildProjectDirectory -getProperty:TargetDir",
                workingDirectory: projectDirectory,
                environmentVariables: new Dictionary<string, string> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" });

            var stdOut = new StringBuilder();
            if (await exe.RunAsync(s => stdOut.Append(s)) != 0)
            {
                return null;
            }

            JToken properties;
            try
            {
                properties = JObject.Parse(stdOut.ToString())["Properties"];
            }
            catch (JsonException)
            {
                return null;
            }

            string targetDir = properties?.Value<string>("TargetDir");

            // TargetDir is only final per target framework, so multi-targeted projects keep the explicit output path.
            if (string.IsNullOrEmpty(targetDir) || !string.IsNullOrEmpty(properties.Value<string>("TargetFrameworks")))
            {
                return null;
            }

            // Compare against MSBuild's view of the project directory: it resolves symlinks, projectDirectory may not.
            // Linux file systems are case-sensitive, so BIN/ there is a different directory than bin/.
            StringComparison pathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string defaultOutputRoot = Path.Combine(properties.Value<string>("MSBuildProjectDirectory") ?? projectDirectory, "bin") + Path.DirectorySeparatorChar;
            bool isRedirected = string.Equals(properties.Value<string>("UseArtifactsOutput"), "true", StringComparison.OrdinalIgnoreCase)
                || !Path.GetFullPath(targetDir).StartsWith(defaultOutputRoot, pathComparison);

            return isRedirected ? targetDir : null;
        }

        public static async Task<bool> BuildDotnetProject(string outputPath, string dotnetCliParams, bool showOutput = true)
        {
            string outputArgument = string.Empty;
            if (outputPath is not null)
            {
                if (FileSystemHelpers.DirectoryExists(outputPath))
                {
                    FileSystemHelpers.DeleteDirectorySafe(outputPath);
                }

                outputArgument = $"--output {outputPath} ";
            }

            var exe = new Executable("dotnet", $"build {outputArgument}{dotnetCliParams}");
            var exitCode = showOutput
                ? await exe.RunAsync(o => ColoredConsole.WriteLine(o), e => ColoredConsole.Error.WriteLine(e))
                : await exe.RunAsync();

            if (exitCode != 0)
            {
                throw new CliException("Error building project");
            }

            return true;
        }

        public static string GetCsprojOrFsproj()
        {
            EnsureDotnet();
            var csProjFiles = FileSystemHelpers.GetFiles(Environment.CurrentDirectory, searchPattern: "*.csproj").ToList();
            if (csProjFiles.Count == 1)
            {
                return csProjFiles.First();
            }
            else
            {
                var fsProjFiles = FileSystemHelpers.GetFiles(Environment.CurrentDirectory, searchPattern: "*.fsproj").ToList();
                if (fsProjFiles.Count == 1)
                {
                    return fsProjFiles.First();
                }
                else
                {
                    throw new CliException($"Can't determine Project to build. Expected 1 .csproj or .fsproj but found {csProjFiles.Count + fsProjFiles.Count}");
                }
            }
        }

        internal static async Task TemplateOperationAsync(Func<Task> action, WorkerRuntime workerRuntime)
        {
            EnsureDotnet();

            // If we have enabled custom hives (for E2E tests), install templates there and run the action
            if (UseCustomTemplateHive())
            {
                await EnsureTemplatesInCustomHiveAsync(action, workerRuntime);
                return;
            }

            // Default CLI behaviour: Templates are installed globally, so we need to install/uninstall them around the action
            if (workerRuntime == WorkerRuntime.DotnetIsolated)
            {
                await EnsureIsolatedTemplatesInstalledAsync(action);
            }
            else
            {
                await EnsureInProcTemplatesInstalledAsync(action);
            }
        }

        private static async Task EnsureTemplatesInCustomHiveAsync(Func<Task> action, WorkerRuntime workerRuntime)
        {
            string hive = Path.GetFullPath(GetHivePath(workerRuntime));
            FileSystemHelpers.EnsureDirectory(hive);
            string readyFile = Path.Combine(hive, CustomHiveReadyFileName);

            // Separate func processes share this hive. A populated packages directory can still
            // belong to an installation in progress, so readiness is published under the same lock.
            await FileLockHelper.WithFileLockAsync(
                Path.Combine(hive, ".install.lock"),
                async () =>
                {
                    if (File.Exists(readyFile) && FileSystemHelpers.EnsureDirectoryNotEmpty(Path.Combine(hive, "packages")))
                    {
                        return;
                    }

                    File.Delete(readyFile);
                    Func<Task> installTemplates = workerRuntime == WorkerRuntime.DotnetIsolated
                        ? InstallIsolatedTemplates
                        : InstallInProcTemplates;

                    await installTemplates();
                    await File.WriteAllTextAsync(readyFile, string.Empty);
                },
                maxAttempts: 300);

            await action();
        }

        private static async Task EnsureIsolatedTemplatesInstalledAsync(Func<Task> action)
        {
            try
            {
                // Uninstall any existing webjobs templates, as they conflict with isolated templates
                await UninstallInProcTemplates();

                // Install the latest isolated templates
                await InstallIsolatedTemplates();
                await action();
            }
            finally
            {
                await UninstallIsolatedTemplates();
            }
        }

        private static async Task EnsureInProcTemplatesInstalledAsync(Func<Task> action)
        {
            try
            {
                // Uninstall any existing isolated templates, as they conflict with webjobs templates
                await UninstallIsolatedTemplates();

                // Install the latest webjobs templates
                await InstallInProcTemplates();
                await action();
            }
            finally
            {
                await UninstallInProcTemplates();
            }
        }

        private static string[] GetNupkgFiles(string templatesPath)
        {
            var templatesLocation = Path.Combine(
                   Path.GetDirectoryName(AppContext.BaseDirectory),
                   Path.Combine(templatesPath));

            if (!FileSystemHelpers.DirectoryExists(templatesLocation))
            {
                throw new CliException($"Can't find templates location. Looked under '{templatesLocation}'");
            }

            return Directory.GetFiles(templatesLocation, "*.nupkg", SearchOption.TopDirectoryOnly);
        }

        private static Task InstallIsolatedTemplates() => DotnetTemplatesAction("install", WorkerRuntime.DotnetIsolated, Path.Combine("templates", $"net-isolated"));

        private static Task UninstallIsolatedTemplates() => DotnetTemplatesAction("uninstall", WorkerRuntime.DotnetIsolated, nugetPackageList: [$"{IsolatedTemplateBasePackId}.ProjectTemplates", $"{IsolatedTemplateBasePackId}.ItemTemplates"]);

        private static Task InstallInProcTemplates() => DotnetTemplatesAction("install", WorkerRuntime.Dotnet, "templates");

        private static Task UninstallInProcTemplates() => DotnetTemplatesAction("uninstall", WorkerRuntime.Dotnet, nugetPackageList: [$"{InProcTemplateBasePackId}.ProjectTemplates", $"{InProcTemplateBasePackId}.ItemTemplates"]);

        private static async Task DotnetTemplatesAction(string action, WorkerRuntime workerRuntime, string templateDirectory = null, string[] nugetPackageList = null)
        {
            string[] list;

            if (!string.IsNullOrEmpty(templateDirectory))
            {
                list = GetNupkgFiles(templateDirectory);
            }
            else
            {
                list = nugetPackageList ?? Array.Empty<string>();
            }

            bool customHiveEnabled = TryGetCustomHiveArg(workerRuntime, out string customHive);
            bool customHiveInstall = customHiveEnabled && action == "install";
            if (customHiveInstall && list.Length == 0)
            {
                throw new CliException($"No template packages found in '{templateDirectory}' to install in the custom hive.");
            }

            foreach (var nupkg in list)
            {
                // A failed previous attempt may already have installed one of the packages.
                string force = customHiveInstall ? " --force" : string.Empty;
                var args = $"new {action} \"{nupkg}\"{force} {customHive}";
                int exitCode = await RunDotnetNewAsync(args);
                if (customHiveInstall && exitCode != 0)
                {
                    throw new CliException($"Failed to install template package '{nupkg}' in the custom hive (dotnet new exited with code {exitCode}).");
                }
            }
        }
    }
}
