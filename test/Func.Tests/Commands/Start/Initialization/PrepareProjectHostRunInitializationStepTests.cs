// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Commands.Start.Initialization.Rendering;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;
using NSubstitute;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Commands.Start.Initialization;

public class PrepareProjectHostRunInitializationStepTests : IDisposable
{
    private const string EncryptedSecretSentinel = "S1_SYNTHETIC_CIPHERTEXT_SENTINEL";
    private const string EncryptedSettingsError =
        "Azure Functions CLI cannot start the Functions Host while local.settings.json is encrypted. "
        + "Decrypt the file before trying again, "
        + "or remove it if it is no longer needed.";

    private readonly string _projectDir;
    private readonly IInteractionService _interaction = Substitute.For<IInteractionService>();
    private readonly IProcessEnvironment _processEnv = Substitute.For<IProcessEnvironment>();
    private readonly ILocalSettingsProvider _localSettings = Substitute.For<ILocalSettingsProvider>();
    private readonly IHostSecretsDirectory _hostSecrets = Substitute.For<IHostSecretsDirectory>();

    public PrepareProjectHostRunInitializationStepTests()
    {
        _projectDir = Path.Combine(Path.GetTempPath(), "prep-host-step-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_projectDir);
        _processEnv.Get(Arg.Any<string>()).Returns((string?)null);
    }

    public void Dispose()
    {
        if (Directory.Exists(_projectDir))
        {
            Directory.Delete(_projectDir, recursive: true);
        }
    }

    [Fact]
    public async Task PopulatesEnvFromLocalSettings()
    {
        SetLocalSettings(new() { ["MyKey"] = "MyValue" });
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables["MyKey"].Should().Be("MyValue");
        _interaction.DidNotReceiveWithAnyArgs().WriteWarning(default!);
    }

    [Fact]
    public async Task ExposesSelectedWorkerOnHostRunContext()
    {
        SetLocalSettings([]);
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.Worker.Should().BeSameAs(context.State.Worker);
        context.State.HostRunContext.EnvironmentVariables[FunctionsProjectHostRunContext.WorkerRuntimeEnvironmentVariable]
            .Should().Be(context.State.Worker!.WorkerRuntime);
    }

    [Theory]
    [InlineData("PrivateSetting")]
    [InlineData(EncryptedSecretSentinel)]
    public async Task EncryptedValues_FailBeforePreparationWithFixedValueFreeDiagnostic(string settingName)
    {
        string settingsPath = SetEncryptedLocalSettings(new() { [settingName] = EncryptedSecretSentinel });
        byte[] originalBytes = File.ReadAllBytes(settingsPath);
        DateTime originalWriteTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(settingsPath, originalWriteTime);
        var project = new FakeProject(_projectDir);
        var renderer = new RecordingRenderer();
        var stackConfigurations = new Dictionary<IProjectStack, StartHostConfiguration>
        {
            [FakeProject.NodeStack] = new StartHostConfiguration { StartupNotice = "Startup notice must not run." },
        };
        StartInitializationStepContext context = NewContext(project, renderer, stackConfigurations: stackConfigurations);

        Func<Task> action = () => NewStep().ExecuteAsync(context, CancellationToken.None);

        GracefulException exception = (await action.Should().ThrowExactlyAsync<GracefulException>()).Which;
        exception.Message.Should().Be(EncryptedSettingsError);
        exception.IsUserError.Should().BeTrue();
        exception.VerboseMessage.Should().BeNull();
        exception.InnerException.Should().BeNull();
        exception.ToString().Should().NotContain(EncryptedSecretSentinel).And.NotContain(settingName);
        project.PrepareCalled.Should().BeFalse();
        context.State.HostRunContext.Should().BeNull();
        renderer.Events.Should().BeEmpty();
        _interaction.ReceivedCalls().Should().BeEmpty();
        File.ReadAllBytes(settingsPath).Should().Equal(originalBytes);
        File.GetLastWriteTimeUtc(settingsPath).Should().Be(originalWriteTime);
        Directory.Exists(Path.Combine(_projectDir, CliConfigurationNames.ProjectConfigFolderName)).Should().BeFalse();
        Directory.EnumerateFiles(_projectDir, "*", SearchOption.AllDirectories).Should().Equal(settingsPath);
    }

    [Fact]
    public async Task EncryptedValues_ResolvedSourcesStillFailBeforePreparation()
    {
        SetEncryptedLocalSettings(new()
        {
            ["FUNCTIONS_WORKER_RUNTIME"] = EncryptedSecretSentinel,
            ["ProcessKey"] = EncryptedSecretSentinel,
            ["HostKey"] = EncryptedSecretSentinel,
            ["BundleKey"] = EncryptedSecretSentinel,
            ["StackKey"] = EncryptedSecretSentinel,
        });
        _processEnv.Get("ProcessKey").Returns("fromShell");
        var project = new FakeProject(_projectDir);
        var stackConfigurations = new Dictionary<IProjectStack, StartHostConfiguration>
        {
            [FakeProject.NodeStack] = new StartHostConfiguration
            {
                EnvironmentVariables = new Dictionary<string, string> { ["StackKey"] = "fromStack" },
            },
        };
        StartInitializationStepContext context = NewContext(project, stackConfigurations: stackConfigurations);
        context.State.HostEnvironmentVariables["HostKey"] = "fromHost";
        context.State.BundleEnvVarsForHost["BundleKey"] = "fromBundle";

        Func<Task> action = () => NewStep().ExecuteAsync(context, CancellationToken.None);

        (await action.Should().ThrowExactlyAsync<GracefulException>()).Which.Message.Should().Be(EncryptedSettingsError);
        project.PrepareCalled.Should().BeFalse();
        context.State.HostRunContext.Should().BeNull();
        _interaction.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EncryptedFileWithoutValues_FailsBeforePreparationInEveryMode(bool demoMode)
    {
        SetEncryptedLocalSettings([]);
        var project = new FakeProject(_projectDir);
        StartInitializationStepContext context = NewContext(project, demoMode: demoMode);

        Func<Task> action = () => NewStep().ExecuteAsync(context, CancellationToken.None);

        (await action.Should().ThrowExactlyAsync<GracefulException>()).Which.Message.Should().Be(EncryptedSettingsError);
        project.PrepareCalled.Should().BeFalse();
        context.State.HostRunContext.Should().BeNull();
        _interaction.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task SecretsPath_IsResolvedForProjectAndKeptOutOfProjectEnvironment()
    {
        string secretsPath = Path.Combine(_projectDir, "home", "host", "secrets", "app");
        _hostSecrets.GetPath(Path.GetFullPath(_projectDir)).Returns(secretsPath);
        SetLocalSettings(new() { [HostSecretsDirectory.EnvironmentVariable] = "fromFile" });
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostSecretsPath.Should().Be(secretsPath);
        context.State.HostRunContext!.EnvironmentVariables.Values.Should().NotContain(secretsPath);
    }

    [Fact]
    public async Task LoadError_WarnsAndContinuesStartup()
    {
        SetLocalSettingsJson("""{ "Values": { "A": "1" "B": "2" } }""");
        var project = new FakeProject(_projectDir);
        StartInitializationStepContext context = NewContext(project);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        project.PrepareCalled.Should().BeTrue();
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("Ignoring local.settings.json") && m.Contains("LineNumber")));
    }

    [Fact]
    public async Task NonObjectValues_WarnsAndContinuesStartup()
    {
        SetLocalSettingsJson("""{ "Values": [] }""");
        var project = new FakeProject(_projectDir);
        StartInitializationStepContext context = NewContext(project);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        project.PrepareCalled.Should().BeTrue();
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("Ignoring Values in local.settings.json")));
    }

    [Fact]
    public async Task NonStringValues_WarnOnceListingKeysAndContinueStartup()
    {
        SetLocalSettingsJson("""{ "Values": { "Kept": "value", "Nested": { "Child": "x" }, "Flag": true } }""");
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables["Kept"].Should().Be("value");
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("""["Nested","Flag"]""") && m.Contains("must be strings")));
    }

    [Theory]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://vault.vault.azure.net/secrets/db/)")]
    [InlineData("  @microsoft.keyvault(VaultName=vault;SecretName=db)")]
    public async Task KeyVaultReference_WarnsAndPassesValueThrough(string reference)
    {
        SetLocalSettings(new() { ["DbPassword"] = reference });
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables["DbPassword"].Should().Be(reference);
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("'DbPassword'") && m.Contains("Key Vault reference")));
    }

    [Fact]
    public async Task KeyVaultReference_OverriddenByEnvironment_DoesNotWarnAboutReference()
    {
        SetLocalSettings(new() { ["DbPassword"] = "@Microsoft.KeyVault(SecretUri=https://vault.vault.azure.net/secrets/db/)" });
        _processEnv.Get("DbPassword").Returns("fromShell");
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        _interaction.DidNotReceive().WriteWarning(Arg.Is<string>(m => m.Contains("Key Vault reference")));
    }

    [Fact]
    public async Task LocalHttpAddress_WarnsThatItIsIgnored()
    {
        SetLocalSettingsJson("""{ "Host": { "LocalHttpAddress": "0.0.0.0" } }""");
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("Host.LocalHttpAddress")));
    }

    [Fact]
    public async Task EmptyKey_IsSkippedAndWarns()
    {
        SetLocalSettings(new() { [string.Empty] = "anything" });
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.ContainsKey(string.Empty).Should().BeFalse();
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("empty key", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task EmptyStringValue_IsPreserved()
    {
        SetLocalSettings(new() { ["ClearMe"] = string.Empty });
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.TryGetValue("ClearMe", out string? value).Should().BeTrue();
        value.Should().Be(string.Empty);
        _interaction.DidNotReceiveWithAnyArgs().WriteWarning(default!);
    }

    [Fact]
    public async Task ProcessEnvSet_OverridesLocalSettings_AndWarns()
    {
        SetLocalSettings(new() { ["MyKey"] = "fromFile" });
        _processEnv.Get("MyKey").Returns("fromShell");
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.ContainsKey("MyKey").Should().BeFalse();
        _interaction.Received(1).WriteWarning(Arg.Is<string>(m => m.Contains("MyKey") && m.Contains("already set", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ProcessEnvSet_IsCaseInsensitive()
    {
        SetLocalSettings(new() { ["MYKEY"] = "fromFile" });
        _processEnv.Get("MYKEY").Returns("fromShell");
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.ContainsKey("MYKEY").Should().BeFalse();
        context.State.HostRunContext!.EnvironmentVariables.ContainsKey("MyKey").Should().BeFalse();
    }

    [Fact]
    public async Task ProcessEnvNull_DoesNotBlockLocalSettings()
    {
        SetLocalSettings(new() { ["KeyA"] = "valueA" });
        _processEnv.Get("KeyA").Returns((string?)null);
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables["KeyA"].Should().Be("valueA");
        _interaction.DidNotReceiveWithAnyArgs().WriteWarning(default!);
    }

    [Fact]
    public async Task ProcessEnvEmptyString_BlocksLocalSettings()
    {
        SetLocalSettings(new() { ["KeyB"] = "valueB" });
        _processEnv.Get("KeyB").Returns(string.Empty);
        StartInitializationStepContext context = NewContext();

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.ContainsKey("KeyB").Should().BeFalse();
        _interaction.Received(1).WriteWarning(Arg.Is<string>(s => s.Contains("KeyB")));
    }

    [Fact]
    public async Task ProcessEnvPrecedence_DoesNotAffectOtherSources()
    {
        SetLocalSettings(new() { ["MyKey"] = "fromFile" });
        _processEnv.Get("MyKey").Returns("fromShell");
        _processEnv.Get("HostKey").Returns("fromShell");
        _processEnv.Get("BundleKey").Returns("fromShell");

        StartInitializationStepContext context = NewContext();
        context.State.HostEnvironmentVariables["HostKey"] = "fromHost";
        context.State.BundleEnvVarsForHost["BundleKey"] = "fromBundle";

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        IDictionary<string, string> env = context.State.HostRunContext!.EnvironmentVariables;
        env["HostKey"].Should().Be("fromHost");
        env["BundleKey"].Should().Be("fromBundle");
        env.ContainsKey("MyKey").Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WiresReporterToProjectContext()
    {
        SetLocalSettings([]);
        var renderer = new RecordingRenderer();
        var project = new ReportingProject(_projectDir);
        StartInitializationStepContext context = NewContext(project, renderer);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.Reporter.Should().NotBeNull();
        renderer.Events.Any(ev => ev is StartInitializationProgressEvent progress
            && progress.StepId == PrepareProjectHostRunInitializationStep.StepId
            && double.IsNaN(progress.Percent)
            && progress.Message == "running npm install").Should().BeTrue();
        renderer.Events.Any(ev => ev is StartInitializationLogEvent log
            && log.StepId == PrepareProjectHostRunInitializationStep.StepId
            && log.Line == "npm install output"
            && log.Severity == FunctionsReportSeverity.Warning).Should().BeTrue();
    }

    [Fact]
    public async Task Reporter_ForwardsStatusAndLog()
    {
        var renderer = new RecordingRenderer();
        StartInitializationStepContext context = NewContext(renderer: renderer, stepId: "adapter_step");
        await using var reporter = new FunctionsProjectHostRunReporter(context, CancellationToken.None);

        reporter.ReportStatus("building");
        reporter.WriteLog("build output", FunctionsReportSeverity.Error);
        await reporter.CompleteAsync();

        renderer.Events.Any(ev => ev is StartInitializationProgressEvent progress
            && progress.StepId == "adapter_step"
            && double.IsNaN(progress.Percent)
            && progress.Message == "building").Should().BeTrue();
        renderer.Events.Any(ev => ev is StartInitializationLogEvent log
            && log.StepId == "adapter_step"
            && log.Line == "build output"
            && log.Severity == FunctionsReportSeverity.Error).Should().BeTrue();
    }

    [Fact]
    public async Task StackHostConfiguration_ForMatchingStack_IsMergedWithHighestPriority()
    {
        SetLocalSettings(new() { ["SharedKey"] = "fromFile" });
        var stackConfigurations = new Dictionary<IProjectStack, StartHostConfiguration>
        {
            [FakeProject.NodeStack] = new StartHostConfiguration
            {
                EnvironmentVariables = new Dictionary<string, string>
                {
                    ["FUNCTIONS_CORETOOLS_DEFER_ENV__DOTNET_STARTUP_HOOKS"] = "Microsoft.Azure.Functions.Worker.Core",
                    ["SharedKey"] = "fromStack",
                },
            },
        };
        StartInitializationStepContext context = NewContext(stackConfigurations: stackConfigurations);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        IDictionary<string, string> env = context.State.HostRunContext!.EnvironmentVariables;
        env["FUNCTIONS_CORETOOLS_DEFER_ENV__DOTNET_STARTUP_HOOKS"].Should().Be("Microsoft.Azure.Functions.Worker.Core");
        env["SharedKey"].Should().Be("fromStack");
    }

    [Fact]
    public async Task StackHostConfiguration_ForNonMatchingStack_IsIgnored()
    {
        SetLocalSettings([]);
        var stackConfigurations = new Dictionary<IProjectStack, StartHostConfiguration>
        {
            [new TestProjectStack("dotnet", ".NET")] = new StartHostConfiguration
            {
                EnvironmentVariables = new Dictionary<string, string> { ["FUNCTIONS_ENABLE_DEBUGGER_WAIT"] = "True" },
            },
        };
        StartInitializationStepContext context = NewContext(stackConfigurations: stackConfigurations);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        context.State.HostRunContext!.EnvironmentVariables.ContainsKey("FUNCTIONS_ENABLE_DEBUGGER_WAIT").Should().BeFalse();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task StackItems_ReachOnlyMatchingProjectWithoutEnteringEnvironment(bool offline, bool noBuild)
    {
        SetLocalSettings([]);
        var configuration = new StartHostConfiguration();
        configuration.Items.Add<IFakePreparationOptions>(new FakePreparationOptions(true));
        configuration.Items.Add("sync-mode", "disabled");
        var otherItems = new FunctionsProjectItems();
        otherItems.Add<IFakePreparationOptions>(new FakePreparationOptions(false));
        var configurations = new Dictionary<IProjectStack, StartHostConfiguration>(ReferenceEqualityComparer.Instance)
        {
            [FakeProject.NodeStack] = configuration,
            [new TestProjectStack("other", "Other")] = new StartHostConfiguration { Items = otherItems },
        };
        var project = new FakeProject(_projectDir);
        StartInitializationStepContext context = NewContext(project, stackConfigurations: configurations, offline: offline, noBuild: noBuild);

        await NewStep().ExecuteAsync(context, CancellationToken.None);

        project.ObservedContext!.Worker.Should().BeSameAs(context.State.Worker);
        project.ObservedContext.Items.Get<IFakePreparationOptions>().NoSync.Should().BeTrue();
        project.ObservedContext.Items.Get<string>("sync-mode").Should().Be("disabled");
        project.ObservedContext.Items.Should().NotBeSameAs(configuration.Items);
        project.ObservedContext.Offline.Should().Be(offline);
        project.ObservedContext.SkipBuild.Should().Be(noBuild);
        project.ObservedContext.EnvironmentVariables.Keys.Should().NotContain("sync-mode");
    }

    [Fact]
    public async Task Items_ForNonMatchingStack_AreNotPassedToProject()
    {
        SetLocalSettings([]);
        var items = new FunctionsProjectItems();
        items.Add<IFakePreparationOptions>(new FakePreparationOptions(true));
        var configurations = new Dictionary<IProjectStack, StartHostConfiguration>(ReferenceEqualityComparer.Instance)
        {
            [new TestProjectStack("other", "Other")] = new StartHostConfiguration { Items = items },
        };
        var project = new FakeProject(_projectDir);

        await NewStep().ExecuteAsync(NewContext(project, stackConfigurations: configurations), CancellationToken.None);

        project.ObservedContext!.Items.Should().BeEmpty();
    }

    private string SetEncryptedLocalSettings(Dictionary<string, string> values)
    {
        string path = Path.Combine(_projectDir, CliConfigurationNames.LocalSettingsFileName);
        File.WriteAllText(path, JsonSerializer.Serialize(new { IsEncrypted = true, Values = values }));
        LocalSettingsSnapshot snapshot = new LocalSettingsProvider(new SystemFileSystem()).Get(new DirectoryInfo(_projectDir));
        _localSettings.Get(Arg.Any<IDirectory>()).Returns(snapshot);
        return path;
    }

    private void SetLocalSettingsJson(string json)
    {
        File.WriteAllText(Path.Combine(_projectDir, CliConfigurationNames.LocalSettingsFileName), json);
        LocalSettingsSnapshot snapshot = new LocalSettingsProvider(new SystemFileSystem()).Get(new DirectoryInfo(_projectDir));
        _localSettings.Get(Arg.Any<IDirectory>()).Returns(snapshot);
    }

    private void SetLocalSettings(Dictionary<string, string> values)
    {
        var snapshot = new LocalSettingsSnapshot { Values = values };
        _localSettings.Get(Arg.Any<IDirectory>()).Returns(snapshot);
    }

    private PrepareProjectHostRunInitializationStep NewStep()
        => new(_localSettings, _processEnv, _interaction, _hostSecrets);

    private StartInitializationStepContext NewContext(
        FunctionsProject? project = null,
        IStartInitializationRenderer? renderer = null,
        string? stepId = null,
        IReadOnlyDictionary<IProjectStack, StartHostConfiguration>? stackConfigurations = null,
        bool demoMode = true,
        bool offline = false,
        bool noBuild = false)
    {
        var options = new StartCommandOptions(
            WorkingDirectory.FromExplicit(_projectDir),
            Port: null, Cors: [], CorsCredentials: false, Functions: [],
            NoBuild: noBuild, EnableAuth: false, RequestedProfileName: null, RequestedHostVersion: null,
            Offline: offline, OutputMode: OutputMode.Plain, NoTui: true, LogFilePath: null,
            DemoMode: demoMode, DemoFunctionCount: 0, DemoSpeedMultiplier: 0.001, DemoAutoExit: true,
            StackHostConfigurations: stackConfigurations);

        var init = new StartInitializationContext(options, "5.0.0-test", IsInteractive: false, CanPrompt: false);
        var state = new StartInitializationState
        {
            Project = project ?? new FakeProject(_projectDir),
            Worker = CreateWorker(),
            ProfileName = "none",
        };
        renderer ??= Substitute.For<IStartInitializationRenderer>();
        IStartInitializationStep stepStub = Substitute.For<IStartInitializationStep>();
        stepStub.Id.Returns(stepId ?? PrepareProjectHostRunInitializationStep.StepId);
        return new StartInitializationStepContext(init, state, stepStub, renderer, TimeProvider.System);
    }

    private static IFunctionsWorker CreateWorker()
    {
        IFunctionsWorker worker = Substitute.For<IFunctionsWorker>();
        worker.WorkerRuntime.Returns("node");
        worker.WorkerConfigPath.Returns(Path.Combine(Path.GetTempPath(), "node", "worker.config.json"));
        return worker;
    }

    private class FakeProject(string directory) : FunctionsProject
    {
        public bool PrepareCalled { get; private set; }

        public FunctionsProjectHostRunContext? ObservedContext { get; private set; }

        public override IDirectory WorkingDirectory { get; } = new SystemFileSystem().GetDirectory(directory);

        internal static IProjectStack NodeStack { get; } = new TestProjectStack("node", "Node.js");

        public override IProjectStack Stack => NodeStack;

        public override bool SupportsExtensionBundles => true;

        public override FunctionsWorkerReference WorkerReference { get; } = FunctionsWorkerReference.FromWorkload("node");

        public override Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
        {
            PrepareCalled = true;
            ObservedContext = context;
            return Task.CompletedTask;
        }
    }

    private interface IFakePreparationOptions
    {
        public bool NoSync { get; }
    }

    private sealed record FakePreparationOptions(bool NoSync) : IFakePreparationOptions;

    private sealed class ReportingProject(string directory) : FakeProject(directory)
    {
        public override Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
        {
            context.Reporter.ReportStatus("running npm install");
            context.Reporter.WriteLog("npm install output", FunctionsReportSeverity.Warning);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRenderer : IStartInitializationRenderer
    {
        public List<StartInitializationEvent> Events { get; } = [];

        public Task OnEventAsync(StartInitializationEvent initializationEvent, CancellationToken cancellationToken)
        {
            Events.Add(initializationEvent);
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmAsync(string prompt, bool defaultValue, CancellationToken cancellationToken)
            => Task.FromResult(defaultValue);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
