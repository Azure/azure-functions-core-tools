// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Commands.Setup;

public sealed class SetupRunnerTests : IDisposable
{
    private static readonly string _hostPackageId = HostWorkloadPackage.PackageId;
    private static readonly string _dotNetStackPackageId = "Azure.Functions.Cli.Workloads.DotNet";

    private readonly string _tempDir;
    private readonly TestInteractionService _interaction = new();
    private readonly IWorkloadStore _store = Substitute.For<IWorkloadStore>();
    private readonly IWorkloadInstaller _installer = Substitute.For<IWorkloadInstaller>();
    private readonly IProfileCatalog _profileCatalog = Substitute.For<IProfileCatalog>();
    private readonly IHostJsonBundleSectionReader _bundleReader = Substitute.For<IHostJsonBundleSectionReader>();

    public SetupRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-setup-runner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns((HostJsonBundleSection?)null);
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                requiredStack: Arg.Any<WorkloadStackRequirement?>(),
                cancellationToken: Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                string packageId = (string)callInfo[0]!;
                var version = (NuGetVersion)callInfo[1]!;
                return new WorkloadInstallResult(Entry(packageId, version.ToNormalizedString()), AlreadyInstalled: false);
            });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_DefaultsToRuntime_InstallsHostAndBundle()
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.1.0"),
            Arg.Any<string?>(),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.10.0"),
            Arg.Any<string?>(),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("dotnet-isolated")]
    public async Task RunAsync_ConfiguredDotnetRuntime_InstallsHostAndStackAndSkipsWorkerAndBundle(string configuredRuntime)
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(_dotNetStackPackageId, "1.0.0");
        SetupRunner runner = configuredRuntime == "dotnet" ? CreateRunner(catalog, projectStack: configuredRuntime) : CreateRunner(catalog, workerRuntime: configuredRuntime);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);

        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.1.0"),
            Arg.Any<string?>(),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _dotNetStackPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "1.0.0"),
            Arg.Any<string?>(),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: new WorkloadStackRequirement("dotnet", "win-x64"),
            cancellationToken: Arg.Any<CancellationToken>());

        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.Contains(".Workers.", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.Contains("ExtensionBundles", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_ConfiguredNativeRuntime_UsesGoProfileWorkerConstraint(bool check)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([Entry(WorkerPackage("go"), "2.0.0", kind: WorkloadKind.Content)]);
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest("Azure.Functions.Cli.Workloads.Go", "1.0.0")
            .WithLatest(WorkerPackage("go"), "1.5.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(
            catalog,
            workerRuntime: "native",
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("go-profile", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["go"],
                        Workers = new() { ["go"] = new ProfileWorkerConstraint { Version = "[1.0.0, 2.0.0)" } },
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(Options(profiles: ["go-profile"], check: check), CancellationToken.None);

        result.ExitCode.Should().Be(check ? 1 : 0);
        catalog.RangeResolutions.Where(resolution => resolution.PackageId == WorkerPackage("go")).Should().ContainSingle()
            .Which.Should().Be((WorkerPackage("go"), VersionRange.Parse("[1.0.0, 2.0.0)")));
        string expectedMessage = check ? "go worker 1.5.0 is not installed." : "Installed go worker 1.5.0.";
        _interaction.Lines.Should().Contain(line => line.Contains(expectedMessage, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("native", false)]
    [InlineData(" NaTiVe ", false)]
    [InlineData("go", false)]
    [InlineData("native", true)]
    public async Task RunAsync_GoProject_InstallsGoStackAndWorker(string configuredRuntime, bool explicitGoFeature)
    {
        const string goStack = "Azure.Functions.Cli.Workloads.Go";
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(goStack, "1.0.0")
            .WithLatest(WorkerPackage("go"), "1.0.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = configuredRuntime == "go" ? CreateRunner(catalog, projectStack: configuredRuntime) : CreateRunner(catalog, workerRuntime: configuredRuntime);

        SetupRunResult result = await runner.RunAsync(
            Options(features: explicitGoFeature ? ["go"] : [], outputMode: SetupOutputMode.Json),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _installer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IWorkloadInstaller.InstallFromCatalogAsync))
            .Select(call => (string)call.GetArguments()[0]!)
            .Should().BeEquivalentTo(
                _hostPackageId.ToLowerInvariant(),
                goStack.ToLowerInvariant(),
                WorkerPackage("go").ToLowerInvariant(),
                IInstalledBundleWorkloads.BundleWorkloadPackageId.ToLowerInvariant());
        using var started = JsonDocument.Parse(_interaction.Lines[0]);
        started.RootElement.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()).Should().Equal("go");
        started.RootElement.GetProperty("worker_runtimes").EnumerateArray().Select(runtime => runtime.GetString()).Should().Equal("go");
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task RunAsync_ConfiguredNativeRuntime_CheckRequiresGoStackAndWorker(
        bool stackInstalled,
        bool workerInstalled,
        bool json)
    {
        const string goStack = "Azure.Functions.Cli.Workloads.Go";
        List<WorkloadEntry> installed =
        [
            Entry(_hostPackageId, "4.1.0", kind: WorkloadKind.Content),
            Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0", kind: WorkloadKind.Content),
        ];
        if (stackInstalled)
        {
            installed.Add(Entry(goStack, "1.0.0"));
        }

        if (workerInstalled)
        {
            installed.Add(Entry(WorkerPackage("go"), "1.0.0", kind: WorkloadKind.Content));
        }

        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(installed);
        SetupRunner runner = CreateRunner(
            Catalog()
                .WithLatest(_hostPackageId, "4.1.0")
                .WithLatest(goStack, "1.0.0")
                .WithLatest(WorkerPackage("go"), "1.0.0")
                .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0"),
            workerRuntime: "native");

        SetupRunResult result = await runner.RunAsync(
            Options(check: true, outputMode: json ? SetupOutputMode.Json : SetupOutputMode.Plain),
            CancellationToken.None);

        result.ExitCode.Should().Be(stackInstalled && workerInstalled ? 0 : 1);
        if (!stackInstalled)
        {
            _interaction.Lines.Should().Contain(line => line.Contains("Go stack 1.0.0 is not installed.", StringComparison.Ordinal));
        }

        if (!workerInstalled)
        {
            _interaction.Lines.Should().Contain(line => line.Contains("go worker 1.0.0 is not installed.", StringComparison.Ordinal));
        }

        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            allowUntrusted: Arg.Any<bool>(),
            requiredStack: Arg.Any<WorkloadStackRequirement?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_ConfiguredNativeRuntime_UnsupportedProfileReportsGo(bool check)
    {
        SetupRunner runner = CreateRunner(
            Catalog()
                .WithLatest(_hostPackageId, "4.1.0")
                .WithLatest("Azure.Functions.Cli.Workloads.Go", "1.0.0")
                .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0"),
            workerRuntime: "native",
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("no-go", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["python"],
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(Options(profiles: ["no-go"], check: check), CancellationToken.None);

        result.ExitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(line => line.Contains("does not support runtime 'go'", StringComparison.Ordinal));
        _interaction.Lines.Should().NotContain(line => line.Contains("native", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RunAsync_DotnetFeature_InstallsDotnetStackAndSkipsWorkerAndBundle()
    {
        const string source = "http://localhost:5555/v3/index.json";
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(_dotNetStackPackageId, "1.0.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(
            Options(features: ["dotnet"], source: source, includePrerelease: true),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _dotNetStackPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "1.0.0"),
            Arg.Is<string?>(actual => actual == source),
            Arg.Is(true),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: new WorkloadStackRequirement("dotnet", "win-x64"),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.Contains(".Workers.", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.Contains("ExtensionBundles", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_DotnetFeature_AllowsProfileWithDotnetIsolatedRuntime()
    {
        SetupRunner runner = CreateRunner(
            Catalog()
                .WithLatest(_hostPackageId, "4.1.0")
                .WithLatest(_dotNetStackPackageId, "1.0.0"),
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("flex", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["dotnet-isolated"],
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(Options(features: ["dotnet"], profiles: ["flex"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _interaction.Lines.Should().NotContain(line => line.Contains("does not support runtime", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("DOTNET")]
    public async Task RunAsync_JsonOutput_DotnetRuntimeUsesDotnetFeatureName(string requestedFeature)
    {
        SetupRunner runner = CreateRunner(
            Catalog()
                .WithLatest(_hostPackageId, "4.1.0")
                .WithLatest(_dotNetStackPackageId, "1.0.0"));

        SetupRunResult result = await runner.RunAsync(
            Options(features: [requestedFeature], outputMode: SetupOutputMode.Json),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        using var started = JsonDocument.Parse(_interaction.Lines[0]);
        JsonElement root = started.RootElement;
        string[] features = [.. root.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()!)];
        string[] workerRuntimes = [.. root.GetProperty("worker_runtimes").EnumerateArray().Select(runtime => runtime.GetString()!)];

        features.Should().Equal(["dotnet"]);
        workerRuntimes.Should().BeEmpty();
        _interaction.Lines.Should().NotContain(line => line.Contains("dotnet-isolated", StringComparison.OrdinalIgnoreCase));
        string stackLine = _interaction.Lines.Should().ContainSingle(line => line.Contains("\"type\":\"dependency.detected\"", StringComparison.OrdinalIgnoreCase)
                && line.Contains("\"dependency_type\":\"stack\"", StringComparison.OrdinalIgnoreCase)).Which;
        using var stackEvent = JsonDocument.Parse(stackLine);
        JsonElement stackRoot = stackEvent.RootElement;

        stackRoot.GetProperty("name").GetString().Should().Be("dotnet");
        stackRoot.GetProperty("package_id").GetString().Should().BeEquivalentTo(_dotNetStackPackageId);
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("DotNet")]
    public async Task RunAsync_DotnetRuntimeUnsupportedProfile_ReportsDotnetFeatureName(string requestedFeature)
    {
        SetupRunner runner = CreateRunner(
            Catalog().WithLatest(_hostPackageId, "4.1.0").WithLatest(_dotNetStackPackageId, "1.0.0"),
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("flex", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["python"],
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(Options(features: [requestedFeature], profiles: ["flex"]), CancellationToken.None);

        result.ExitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(line => line.Contains("does not support runtime 'dotnet'", StringComparison.OrdinalIgnoreCase));
        _interaction.Lines.Should().NotContain(line => line.Contains("dotnet-isolated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RunAsync_JsonOutput_DotnetUnsupportedProfileReportsRuntimeDiagnostic()
    {
        SetupRunner runner = CreateRunner(
            Catalog().WithLatest(_hostPackageId, "4.1.0").WithLatest(_dotNetStackPackageId, "1.0.0"),
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("flex", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["python"],
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(
            Options(features: ["dotnet"], profiles: ["flex"], outputMode: SetupOutputMode.Json),
            CancellationToken.None);

        result.ExitCode.Should().Be(1);
        string failureLine = _interaction.Lines.Should().ContainSingle(line => line.Contains("\"status\":\"failed\"", StringComparison.OrdinalIgnoreCase)).Which;
        using var failure = JsonDocument.Parse(failureLine);
        JsonElement root = failure.RootElement;

        root.GetProperty("dependency_type").GetString().Should().Be("runtime");
        root.GetProperty("name").GetString().Should().Be("dotnet");
        root.TryGetProperty("package_id", out _).Should().BeFalse();
        failureLine.Should().NotContainEquivalentOf("dotnet-isolated");
    }

    [Fact]
    public async Task RunAsync_Source_PassesSourceToCatalogAndInstaller()
    {
        const string source = "https://example.test/custom/index.json";
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["host"], source: source), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        catalog.SearchSources.Should().BeEmpty();
        catalog.ResolveSources.Should().NotBeEmpty();
        catalog.ResolveSources.Should().AllSatisfy(actual => actual.Should().Be(source));
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.1.0"),
            Arg.Is<string?>(actual => actual == source),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_HostFeature_UsesRidPackageIdWithoutAliasSearch()
    {
        FakeCatalog catalog = Catalog()
            .WithAlias("host", "rogue.host.package", "9.9.9")
            .WithLatest(_hostPackageId, "4.1.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["host"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        catalog.SearchSources.Should().BeEmpty();
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.1.0"),
            Arg.Any<string?>(),
            Arg.Is(false),
            Arg.Is(true),
            Arg.Is(false),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_IfNeeded_SkipsCatalogWhenCompatibleVersionInstalled()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([Entry(_hostPackageId, "4.0.0", aliases: ["host"], kind: WorkloadKind.Content)]);
        FakeCatalog catalog = Catalog();
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["host"], installPolicy: SetupInstallPolicy.IfNeeded), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        catalog.ResolveLatestCallCount.Should().Be(0);
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_IfNeeded_RecognizesInstalledRidPointerWorkload()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([LogicalEntry(_hostPackageId, "4.0.0", "win-x64")]);
        FakeCatalog catalog = Catalog();
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(
            Options(features: ["host"], installPolicy: SetupInstallPolicy.IfNeeded),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        catalog.ResolveLatestCallCount.Should().Be(0);
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_Check_RecognizesExactRidPointerWorkloadVersion()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([LogicalEntry(_hostPackageId, "4.0.0", "win-x64")]);
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.0.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(
            Options(features: ["host"], check: true),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _interaction.Lines.Should().NotContain(line => line.Contains("not installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_LatestCompatibleCheck_FailsWhenLatestCompatibleIsMissing()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([Entry(_hostPackageId, "4.0.0", aliases: ["host"], kind: WorkloadKind.Content)]);
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["host"], check: true), CancellationToken.None);

        result.ExitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(line => line.Contains("4.1.0") && line.Contains("not installed"));
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_JsonOutput_WritesNdjsonEvents()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([Entry(_hostPackageId, "4.0.0", aliases: ["host"], kind: WorkloadKind.Content)]);
        SetupRunner runner = CreateRunner(Catalog());

        SetupRunResult result = await runner.RunAsync(
            Options(
                features: ["host"],
                installPolicy: SetupInstallPolicy.IfNeeded,
                check: true,
                outputMode: SetupOutputMode.Json),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        string[] eventTypes = [.. _interaction.Lines
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("type").GetString()!)
        ];

        eventTypes.Should().Equal(["setup.started", "profile.started", "dependency.detected", "dependency.result", "profile.completed", "setup.completed"]);
    }

    [Fact]
    public async Task RunAsync_ProfileUnsupportedWorker_Fails()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([
                Entry(_hostPackageId, "4.0.0", aliases: ["host"], kind: WorkloadKind.Content),
                Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.0.0", kind: WorkloadKind.Content),
            ]);
        SetupRunner runner = CreateRunner(
            Catalog().WithLatest("Azure.Functions.Cli.Workloads.Node", "1.0.0"),
            profileCatalog: new ProfileCatalog([
                new FakeProfileSource(new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"), [
                    new("flex", new ProfileDefinition
                    {
                        Host = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        ExtensionBundle = new ProfileVersionConstraint { Version = "[4.0.0, 5.0.0)" },
                        SupportedRuntimes = ["python"],
                    }),
                ]),
            ], NullLogger<ProfileCatalog>.Instance));

        SetupRunResult result = await runner.RunAsync(
            Options(
                features: ["node"],
                profiles: ["flex"],
                installPolicy: SetupInstallPolicy.IfNeeded,
                check: true),
            CancellationToken.None);

        result.ExitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(line => line.Contains("does not support runtime 'node'"));
    }

    [Fact]
    public async Task RunAsync_FeatureForRuntime_InstallsStackWorkload()
    {
        string workerPackageId = WorkerPackage("node");
        const string nodeStack = "Azure.Functions.Cli.Workloads.Node";
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0")
            .WithLatest(workerPackageId, "1.0.0")
            .WithLatest(nodeStack, "1.0.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["node"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, nodeStack, StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: new WorkloadStackRequirement("node", "win-x64"),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_StableProject_IgnoresPrereleaseBundle_EvenWithIncludePrerelease()
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0", "4.20.0-preview.1");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(includePrerelease: true), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.10.0"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Any<string>(),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.20.0-preview.1"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, "4.39.1-ci.26610.1")]
    [InlineData(false, null)]
    public async Task RunAsync_StableProject_NightlyBundleBuild_RequiresIncludePrerelease(bool includePrerelease, string? expectedVersion)
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.39.1-ci.26610.0", "4.39.1-ci.26610.1", "4.50.0-preview.1.ci.26610.1");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(includePrerelease: includePrerelease), CancellationToken.None);

        if (expectedVersion is null)
        {
            result.ExitCode.Should().NotBe(0);
            await _installer.DidNotReceive().InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
                Arg.Any<NuGetVersion?>(),
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(),
                cancellationToken: Arg.Any<CancellationToken>());
            return;
        }

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == expectedVersion),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_HostJsonPreviewBundle_InstallsPreviewBundle()
    {
        const string nodeStack = "Azure.Functions.Cli.Workloads.Node";
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new HostJsonBundleSection(BundleHelpers.PreviewBundleId, "[4.0.0, 5.0.0)"));
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0", "4.11.0-preview.1")
            .WithLatest(WorkerPackage("node"), "1.0.0")
            .WithLatest(nodeStack, "1.0.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["node"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.11.0-preview.1"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_NewestHostNeedsNewerCli_InstallsNewestCompatibleVersionWithWarning()
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        var newestFailure = new IncompatibleWorkloadException(_hostPackageId, "4.1.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        _installer.InstallOlderCompatibleAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure, Arg.Any<string?>(), Arg.Any<bool?>(), false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(Entry(_hostPackageId, "4.0.0"), AlreadyInstalled: false, SkippedIncompatibleVersion: $"Installed {_hostPackageId} 4.0.0. The latest version of the {_hostPackageId} workload (4.1.0) requires a newer version of the Azure Functions CLI."));
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallOlderCompatibleAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Is<NuGetVersion>(v => v.ToNormalizedString() == "4.1.0"), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure,
            Arg.Any<string?>(), Arg.Any<bool?>(), false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>());
        _interaction.Lines.Should().Contain(line => line.Contains($"Installed {_hostPackageId} 4.0.0. The latest version of the {_hostPackageId} workload (4.1.0) requires", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_NoCompatibleHostCandidate_ReportsRequirementAndFails()
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        var newestFailure = new IncompatibleWorkloadException(_hostPackageId, "4.1.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        _installer.InstallOlderCompatibleAsync(Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), NuGetVersion.Parse("4.1.0"), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure, Arg.Any<string?>(), Arg.Any<bool?>(), false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        await _installer.Received(1).InstallOlderCompatibleAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), NuGetVersion.Parse("4.1.0"), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure,
            Arg.Any<string?>(), Arg.Any<bool?>(), false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>());
        _interaction.Lines.Should().Contain(line => line.Contains(newestFailure.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_Check_HostVersionStartupSkipped_IsNotSatisfied(bool ifNeeded)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([Entry(_hostPackageId, "4.1.0", aliases: ["host"], kind: WorkloadKind.Content)]);
        var skipped = new IncompatibleWorkloads([new IncompatibleWorkload(_hostPackageId.ToLowerInvariant(), "4.1.0", WorkloadCompatibilityMessages.NeedsNewerCliReason)]);

        SetupRunResult result = await CreateRunner(Catalog().WithLatest(_hostPackageId, "4.1.0"), incompatible: skipped)
            .RunAsync(Options(features: ["host"], installPolicy: ifNeeded ? SetupInstallPolicy.IfNeeded : SetupInstallPolicy.LatestCompatible, check: true), TestContext.Current.CancellationToken);

        result.ExitCode.Should().NotBe(0, "startup skipped the only installed host");
        _interaction.AllOutput.Should().Contain("4.1.0 is installed but not used: requires a newer version of the Azure Functions CLI.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_HostVersionStartupSkipped_InstallsACompatibleVersion(bool ifNeeded)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([Entry(_hostPackageId, "4.1.0", aliases: ["host"], kind: WorkloadKind.Content)]);
        var skipped = new IncompatibleWorkloads([new IncompatibleWorkload(_hostPackageId.ToLowerInvariant(), "4.1.0", WorkloadCompatibilityMessages.NeedsNewerCliReason)]);

        // The installer checks the installed copy before reusing it, so the newest version fails the same way it did at startup.
        var newestFailure = new IncompatibleWorkloadException(_hostPackageId, "4.1.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        _installer.InstallOlderCompatibleAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure, Arg.Any<string?>(), Arg.Any<bool?>(), false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(Entry(_hostPackageId, "4.0.0"), AlreadyInstalled: false, SkippedIncompatibleVersion: $"Installed {_hostPackageId} 4.0.0."));

        SetupRunResult result = await CreateRunner(Catalog().WithLatest(_hostPackageId, "4.1.0"), incompatible: skipped)
            .RunAsync(Options(features: ["host"], installPolicy: ifNeeded ? SetupInstallPolicy.IfNeeded : SetupInstallPolicy.LatestCompatible), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallOlderCompatibleAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Is<NuGetVersion>(v => v.ToNormalizedString() == "4.1.0"), Arg.Any<Func<NuGetVersion, bool>>(), newestFailure,
            Arg.Any<string?>(), Arg.Any<bool?>(), false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>());
        _interaction.AllOutput.Should().Contain($"Installed {_hostPackageId} 4.0.0.");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RunAsync_Check_HostInstalledOnlyForAnotherRuntimeIdentifier_IsNotSatisfied(bool ifNeeded, bool catalogHasHost)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([LogicalEntry(_hostPackageId, "4.1.0", "win-arm64")]);
        FakeCatalog catalog = catalogHasHost ? Catalog().WithLatest(_hostPackageId, "4.1.0") : Catalog();

        SetupRunResult result = await CreateRunner(catalog)
            .RunAsync(Options(features: ["host"], installPolicy: ifNeeded ? SetupInstallPolicy.IfNeeded : SetupInstallPolicy.LatestCompatible, check: true), TestContext.Current.CancellationToken);

        result.ExitCode.Should().NotBe(0, "startup never loads a host built for win-arm64 on win-x64");
        _interaction.AllOutput.Should().NotContain("already installed").And.NotContain("satisfied by installed version");
    }

    [Fact]
    public async Task RunAsync_IfNeeded_HostInstalledOnlyForAnotherRuntimeIdentifier_InstallsTheCurrentRuntimeIdentifierHost()
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([LogicalEntry(_hostPackageId, "4.1.0", "win-arm64")]);
        _installer.InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(LogicalEntry(_hostPackageId, "4.1.0", "win-x64"), AlreadyInstalled: false));

        SetupRunResult result = await CreateRunner(Catalog().WithLatest(_hostPackageId, "4.1.0"))
            .RunAsync(Options(features: ["host"], installPolicy: SetupInstallPolicy.IfNeeded), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, _hostPackageId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnsureDependency_Check_InstalledPrereleaseOfAPinnedHostVersion_SatisfiesIfNeededOnlyWithPrerelease(bool includePrerelease)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([LogicalEntry(_hostPackageId, "4.1055.100-preview.2", "win-x64")]);
        var installer = new SetupDependencyInstaller(_interaction, _store, Catalog(), _installer, SetupTestInventory.RuntimeIdentifiers());
        var dependency = new SetupDependency(SetupDependencyKind.Host, "host", "Functions host", _hostPackageId, VersionRange.Parse("[4.1055.100]"), "[4.1055.100]", ResolvedPackageId: null);

        SetupDependencyResult result = await installer.EnsureDependencyAsync(
            Options(installPolicy: SetupInstallPolicy.IfNeeded, includePrerelease: includePrerelease, check: true, outputMode: SetupOutputMode.Json), dependency, TestContext.Current.CancellationToken);

        if (includePrerelease)
        {
            result.Status.Should().Be(SetupDependencyStatus.Satisfied, "the first resolution accepts a prerelease of the pinned version, so the installed one counts too");
            result.Version.Should().Be("4.1055.100-preview.2");
        }
        else
        {
            result.Status.Should().Be(SetupDependencyStatus.Failed, "prerelease builds don't count unless --prerelease is set");
        }
    }

    [Fact]
    public async Task EnsureDependency_NewestPrereleaseInAPinnedRangeNeedsNewerCli_FallbackAcceptsAnOlderPrereleaseOfThePinnedVersion()
    {
        const string workerPackageId = "Azure.Functions.Cli.Workloads.Workers.node";
        var range = VersionRange.Parse("[3.16.0]");
        IWorkloadCatalog catalog = Substitute.For<IWorkloadCatalog>();
        catalog.ResolveLatestVersionInRangeAsync(workerPackageId, range, true, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new ResolvedPackage(workerPackageId, NuGetVersion.Parse("3.16.0-preview.2"), new PackageSource("https://example.test/v3/index.json")));
        var newestFailure = new IncompatibleWorkloadException(workerPackageId, "3.16.0-preview.2", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        Func<NuGetVersion, bool>? isCandidate = null;
        _installer.InstallOlderCompatibleAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Do<Func<NuGetVersion, bool>>(f => isCandidate = f), newestFailure, Arg.Any<string?>(), true, false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(Entry(workerPackageId, "3.16.0-preview.1"), AlreadyInstalled: false));
        var installer = new SetupDependencyInstaller(_interaction, _store, catalog, _installer, SetupTestInventory.RuntimeIdentifiers());
        var dependency = new SetupDependency(SetupDependencyKind.Worker, "node", "Node.js worker", workerPackageId, range, "[3.16.0]", ResolvedPackageId: null);

        SetupDependencyResult result = await installer.EnsureDependencyAsync(Options(includePrerelease: true, outputMode: SetupOutputMode.Json), dependency, TestContext.Current.CancellationToken);

        result.Version.Should().Be("3.16.0-preview.1");
        isCandidate.Should().NotBeNull();
        isCandidate!(NuGetVersion.Parse("3.16.0-preview.1")).Should().BeTrue("the first resolution accepted a prerelease of the pinned version");
        isCandidate(NuGetVersion.Parse("3.15.0")).Should().BeFalse("the fallback stays inside the range");
    }

    [Fact]
    public async Task RunAsync_NewestBundleNeedsNewerCli_FallbackOnlyConsidersVersionsInHostJsonRange()
    {
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new HostJsonBundleSection(BundleHelpers.StableBundleId, "[4.5.0, 5.0.0)"));
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        string bundleId = IInstalledBundleWorkloads.BundleWorkloadPackageId;
        var newestFailure = new IncompatibleWorkloadException(bundleId, "4.10.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(
                Arg.Is<string>(id => string.Equals(id, bundleId, StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        Func<NuGetVersion, bool>? isCandidate = null;
        _installer.InstallOlderCompatibleAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Do<Func<NuGetVersion, bool>>(f => isCandidate = f), newestFailure, Arg.Any<string?>(), Arg.Any<bool?>(), false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), Arg.Any<WorkloadStackRequirement?>(), Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(Entry(bundleId, "4.9.0"), AlreadyInstalled: false, SkippedIncompatibleVersion: "skipped"));
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        isCandidate.Should().NotBeNull();
        isCandidate!(NuGetVersion.Parse("4.9.0")).Should().BeTrue();
        isCandidate(NuGetVersion.Parse("4.4.0")).Should().BeFalse("4.4.0 is outside host.json's [4.5.0, 5.0.0)");
        isCandidate(NuGetVersion.Parse("4.9.0-preview.1")).Should().BeFalse("the stable channel never falls back to a preview");
    }

    [Fact]
    public async Task RunAsync_HostJsonPreviewBundle_NoPreviewPublished_FallsBackToStableWithWarning()
    {
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new HostJsonBundleSection(BundleHelpers.PreviewBundleId, "[4.0.0, 5.0.0)"));
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.10.0"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        _interaction.Lines.Should().Contain(line => line.Contains("func workload search bundles --prerelease", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_HostJsonExperimentalBundle_InstallsExperimentalBundle()
    {
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new HostJsonBundleSection(BundleHelpers.ExperimentalBundleId, "[4.0.0, 5.0.0)"));
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0", "4.12.0-experimental.3");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, IInstalledBundleWorkloads.BundleWorkloadPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "4.12.0-experimental.3"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_PreviewBundleFallbackAlreadyInstalled_CheckPasses()
    {
        _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new HostJsonBundleSection(BundleHelpers.PreviewBundleId, "[4.0.0, 5.0.0)"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([
                Entry(_hostPackageId, "4.1.0", aliases: ["host"], kind: WorkloadKind.Content),
                Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0", kind: WorkloadKind.Content),
            ]);
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithVersions(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(check: true), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _interaction.Lines.Should().NotContain(line => line.Contains("extension bundle", StringComparison.Ordinal)
            && line.Contains("not installed", StringComparison.Ordinal));
        _interaction.Lines.Should().Contain(line => line.Contains("func workload search bundles --prerelease", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task RunAsync_UnresolvedFeature_FailsWithoutReportingCompletion(bool check, bool json, bool includeSupportedFeature)
    {
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([
            Entry(_hostPackageId, "4.1.0"),
            Entry("Azure.Functions.Cli.Workloads.Node", "1.0.0"),
            Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0"),
        ]);
        SetupRunner runner = CreateRunner(Catalog());

        SetupRunResult result = await runner.RunAsync(
            Options(
                features: includeSupportedFeature ? ["node", "validation-bogus"] : ["validation-bogus"],
                installPolicy: SetupInstallPolicy.IfNeeded,
                check: check,
                outputMode: json ? SetupOutputMode.Json : SetupOutputMode.Plain),
            CancellationToken.None);

        result.ExitCode.Should().Be(1);
        _interaction.Lines.Should().NotContain(line => line.Contains("setup is complete", StringComparison.Ordinal));
        _installer.ReceivedCalls().Should().BeEmpty();
        if (json)
        {
            JsonElement[] events = [.. _interaction.Lines.Select(line =>
            {
                using var document = JsonDocument.Parse(line);
                return document.RootElement.Clone();
            })];
            JsonElement failure = events.Should().ContainSingle(item =>
                item.GetProperty("type").GetString() == "dependency.result"
                && item.GetProperty("name").GetString() == "validation-bogus").Which;
            failure.GetProperty("status").GetString().Should().Be("failed");
            failure.GetProperty("message").GetString().Should().Contain("Cannot resolve setup feature 'validation-bogus'");
            events[^1].GetProperty("type").GetString().Should().Be("setup.failed");
            events.Should().NotContain(item => item.GetProperty("type").GetString() == "setup.completed");
        }
        else
        {
            _interaction.Lines.Should().Contain(line => line.Contains("Cannot resolve setup feature 'validation-bogus'", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("node", "Node")]
    [InlineData("python", "Python")]
    [InlineData("go", "Go")]
    [InlineData("java", "Java")]
    [InlineData("powershell", "PowerShell")]
    public async Task RunAsync_StackFeatureWithoutPublishedWorker_SkipsOptionalWorker(string runtime, string packageSuffix)
    {
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest($"Azure.Functions.Cli.Workloads.{packageSuffix}", "1.0.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: [runtime]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(line => line.Contains($"Skipped {runtime} worker", StringComparison.Ordinal));
        _interaction.Lines.Should().Contain(line => line.Contains($"Installed {SetupTestInventory.Packages.Single(p => p.Stack!.Identifier == runtime).Title} stack", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RunAsync_InstalledCustomWorkerWithoutCatalogVersion_SatisfiesFeature(bool check, bool ifNeeded)
    {
        string workerPackageId = WorkerPackage("custom");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([
            Entry(_hostPackageId, "4.1.0"),
            Entry(workerPackageId, "1.0.0"),
            Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0"),
        ]);
        SetupRunner runner = CreateRunner(Catalog());

        SetupRunResult result = await runner.RunAsync(
            Options(
                features: ["custom"],
                installPolicy: ifNeeded ? SetupInstallPolicy.IfNeeded : SetupInstallPolicy.LatestCompatible,
                check: check),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        string expectedMessage = ifNeeded
            ? "custom worker is already installed."
            : "custom worker is satisfied by installed version 1.0.0";
        _interaction.Lines.Should().Contain(line => line.Contains(expectedMessage, StringComparison.Ordinal));
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_FeatureWithoutStackMapping_InstallsCustomWorkerWithoutStack()
    {
        string workerPackageId = WorkerPackage("custom");
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0")
            .WithLatest(workerPackageId, "1.0.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["custom"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, workerPackageId, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "1.0.0"),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            cancellationToken: Arg.Any<CancellationToken>());
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.StartsWith("Azure.Functions.Cli.Workloads.", StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith("Azure.Functions.Cli.Workloads.Workers.", StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith(HostWorkloadPackage.PackageId, StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith("Azure.Functions.Cli.Workloads.ExtensionBundles", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: Arg.Any<WorkloadStackRequirement?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_NewestStackNeedsNewerCli_FallsBackToAnOlderVersionOfTheStack()
    {
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "node", "Custom node", "2.0.0");
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0")
            .WithStack(node)
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.0.0");
        var newestFailure = new IncompatibleWorkloadException("Contoso.DevKit", "2.0.0", displayName: null, new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));
        _installer.InstallFromCatalogAsync(Arg.Is<string>(id => id.Equals("Contoso.DevKit", StringComparison.OrdinalIgnoreCase)), Arg.Any<NuGetVersion?>(), Arg.Any<string?>(), Arg.Any<bool?>(), true, false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: Arg.Any<WorkloadStackRequirement?>(), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkloadInstallResult>(newestFailure));
        Func<NuGetVersion, bool>? isCandidate = null;
        _installer.InstallOlderCompatibleAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Do<Func<NuGetVersion, bool>>(f => isCandidate = f), newestFailure, Arg.Any<string?>(), Arg.Any<bool?>(), false,
                Arg.Any<IProgress<WorkloadInstallProgress>?>(), new WorkloadStackRequirement("node", "win-x64"), Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(StackEntry(node with { LatestVersion = NuGetVersion.Parse("1.4.0") }), AlreadyInstalled: false, SkippedIncompatibleVersion: "note"));

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        isCandidate.Should().NotBeNull();
        isCandidate!(NuGetVersion.Parse("1.4.0")).Should().BeTrue("setup picked 2.0.0 itself, so an older version of the stack can stand in");
        _interaction.AllOutput.Should().Contain("note");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_RecipeLessStack_RejectsWholeRequestBeforeInstallingAnything(bool installed)
    {
        var claim = SetupTestInventory.Row("Contoso.DevKit", "comet", "native", "Comet");
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0").WithLatest(WorkerPackage("comet"), "1.0.0");
        if (installed)
        {
            _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(
                [new WorkloadEntry { PackageId = claim.PackageId, PackageVersion = "1.0.0", Stack = claim.Stack }]);
        }
        else
        {
            catalog.WithStack(claim);
            _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([Entry(WorkerPackage("comet"), "1.0.0")]);
        }

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["host", "CoMeT"]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("No full setup recipe").And.Contain("func workload install Contoso.DevKit --exact");
        _installer.ReceivedCalls().Should().BeEmpty();
        if (installed)
        {
            catalog.SearchSources.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task RunAsync_InstalledStandaloneWorkerRemainsUsableWhenDiscoveryIsOffline()
    {
        var catalog = Substitute.For<IWorkloadCatalog>();
        catalog.SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WorkloadCatalogException("feed offline"));
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([
            Entry(WorkerPackage("custom"), "1.0.0"), Entry(_hostPackageId, "1.0.0"), Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.0.0"),
        ]);

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["custom"], installPolicy: SetupInstallPolicy.IfNeeded), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("discovery is unavailable").And.Contain("custom worker is already installed");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("native")]
    [InlineData("dotnet-isolated")]
    [InlineData(".NET")]
    [InlineData("dotnet-inprocess")]
    public async Task RunAsync_ExplicitStackValues_RejectHostSpellingsAndLabels(string requested)
    {
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(_dotNetStackPackageId, "1.0.0").WithLatest("Azure.Functions.Cli.Workloads.Go", "1.0.0")
            .WithLatest(WorkerPackage(requested), "1.0.0");

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: [requested]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain($"'{requested}'").And.Contain("Use a stack ID");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_CompetingStackPackages_ReportsBothOwnersBeforeInstall()
    {
        FakeCatalog catalog = Catalog().WithStack(SetupTestInventory.Row("Contoso.DevKit", "comet", "worker-a", "Comet"))
            .WithStack(SetupTestInventory.Row("Fabrikam.Tools", "COMET", "worker-b", "Comet II"));

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["comet"]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("ambiguous").And.Contain("Contoso.DevKit").And.Contain("Fabrikam.Tools");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_RecipeStackWithUnrelatedPackageId_InstallsDeclaredOwner()
    {
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "unrelated-worker", "Custom node", "2.0.0");
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0")
            .WithStack(node)
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.0.0");
        ReturnStackInstallation(node);

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => id.Equals("Contoso.DevKit", StringComparison.OrdinalIgnoreCase)),
            Arg.Is<NuGetVersion>(version => version.ToNormalizedString() == "2.0.0"), Arg.Any<string?>(),
            Arg.Any<bool?>(), true, false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: new WorkloadStackRequirement("node", "win-x64"), cancellationToken: Arg.Any<CancellationToken>());
        _interaction.AllOutput.Should().Contain("Installed Custom node stack");
    }

    [Theory]
    [InlineData("comet")]
    [InlineData(null)]
    public async Task RunAsync_InstalledStack_NewerVersionNoLongerDeclaresRequestedStack_KeepsUsableVersion(string? replacement)
    {
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "node", "Node");
        var newer = SetupTestInventory.Row(node.PackageId, replacement ?? "node", "host-v2", "Changed", "2.0.0");
        if (replacement is null)
        {
            newer = newer with { Stack = null };
        }
        SeedNodeDependencies(StackEntry(node));
        var catalog = Catalog().WithStack(node).WithStack(newer);

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"]), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("Node stack 1.0.0 is already installed.");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false, "2.0.0")]
    [InlineData(true, false, "2.0.0")]
    [InlineData(false, true, "4.0.0-preview.1")]
    public async Task RunAsync_InstalledStack_TargetsNewestMatchingOwnerStackAndRid(bool check, bool prerelease, string expected)
    {
        const string source = "https://example.test/other/index.json";
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "node", "Node");
        var stable = node with { LatestVersion = NuGetVersion.Parse("2.0.0") };
        var preview = node with { LatestVersion = NuGetVersion.Parse("4.0.0-preview.1") };
        SeedNodeDependencies(StackEntry(node));
        FakeCatalog catalog = Catalog().WithStack(stable).WithStack(preview)
            .WithStack(SetupTestInventory.Row(node.PackageId, "comet", "native", "Comet", "3.0.0"))
            .WithStack(node with { LatestVersion = NuGetVersion.Parse("8.0.0"), Rid = "linux-arm64" })
            .WithStack(SetupTestInventory.Row("Other.Tools", "node", "node", "Other Node", "9.0.0"));
        ReturnStackInstallation(prerelease ? preview : stable);

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"], source: source, includePrerelease: prerelease, check: check), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(check ? 1 : 0);
        catalog.SearchSources.Should().Equal(source);
        if (check)
        {
            _interaction.AllOutput.Should().Contain($"Node stack {expected} is not installed.");
            _installer.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            await _installer.Received(1).InstallFromCatalogAsync(Arg.Is<string>(id => id.Equals(node.PackageId, StringComparison.OrdinalIgnoreCase)), NuGetVersion.Parse(expected), source, prerelease,
                exact: true, force: false, Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: new WorkloadStackRequirement("node", "win-x64"), cancellationToken: Arg.Any<CancellationToken>());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_InstalledStack_StaysUsableOffline(bool ifNeeded)
    {
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "node", "Node");
        SeedNodeDependencies(StackEntry(node));
        var catalog = Substitute.For<IWorkloadCatalog>();
        catalog.SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>()).ThrowsAsync(new WorkloadCatalogException("feed offline"));

        SetupInstallPolicy policy = ifNeeded ? SetupInstallPolicy.IfNeeded : SetupInstallPolicy.LatestCompatible;
        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"], installPolicy: policy), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0);
        await catalog.Received(ifNeeded ? 0 : 1).SearchVersionsAsync(Arg.Any<CatalogSearchQuery>(), Arg.Any<CancellationToken>());
        if (!ifNeeded)
        {
            _interaction.AllOutput.Should().Contain("feed offline");
        }
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_InstalledStack_OlderMatchingVersionIsNotActive_DoesNotReportSuccess()
    {
        var node = SetupTestInventory.Row("Contoso.DevKit", "node", "node", "Node");
        var newer = SetupTestInventory.Row(node.PackageId, "comet", "native", "Comet", "2.0.0");
        SeedNodeDependencies(StackEntry(node), StackEntry(newer));
        var catalog = Catalog().WithStack(node).WithStack(newer);

        SetupRunResult result = await CreateRunner(catalog).RunAsync(Options(features: ["node"], installPolicy: SetupInstallPolicy.IfNeeded), TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("would not activate stack 'node'").And.Contain("2.0.0 is active");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("java", "Java", false)]
    [InlineData("java", "Java", true)]
    [InlineData("powershell", "PowerShell", false)]
    [InlineData("powershell", "PowerShell", true)]
    public async Task RunAsync_JavaOrPowerShell_InstallsWorkerStackAndBundle(string runtime, string packageSuffix, bool explicitFeature)
    {
        string stackPackageId = $"Azure.Functions.Cli.Workloads.{packageSuffix}";
        string workerPackageId = WorkerPackage(runtime);
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(workerPackageId, "1.0.0")
            .WithLatest(stackPackageId, "1.0.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = CreateRunner(catalog, projectStack: runtime);

        SetupRunResult result = await runner.RunAsync(
            Options(features: explicitFeature ? [runtime] : [], installPolicy: SetupInstallPolicy.IfNeeded),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        _installer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IWorkloadInstaller.InstallFromCatalogAsync))
            .Select(call => (string)call.GetArguments()[0]!)
            .Should().Equal(
                _hostPackageId.ToLowerInvariant(),
                workerPackageId.ToLowerInvariant(),
                stackPackageId.ToLowerInvariant(),
                IInstalledBundleWorkloads.BundleWorkloadPackageId.ToLowerInvariant());
        _interaction.Lines.Should().Contain(line => line.Contains($"Installed {packageSuffix} stack", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("java", false, "missing")]
    [InlineData("java", true, "missing")]
    [InlineData("java", false, "installed")]
    [InlineData("java", true, "installed")]
    [InlineData("java", false, "unpublished")]
    [InlineData("java", true, "unpublished")]
    [InlineData("powershell", false, "missing")]
    [InlineData("powershell", true, "missing")]
    [InlineData("powershell", false, "installed")]
    [InlineData("powershell", true, "installed")]
    [InlineData("powershell", false, "unpublished")]
    [InlineData("powershell", true, "unpublished")]
    public async Task RunAsync_JavaOrPowerShellCheck_RequiresStack(string runtime, bool explicitFeature, string stackState)
    {
        string stackPackageId = $"Azure.Functions.Cli.Workloads.{runtime}";
        List<WorkloadEntry> installed = [
            Entry(_hostPackageId, "4.1.0"),
            Entry(WorkerPackage(runtime), "1.0.0"),
            Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0"),
        ];
        if (stackState == "installed")
        {
            installed.Add(Entry(stackPackageId, "1.0.0"));
        }

        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns(installed);
        FakeCatalog catalog = Catalog();
        if (stackState != "unpublished")
        {
            catalog.WithLatest(stackPackageId, "1.0.0");
        }

        SetupRunner runner = CreateRunner(catalog, projectStack: runtime);

        SetupRunResult result = await runner.RunAsync(
            Options(
                features: explicitFeature ? [runtime] : [],
                installPolicy: SetupInstallPolicy.IfNeeded,
                check: true,
                outputMode: SetupOutputMode.Json),
            CancellationToken.None);

        bool satisfied = stackState == "installed";
        result.ExitCode.Should().Be(satisfied ? 0 : 1);
        JsonElement[] events = [.. _interaction.Lines.Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        })];
        if (stackState == "unpublished")
        {
            events.Should().ContainSingle().Which.GetProperty("type").GetString().Should().Be("setup.failed");
            _installer.ReceivedCalls().Should().BeEmpty();
            return;
        }

        JsonElement stackResult = events.Should().ContainSingle(item =>
            item.GetProperty("type").GetString() == "dependency.result"
            && item.GetProperty("dependency_type").GetString() == "stack").Which;
        stackResult.GetProperty("package_id").GetString().Should().BeEquivalentTo(stackPackageId);
        stackResult.GetProperty("status").GetString().Should().Be(satisfied ? "satisfied" : "failed");
        events[^1].GetProperty("type").GetString().Should().Be(satisfied ? "setup.completed" : "setup.failed");
        _installer.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_InteractiveEmptyFolder_PromptsForStackAndInstalls()
    {
        string workerPackageId = WorkerPackage("node");
        const string nodeStack = "Azure.Functions.Cli.Workloads.Node";
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0")
            .WithLatest(workerPackageId, "1.0.0")
            .WithLatest(nodeStack, "1.0.0");

        InteractiveTestInteractionService interactive = new();
        SetupRunner runner = new(
            interactive,
            new SetupFeatureResolver(interactive, SetupTestInventory.StackPackages(_store, catalog), SetupTestInventory.Configuration()),
            new SetupProfileScopeResolver(
                _profileCatalog,
                new TestOptionsMonitor<ProjectProfileOptions>(new ProjectProfileOptions()),
                new TestOptionsMonitor<UserProfilePreferenceOptions>(new UserProfilePreferenceOptions())),
            new SetupDependencyPlanBuilder(_bundleReader),
            new SetupDependencyInstaller(interactive, _store, catalog, _installer, SetupTestInventory.RuntimeIdentifiers()));

        SetupRunResult result = await runner.RunAsync(
            new SetupCommandOptions(
                new DirectoryInfo(_tempDir),
                Features: [],
                ProfileNames: [],
                Source: null,
                SetupInstallPolicy.LatestCompatible,
                IncludePrerelease: false,
                NonInteractive: false,
                AssumeYes: false,
                Check: false,
                SetupOutputMode.Plain),
            CancellationToken.None);

        result.ExitCode.Should().Be(0);
        interactive.Lines.Should().Contain(line => line.StartsWith("MULTISELECT:", StringComparison.Ordinal));
        await _installer.Received(1).InstallFromCatalogAsync(
            Arg.Is<string>(id => string.Equals(id, nodeStack, StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: new WorkloadStackRequirement("node", "win-x64"),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_NoProfile_DoesNotInstallStackWorkloads()
    {
        FakeCatalog catalog = Catalog().WithLatest(_hostPackageId, "4.1.0");
        SetupRunner runner = CreateRunner(catalog);

        SetupRunResult result = await runner.RunAsync(Options(features: ["host"]), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await _installer.DidNotReceive().InstallFromCatalogAsync(
            Arg.Is<string>(id => id.StartsWith("Azure.Functions.Cli.Workloads.Node", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Azure.Functions.Cli.Workloads.Python", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Azure.Functions.Cli.Workloads.Go", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Azure.Functions.Cli.Workloads.DotNet", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<NuGetVersion?>(),
            Arg.Any<string?>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<IProgress<WorkloadInstallProgress>?>(),
            requiredStack: Arg.Any<WorkloadStackRequirement?>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_InteractiveEmptyFolder_RendersInstalledStacksAsStaticLines_AboveThePrompt()
    {
        const string nodeStack = "Azure.Functions.Cli.Workloads.Node";
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0")
            .WithLatest(WorkerPackage("node"), "1.0.0")
            .WithLatest(nodeStack, "1.0.0");
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>())
            .Returns([Entry(nodeStack, "1.0.0")]);

        InteractiveTestInteractionService interactive = new();
        SetupRunner runner = new(
            interactive,
            new SetupFeatureResolver(interactive, SetupTestInventory.StackPackages(_store, catalog), SetupTestInventory.Configuration()),
            new SetupProfileScopeResolver(
                _profileCatalog,
                new TestOptionsMonitor<ProjectProfileOptions>(new ProjectProfileOptions()),
                new TestOptionsMonitor<UserProfilePreferenceOptions>(new UserProfilePreferenceOptions())),
            new SetupDependencyPlanBuilder(_bundleReader),
            new SetupDependencyInstaller(interactive, _store, catalog, _installer, SetupTestInventory.RuntimeIdentifiers()));

        _ = await runner.RunAsync(
            new SetupCommandOptions(
                new DirectoryInfo(_tempDir),
                Features: [],
                ProfileNames: [],
                Source: null,
                SetupInstallPolicy.LatestCompatible,
                IncludePrerelease: false,
                NonInteractive: false,
                AssumeYes: false,
                Check: false,
                SetupOutputMode.Plain),
            CancellationToken.None);

        // Installed stacks render as static "fake checkbox" lines above the
        // prompt with the uninstall hint, and are kept out of the multi-select
        // entirely so the user can't toggle them.
        interactive.Lines.Should().Contain(line => line.Contains("Already installed", StringComparison.Ordinal)
            && line.Contains("func workload uninstall", StringComparison.Ordinal));
        interactive.Lines.Should().Contain(line => line.Contains("[✓] node (Node.js)", StringComparison.Ordinal));
        interactive.Lines.Should().NotContain(line => line.StartsWith("MULTISELECT:", StringComparison.Ordinal) && line.Contains("Node.js", StringComparison.Ordinal));
        interactive.MultiSelectionChoices.SelectMany(g => g).Should().NotContain(c => c.Value == "node");
    }

    [Fact]
    public async Task RunAsync_MarksFirstRunComplete_OnSuccess()
    {
        IFirstRunStateStore firstRunStore = Substitute.For<IFirstRunStateStore>();
        FakeCatalog catalog = Catalog()
            .WithLatest(_hostPackageId, "4.1.0")
            .WithLatest(IInstalledBundleWorkloads.BundleWorkloadPackageId, "4.10.0");
        SetupRunner runner = new(
            _interaction,
            new SetupFeatureResolver(_interaction, SetupTestInventory.StackPackages(_store, catalog), SetupTestInventory.Configuration()),
            new SetupProfileScopeResolver(
                _profileCatalog,
                new TestOptionsMonitor<ProjectProfileOptions>(new ProjectProfileOptions()),
                new TestOptionsMonitor<UserProfilePreferenceOptions>(new UserProfilePreferenceOptions())),
            new SetupDependencyPlanBuilder(_bundleReader),
            new SetupDependencyInstaller(_interaction, _store, catalog, _installer, SetupTestInventory.RuntimeIdentifiers()),
            firstRunStore);

        SetupRunResult result = await runner.RunAsync(Options(), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        await firstRunStore.Received(1).MarkCompleteAsync(Arg.Any<CancellationToken>());
    }

    private SetupRunner CreateRunner(
        IWorkloadCatalog catalog,
        string? projectStack = null,
        string? workerRuntime = null,
        IProfileCatalog? profileCatalog = null,
        IncompatibleWorkloads? incompatible = null)
        => new(
            _interaction,
            new SetupFeatureResolver(_interaction, SetupTestInventory.StackPackages(_store, catalog), SetupTestInventory.Configuration(projectStack, workerRuntime)),
            new SetupProfileScopeResolver(
                profileCatalog ?? _profileCatalog,
                new TestOptionsMonitor<ProjectProfileOptions>(new ProjectProfileOptions()),
                new TestOptionsMonitor<UserProfilePreferenceOptions>(new UserProfilePreferenceOptions())),
            new SetupDependencyPlanBuilder(_bundleReader),
            new SetupDependencyInstaller(_interaction, _store, catalog, _installer, SetupTestInventory.RuntimeIdentifiers(), incompatible));

    private SetupCommandOptions Options(
        IReadOnlyList<string>? features = null,
        IReadOnlyList<string>? profiles = null,
        string? source = null,
        SetupInstallPolicy installPolicy = SetupInstallPolicy.LatestCompatible,
        bool includePrerelease = false,
        bool check = false,
        SetupOutputMode outputMode = SetupOutputMode.Plain)
        => new(
            new DirectoryInfo(_tempDir),
            features ?? [],
            profiles ?? [],
            source,
            installPolicy,
            IncludePrerelease: includePrerelease,
            NonInteractive: true,
            AssumeYes: true,
            check,
            outputMode);

    private static FakeCatalog Catalog() => new();

    private void SeedNodeDependencies(params WorkloadEntry[] stacks) =>
        _store.GetWorkloadsAsync(Arg.Any<CancellationToken>()).Returns([Entry(_hostPackageId, "1.0.0"), Entry(WorkerPackage("node"), "1.0.0"),
            Entry(IInstalledBundleWorkloads.BundleWorkloadPackageId, "1.0.0"), .. stacks]);

    private static WorkloadEntry StackEntry(CatalogSearchResult row) => new() { PackageId = row.PackageId, PackageVersion = row.LatestVersion.ToNormalizedString(), Stack = row.Stack };

    private void ReturnStackInstallation(CatalogSearchResult row) =>
        _installer.InstallFromCatalogAsync(Arg.Is<string>(id => id.Equals(row.PackageId, StringComparison.OrdinalIgnoreCase)), row.LatestVersion, Arg.Any<string?>(), Arg.Any<bool?>(), true, false,
            Arg.Any<IProgress<WorkloadInstallProgress>?>(), requiredStack: new WorkloadStackRequirement(row.Stack!.Identifier, "win-x64"), cancellationToken: Arg.Any<CancellationToken>())
            .Returns(new WorkloadInstallResult(StackEntry(row), AlreadyInstalled: false));

    private static string WorkerPackage(string runtime) => $"Azure.Functions.Cli.Workloads.Workers.{runtime}";

    private static WorkloadEntry Entry(
        string packageId,
        string version,
        IReadOnlyList<string>? aliases = null,
        WorkloadKind kind = WorkloadKind.Workload)
        => new()
        {
            PackageId = packageId.ToLowerInvariant(),
            PackageVersion = version,
            Aliases = aliases ?? [],
            Stack = SetupTestInventory.Packages.SingleOrDefault(p => p.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))?.Stack,
            Kind = kind,
        };

    private static WorkloadEntry LogicalEntry(string pointerPackageId, string version, string runtimeIdentifier)
        => new()
        {
            PackageId = $"{pointerPackageId}.{runtimeIdentifier}",
            PackageVersion = version,
            RuntimeIdentifier = runtimeIdentifier,
            IsImplicitlyInstalled = true,
            LogicalPackage = new LogicalPackage
            {
                PackageId = pointerPackageId,
                PackageVersion = version,
            },
            Kind = WorkloadKind.Content,
        };

    private sealed class FakeCatalog : IWorkloadCatalog
    {
        private readonly PackageSource _source = new("https://example.test/v3/index.json");
        private readonly Dictionary<string, CatalogSearchResult> _aliases = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly Dictionary<string, NuGetVersion> _latest = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly Dictionary<string, List<NuGetVersion>> _versions = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly List<CatalogSearchResult> _stacks = [];

        public int ResolveLatestCallCount { get; private set; }

        public List<string?> SearchSources { get; } = [];

        public List<string?> ResolveSources { get; } = [];

        public List<(string PackageId, VersionRange Range)> RangeResolutions { get; } = [];

        public FakeCatalog WithAlias(string alias, string packageId, string version)
        {
            var parsed = NuGetVersion.Parse(version);
            var result = new CatalogSearchResult(
                packageId.ToLowerInvariant(),
                parsed,
                Title: packageId,
                Description: null,
                Aliases: [alias],
                _source);
            _aliases[alias] = result;
            _latest[packageId] = parsed;
            AddVersion(packageId, parsed);
            return this;
        }

        public FakeCatalog WithLatest(string packageId, string version)
        {
            var parsed = NuGetVersion.Parse(version);
            _latest[packageId] = parsed;
            AddVersion(packageId, parsed);
            return this;
        }

        public FakeCatalog WithStack(CatalogSearchResult package)
        {
            _stacks.Add(package);
            return WithLatest(package.PackageId, package.LatestVersion.ToNormalizedString());
        }

        public FakeCatalog WithVersions(string packageId, params string[] versions)
        {
            foreach (string version in versions)
            {
                AddVersion(packageId, NuGetVersion.Parse(version));
            }

            return this;
        }

        public Task<IReadOnlyList<CatalogSearchResult>> SearchAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SearchSources.Add(query.Source);
            if (!string.IsNullOrWhiteSpace(query.Filter) && _aliases.TryGetValue(query.Filter, out CatalogSearchResult? result))
            {
                return Task.FromResult<IReadOnlyList<CatalogSearchResult>>([result]);
            }

            return Task.FromResult<IReadOnlyList<CatalogSearchResult>>([.. _aliases.Values]);
        }

        public Task<IReadOnlyList<CatalogSearchResult>> SearchVersionsAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SearchSources.Add(query.Source);
            return Task.FromResult<IReadOnlyList<CatalogSearchResult>>([.. SetupTestInventory.Packages
                .Where(p => _latest.ContainsKey(p.PackageId))
                .Select(p => p with { LatestVersion = _latest[p.PackageId] }), .. _stacks]);
        }

        public Task<ResolvedPackage?> ResolveLatestVersionAsync(
            string packageId,
            bool? includePrerelease,
            NuGetVersion? currentVersion = null,
            bool allowMajor = true,
            string? source = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveLatestCallCount++;
            ResolveSources.Add(source);
            return Task.FromResult(CreateResolved(packageId, _latest.TryGetValue(packageId, out NuGetVersion? version) ? version : null));
        }

        public Task<ResolvedPackage?> ResolveLatestVersionInRangeAsync(
            string packageId,
            VersionRange versionRange,
            bool? includePrerelease,
            string? source = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveLatestCallCount++;
            ResolveSources.Add(source);
            RangeResolutions.Add((packageId, versionRange));
            NuGetVersion? version = _versions.TryGetValue(packageId, out List<NuGetVersion>? versions)
                ? versions.Where(v => (includePrerelease == true || !v.IsPrerelease) && versionRange.Satisfies(v)).Max() : null;
            return Task.FromResult(CreateResolved(packageId, version));
        }

        public Task<ResolvedPackage?> ResolveLatestVersionOnChannelAsync(
            string packageId,
            Func<NuGetVersion, bool> matchesChannel,
            VersionRange? versionRange = null,
            string? source = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveLatestCallCount++;
            ResolveSources.Add(source);

            NuGetVersion? selected = null;
            if (_versions.TryGetValue(packageId, out List<NuGetVersion>? candidates))
            {
                selected = candidates
                    .Where(matchesChannel)
                    .Where(v => versionRange is null || WorkloadVersionRanges.SatisfiesRange(versionRange, v, includePrerelease: true))
                    .OrderByDescending(v => v)
                    .FirstOrDefault();
            }

            return Task.FromResult(CreateResolved(packageId, selected));
        }

        public Task<ResolvedPackage?> ResolveVersionAsync(
            string packageId,
            NuGetVersion version,
            string? source = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateResolved(packageId, version));
        }

        public Task<Stream> DownloadAsync(ResolvedPackage package, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream>(new MemoryStream());

        public Task<IReadOnlyList<NuGetVersion>> ListVersionsAsync(string packageId, string? source = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<NuGetVersion>>(
                _latest.TryGetValue(packageId, out NuGetVersion? version) ? [version] : []);
        }

        private void AddVersion(string packageId, NuGetVersion version)
        {
            if (!_versions.TryGetValue(packageId, out List<NuGetVersion>? list))
            {
                list = [];
                _versions[packageId] = list;
            }

            if (!list.Contains(version))
            {
                list.Add(version);
            }
        }

        private ResolvedPackage? CreateResolved(string packageId, NuGetVersion? version)
            => version is null ? null : new ResolvedPackage(packageId.ToLowerInvariant(), version, _source);
    }

    private sealed class TestOptionsMonitor<TOptions>(TOptions value) : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue => value;

        public TOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
    }

    private sealed class InteractiveTestInteractionService : TestInteractionService
    {
        public override bool IsInteractive => true;

        public override Task<IReadOnlyList<string>> PromptForMultiSelectionAsync(string title, IEnumerable<string> choices, CancellationToken cancellationToken = default)
        {
            // Record the prompt then mimic an interactive user picking the
            // first listed stack (preferring 'node' for stable test asserts).
            var picks = choices.ToList();
            base.PromptForMultiSelectionAsync(title, picks, cancellationToken).GetAwaiter().GetResult();
            string? first = picks.FirstOrDefault(c => string.Equals(c, "node", StringComparison.OrdinalIgnoreCase))
                ?? picks.FirstOrDefault();
            return Task.FromResult<IReadOnlyList<string>>(first is null ? [] : [first]);
        }

        public override Task<IReadOnlyList<string>> PromptForMultiSelectionAsync(string title, IEnumerable<MultiSelectionChoice> choices, CancellationToken cancellationToken = default)
        {
            var picks = choices.ToList();
            base.PromptForMultiSelectionAsync(title, picks, cancellationToken).GetAwaiter().GetResult();
            MultiSelectionChoice? first = picks.FirstOrDefault(c => string.Equals(c.Value, "node", StringComparison.OrdinalIgnoreCase))
                ?? picks.FirstOrDefault();
            return Task.FromResult<IReadOnlyList<string>>(first is null ? [] : [first.Value]);
        }
    }

    private sealed class FakeProfileSource(
        ProfileSourceInfo source,
        IReadOnlyList<KeyValuePair<string, ProfileDefinition>> profiles) : IProfileSource
    {
        public Task<ProfileSourceSnapshot> LoadAsync(ProfileSourceContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, ProfileDefinition> definitions = [with(StringComparer.OrdinalIgnoreCase)];
            foreach ((string name, ProfileDefinition definition) in profiles)
            {
                definitions.Add(name, definition);
            }

            return Task.FromResult(new ProfileSourceSnapshot(source, definitions));
        }
    }
}
