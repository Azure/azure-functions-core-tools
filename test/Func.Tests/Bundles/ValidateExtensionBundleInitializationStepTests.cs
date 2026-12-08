// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Commands.Start.Initialization.Rendering;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.IO;
using Azure.Functions.Cli.Workers;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Bundles.Tests;

public class ValidateExtensionBundleInitializationStepTests : IDisposable
{
    private const string DownloadPathEnvVar = "AzureFunctionsJobHost__extensionBundle__downloadPath";
    private const string EnsureLatestEnvVar = "AzureFunctionsJobHost__extensionBundle__ensureLatest";

    private readonly string _projectDir;

    public ValidateExtensionBundleInitializationStepTests()
    {
        _projectDir = Path.Combine(Path.GetTempPath(), "bundle-step-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_projectDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_projectDir))
        {
            Directory.Delete(_projectDir, recursive: true);
        }
    }

    [Fact]
    public async Task NoHostJson_SkipsResolution()
    {
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        StartInitializationStepResult result = await step.ExecuteAsync(context, CancellationToken.None);

        result.Message.Should().Be("No extension bundle declared");
        context.State.BundleEnvVarsForHost.Should().BeEmpty();
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task HostJsonWithoutBundle_SkipsResolution()
    {
        WriteHostJson(new { version = "2.0" });
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        StartInitializationStepResult result = await step.ExecuteAsync(context, CancellationToken.None);

        result.Message.Should().Be("No extension bundle declared");
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ResolverReportsWorkloadMissing_ThrowsWithHint()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } });
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ExtensionBundleResolution resolution = new ExtensionBundleResolution.WorkloadMissing("MISSING-HINT");
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(resolution);

        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        GracefulException ex = (await FluentActions.Awaiting(() => step.ExecuteAsync(context, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Be("MISSING-HINT");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task BundleDeclared_ResolverResolves_PopulatesEnvVars()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } });

        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ExtensionBundleResolution resolution = new ExtensionBundleResolution.Resolved(
            "Microsoft.Azure.Functions.ExtensionBundle",
            "4.35.0",
            "/install/4.35.0/tools/any",
            RuntimeWarning: null);
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(resolution);

        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        StartInitializationStepResult result = await step.ExecuteAsync(context, CancellationToken.None);

        result.Message.Should().Be("Bundle Microsoft.Azure.Functions.ExtensionBundle 4.35.0");
        context.State.BundleDownloadPath.Should().Be("/install/4.35.0/tools/any");
        context.State.BundleEnvVarsForHost[DownloadPathEnvVar].Should().Be("/install/4.35.0/tools/any");
        context.State.BundleEnvVarsForHost[EnsureLatestEnvVar].Should().Be("false");
    }

    [Fact]
    public async Task BundleDeclared_ProfileRangeIsForwardedToResolver()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } });
        ResolvedProfile profile = CreateProfileWithBundleRange("[3.0.0, 5.0.0)");
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ExtensionBundleResolution resolution = new ExtensionBundleResolution.Resolved(
            "Microsoft.Azure.Functions.ExtensionBundle",
            "4.35.0",
            "/install/4.35.0/tools/any",
            RuntimeWarning: null);
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(resolution);
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext(profile: profile);

        await step.ExecuteAsync(context, CancellationToken.None);

        await resolver.Received(1).ResolveAsync(
            Arg.Is<ExtensionBundleProjectContext>(bundleContext =>
                bundleContext.ProfileName == "flex"
                && bundleContext.ProfileBundleVersionRange == "[3.0.0, 5.0.0)"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BundleDeclared_ResolverFails_ThrowsWithResolverHint()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } });

        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ExtensionBundleResolution resolution = new ExtensionBundleResolution.NoCompatibleInstall(
            "[4.*, 5.0.0)",
            [],
            "RESOLVER-HINT");
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(resolution);

        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        GracefulException ex = (await FluentActions.Awaiting(() => step.ExecuteAsync(context, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Be("RESOLVER-HINT");
        ex.IsUserError.Should().BeTrue();
    }

    [Fact]
    public async Task BundleDeclared_ResolverReturnsNotResolved_ThrowsUserError()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } });

        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(new ExtensionBundleResolution.NotResolved("CUSTOM-RESOLVER-MESSAGE"));

        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        GracefulException ex = (await FluentActions.Awaiting(() => step.ExecuteAsync(context, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Be("CUSTOM-RESOLVER-MESSAGE");
        ex.IsUserError.Should().BeTrue();
        context.State.BundleEnvVarsForHost.Should().BeEmpty();
    }

    [Fact]
    public async Task BundleDeclared_UsesResolvedProjectDirectoryForHostJson()
    {
        string optionsDirectory = Path.Combine(_projectDir, "options");
        string projectDirectory = Path.Combine(_projectDir, "project");
        Directory.CreateDirectory(optionsDirectory);
        Directory.CreateDirectory(projectDirectory);
        WriteHostJson(
            new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle", version = "[4.*, 5.0.0)" } },
            projectDirectory);

        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ExtensionBundleResolution resolution = new ExtensionBundleResolution.Resolved(
            "Microsoft.Azure.Functions.ExtensionBundle",
            "4.35.0",
            "/install/4.35.0/tools/any",
            RuntimeWarning: null);
        resolver.ResolveAsync(Arg.Any<ExtensionBundleProjectContext>(), Arg.Any<CancellationToken>())
            .Returns(resolution);
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext(projectDirectory: projectDirectory, optionsDirectory: optionsDirectory);

        await step.ExecuteAsync(context, CancellationToken.None);

        await resolver.Received(1).ResolveAsync(
            Arg.Is<ExtensionBundleProjectContext>(bundleContext =>
                bundleContext.BundleId == "Microsoft.Azure.Functions.ExtensionBundle"
                && bundleContext.HostJsonVersionRange == "[4.*, 5.0.0)"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MalformedHostJson_ThrowsGracefulException()
    {
        File.WriteAllText(Path.Combine(_projectDir, "host.json"), "{ invalid");
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        GracefulException ex = (await FluentActions.Awaiting(() => step.ExecuteAsync(context, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("host.json is not valid JSON");
        ex.Message.Should().Contain("Run 'func run' again after correcting the issue.");
        ex.Message.Should().NotContain("func start");
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task IncompleteBundleSection_ThrowsGracefulException()
    {
        WriteHostJson(new { extensionBundle = new { id = "Microsoft.Azure.Functions.ExtensionBundle" } });
        IExtensionBundleResolver resolver = Substitute.For<IExtensionBundleResolver>();
        ValidateExtensionBundleInitializationStep step = NewStep(resolver);
        StartInitializationStepContext context = NewContext();

        GracefulException ex = (await FluentActions.Awaiting(() => step.ExecuteAsync(context, CancellationToken.None)).Should().ThrowAsync<GracefulException>()).Which;

        ex.IsUserError.Should().BeTrue();
        ex.Message.Should().Contain("host.json extensionBundle must include");
        ex.Message.Should().Contain("Run 'func run' again after correcting the issue.");
        ex.Message.Should().NotContain("func start");
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("{ invalid", "host.json is not valid JSON")]
    [InlineData("[]", "host.json root must be a JSON object")]
    [InlineData("{\"extensionBundle\": {\"id\": \"example\"}}", "host.json extensionBundle must include")]
    public async Task HostJsonReader_InvalidConfiguration_ReportsRepairWithoutCommandSpecificRetry(string content, string expectedError)
    {
        File.WriteAllText(Path.Combine(_projectDir, "host.json"), content);
        HostJsonBundleSectionReader reader = new();

        ExtensionBundleConfigurationException ex = (await FluentActions.Awaiting(
            () => reader.ReadAsync(new SystemFileSystem().GetDirectory(_projectDir), CancellationToken.None))
            .Should().ThrowAsync<ExtensionBundleConfigurationException>()).Which;

        ex.Message.Should().Contain(expectedError);
        ex.Message.Should().EndWith("Fix host.json.");
        ex.Message.Should().NotContain("func run");
        ex.Message.Should().NotContain("func start");
    }

    [Fact]
    public async Task HostJsonReader_UsesEachProjectDirectoryFileSystem()
    {
        InMemoryFileSystem firstFileSystem = new();
        InMemoryFileSystem secondFileSystem = new();
        string hostJsonPath = Path.Combine(_projectDir, "host.json");
        firstFileSystem.AddFile(hostJsonPath, """{"extensionBundle":{"id":"first","version":"[1.0, 2.0)"}}""");
        secondFileSystem.AddFile(hostJsonPath, """{"extensionBundle":{"id":"second","version":"[2.0, 3.0)"}}""");
        HostJsonBundleSectionReader reader = new();

        HostJsonBundleSection? first = await reader.ReadAsync(
            firstFileSystem.GetDirectory(_projectDir), TestContext.Current.CancellationToken);
        HostJsonBundleSection? second = await reader.ReadAsync(
            secondFileSystem.GetDirectory(_projectDir), TestContext.Current.CancellationToken);

        first.Should().Be(new HostJsonBundleSection("first", "[1.0, 2.0)"));
        second.Should().Be(new HostJsonBundleSection("second", "[2.0, 3.0)"));
    }

    private static ValidateExtensionBundleInitializationStep NewStep(IExtensionBundleResolver resolver)
    {
        var bundleSectionReader = new HostJsonBundleSectionReader();
        return new ValidateExtensionBundleInitializationStep(
            resolver,
            bundleSectionReader,
            NullLogger<ValidateExtensionBundleInitializationStep>.Instance);
    }

    private StartInitializationStepContext NewContext(
        ResolvedProfile? profile = null,
        string? projectDirectory = null,
        string? optionsDirectory = null)
    {
        string resolvedProjectDirectory = projectDirectory ?? _projectDir;
        string resolvedOptionsDirectory = optionsDirectory ?? resolvedProjectDirectory;
        var options = new StartCommandOptions(
            CommandDirectory.FromExplicitPath(resolvedOptionsDirectory, new Azure.Functions.Cli.IO.SystemFileSystem()),
            Port: null, Cors: [], CorsCredentials: false, Functions: [],
            NoBuild: false, EnableAuth: false, RequestedProfileName: null, RequestedHostVersion: null,
            Offline: false, OutputMode: OutputMode.Plain, NoTui: true, LogFilePath: null,
            DemoMode: false, DemoFunctionCount: 0, DemoSpeedMultiplier: 1.0, DemoAutoExit: true);

        var init = new StartInitializationContext(options, "5.0.0-test", IsInteractive: false, CanPrompt: false);
        var state = new StartInitializationState
        {
            Project = new BundleSupportingTestProject(resolvedProjectDirectory),
            Worker = new TestFunctionsWorker(new FunctionsWorkerId("node"), "node", "worker.config.json", "1.0.0"),
            ResolvedProfile = profile,
            ProfileName = profile?.Name ?? "none",
        };
        IStartInitializationRenderer renderer = Substitute.For<IStartInitializationRenderer>();
        IStartInitializationStep stepStub = Substitute.For<IStartInitializationStep>();
        stepStub.Id.Returns("test");
        var stepContext = new StartInitializationStepContext(init, state, stepStub, renderer, TimeProvider.System);
        return stepContext;
    }

    private static ResolvedProfile CreateProfileWithBundleRange(string bundleRange)
    {
        var source = new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "bundled");
        Dictionary<string, VersionRange> workerVersionRanges = [with(StringComparer.OrdinalIgnoreCase)];

        return new ResolvedProfile(
            "flex",
            source,
            Sku: "flex",
            ProfileStatus.Stable,
            DeprecationUrl: null,
            HostVersionRange: VersionRange.Parse("[1.8.1, 4.1048.200)"),
            WorkerVersionRanges: workerVersionRanges,
            ExtensionBundleVersionRange: VersionRange.Parse(bundleRange),
            SupportedRuntimes: ["node"],
            Notes: null);
    }

    private void WriteHostJson(object payload, string? directory = null)
    {
        string path = Path.Combine(directory ?? _projectDir, "host.json");
        var options = new JsonSerializerOptions { WriteIndented = true };
        string json = JsonSerializer.Serialize(payload, options);

        File.WriteAllText(path, json);
    }

    private sealed class BundleSupportingTestProject(string directory) : FunctionsProject
    {
        public override Azure.Functions.Cli.IO.IDirectory WorkingDirectory { get; }
            = new Azure.Functions.Cli.IO.SystemFileSystem().GetDirectory(directory);

        public override IProjectStack Stack { get; } = new Azure.Functions.Cli.Tests.TestProjectStack("node", "Node.js");

        public override bool SupportsExtensionBundles => true;

        public override FunctionsWorkerReference WorkerReference { get; } = FunctionsWorkerReference.FromWorkload("node");
    }

    private sealed record TestFunctionsWorker(
        FunctionsWorkerId Id,
        string WorkerRuntime,
        string WorkerConfigPath,
        string Version) : IFunctionsWorker;
}
