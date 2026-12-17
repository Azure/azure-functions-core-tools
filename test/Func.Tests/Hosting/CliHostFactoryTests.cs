// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Loading;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Hosting;

/// <summary>
/// Integration tests for the host-startup wiring: build the same host
/// production uses, register a <see cref="WorkloadPathsOptions"/> pointing
/// at a per-test temp directory, and assert the loaded workloads contributed
/// (or failed to contribute) commands as expected. The on-disk layout the
/// loader expects is
/// <c>&lt;Home&gt;/workloads.json</c> + <c>&lt;Home&gt;/workloads/&lt;pkg&gt;/&lt;ver&gt;/tools/any/&lt;asm&gt;.dll</c>.
/// </summary>
public sealed class CliHostFactoryTests : IDisposable
{
    private const string FixtureAssembly = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.dll";
    private const string CommandWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.StubWorkload";
    private const string StackWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.StackWorkload";
    private const string ThrowingWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.ThrowingWorkload";
    private const string BinaryMismatchWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.BinaryMismatchWorkload";
    private const string UnnamedTypeLoadWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.UnnamedTypeLoadWorkload";

    private readonly string _home = Path.Combine(Path.GetTempPath(), "func-cli-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            try
            {
                Directory.Delete(_home, recursive: true);
            }
            catch
            {
                // Best-effort cleanup; the OS will reap %TEMP% eventually.
            }
        }
    }

    [Fact]
    public void CreateBuilder_RegistersPlatform()
    {
        var interaction = new TestInteractionService();
        HostApplicationBuilder builder = CliHostFactory.CreateBuilder(interaction);
        using ServiceProvider provider = builder.Services.BuildServiceProvider();

        provider.GetRequiredService<IPlatform>().Should().NotBeNull();
    }

    [Fact]
    public void CreateBuilder_RegistersPublicFileSystemWithoutReplacingInternalFileSystem()
    {
        var interaction = new TestInteractionService();
        HostApplicationBuilder builder = CliHostFactory.CreateBuilder(interaction);
        using ServiceProvider provider = builder.Services.BuildServiceProvider();

        var fileSystem = provider.GetRequiredService<Azure.Functions.Cli.IO.IFileSystem>();

        fileSystem.Should().BeOfType<Azure.Functions.Cli.IO.SystemFileSystem>();
        provider.GetRequiredService<Azure.Functions.Cli.IO.IFileSystem>().Should().BeSameAs(fileSystem);
        provider.GetRequiredService<Azure.Functions.Cli.Common.IFileSystem>()
            .Should().BeOfType<Azure.Functions.Cli.Common.PhysicalFileSystem>();
    }

    [Fact]
    public void CreateBuilder_RegistersInstalledProjectStackCatalog()
    {
        var interaction = new TestInteractionService();
        HostApplicationBuilder builder = CliHostFactory.CreateBuilder(interaction);
        using ServiceProvider provider = builder.Services.BuildServiceProvider();

        var catalog = provider.GetRequiredService<InstalledProjectStackCatalog>();

        catalog.Stacks.Should().BeEmpty();
        provider.GetRequiredService<InstalledProjectStackCatalog>().Should().BeSameAs(catalog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateHostAsync_LoadsCommandWithoutRequiringAProjectStack(bool declaresStack)
    {
        await StageWorkloadAsync("withcommand.fixture", CommandWorkloadType, declaresStack ? new("comet", "native", "Comet") : null, TestContext.Current.CancellationToken);

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        host.Services.GetRequiredService<InstalledProjectStackCatalog>().Stacks.Should().BeEmpty();
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RegisterWorkloads_ProvidesOnlyTheOwningInstalledDescriptorWithoutAFeed()
    {
        var paths = new WorkloadPathsOptions(_home);
        var token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync("Contoso.DevKit", StackWorkloadType, new("comet", "native", "Comet v1"), token);
        await StageWorkloadAsync("Other.Publisher", StackWorkloadType, new("lunar", "lunar", "Lunar"), token);
        await StageWorkloadAsync("Tool.WithoutStack", CommandWorkloadType, null, token);
        var services = new ServiceCollection();
        services.AddSingleton<InstalledProjectStackCatalog>();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, new TestInteractionService(), token);

        using var provider = services.BuildServiceProvider();
        var stacks = provider.GetServices<IProjectStack>().ToDictionary(s => s.Descriptor.Identifier);
        var workloads = provider.GetServices<WorkloadInfo>().ToDictionary(w => w.PackageId);
        stacks["comet"].Descriptor.Should().BeSameAs(workloads["Contoso.DevKit"].Stack);
        stacks["lunar"].Descriptor.Should().BeSameAs(workloads["Other.Publisher"].Stack);
        provider.GetRequiredService<InstalledProjectStackCatalog>().Stacks.Should().BeEquivalentTo(stacks.Values);
        var command = provider.GetServices<FuncCliCommand>().OfType<ExternalCommand>().Should().ContainSingle().Subject;
        command.Workload.PackageId.Should().Be("Tool.WithoutStack");
        command.Workload.DisplayName.Should().Be("Package title");
        provider.GetServices<StackDescriptor>().Should().BeEmpty();
    }

    [Fact]
    public async Task RegisterWorkloads_ReplacementInProgress_WaitsAndLoadsReplacedWorkload()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        await StageWorkloadAsync("withcommand.fixture", CommandWorkloadType, null, token);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();
        services.AddSingleton<InstalledProjectStackCatalog>();
        Task registration;

        // Another CLI process holds the registry lock and has moved the directory aside.
        using (new FileStream(paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var otherProcess = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths));
            string asidePath = otherProcess.MoveAside(installPath)!;

            registration = WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, token);

            registration.IsCompleted.Should().BeFalse("startup waits for the replacement to finish");
            Directory.Move(asidePath, installPath);
            otherProcess.Complete(installPath);
        }

        await registration;

        using var provider = services.BuildServiceProvider();
        provider.GetServices<WorkloadInfo>().Should().ContainSingle(w => w.PackageId == "withcommand.fixture");
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent(), "the replacement finished within the wait");
    }

    [Fact]
    public async Task LoadAsync_ReplacementStartsAfterRecoveryCheck_RetriesAfterItFinishes()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        await StageWorkloadAsync("withcommand.fixture", CommandWorkloadType, null, token);
        WorkloadEntry entry = (await new WorkloadStore(paths).GetWorkloadsAsync(token)).Should().ContainSingle().Subject;
        var interaction = new TestInteractionService();
        var startup = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(20)));
        Task<RuntimeWorkloadInfo?> load;

        using (new FileStream(paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var otherProcess = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths));
            string asidePath = otherProcess.MoveAside(entry.PackageRoot)!;

            load = WorkloadRegistration.LoadAsync(
                new WorkloadLoader(new WorkloadRuntimeIdentifierProvider()), startup, entry, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), [], token);

            load.IsCompleted.Should().BeFalse("the failed load waits for the replacement before retrying");
            Directory.Move(asidePath, entry.PackageRoot);
            otherProcess.Complete(entry.PackageRoot);
        }

        (await load).Should().NotBeNull();
        interaction.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadAsync_ReplacementFinishesBeforeRetryCheck_RetriesWithNewPayload()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        await StageWorkloadAsync("withcommand.fixture", CommandWorkloadType, null, token);
        WorkloadEntry entry = (await new WorkloadStore(paths).GetWorkloadsAsync(token)).Should().ContainSingle().Subject;
        var interaction = new TestInteractionService();
        var realLoader = new WorkloadLoader(new WorkloadRuntimeIdentifierProvider());
        IWorkloadLoader loader = Substitute.For<IWorkloadLoader>();
        int calls = 0;
        loader.Load(Arg.Any<IReadOnlyList<WorkloadEntry>>()).Returns(call =>
        {
            if (calls++ > 0)
            {
                return realLoader.Load(call.Arg<IReadOnlyList<WorkloadEntry>>());
            }

            // Another process replaces the directory while this load runs and removes its marker before the load fails.
            string replacement = entry.PackageRoot + "-replacement";
            CopyDirectory(entry.PackageRoot, replacement);
            Directory.Move(entry.PackageRoot, entry.PackageRoot + "-old");
            Directory.Move(replacement, entry.PackageRoot);
            throw new InvalidOperationException("The entry-point assembly was missing.");
        });

        RuntimeWorkloadInfo? loaded = await WorkloadRegistration.LoadAsync(
            loader, new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)), entry, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), [], token);

        loaded.Should().NotBeNull();
        calls.Should().Be(2);
        interaction.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadAsync_FailsWithoutReplacement_WarnsWithoutRetrying()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        await StageWorkloadAsync("withcommand.fixture", CommandWorkloadType, null, token);
        WorkloadEntry entry = (await new WorkloadStore(paths).GetWorkloadsAsync(token)).Should().ContainSingle().Subject;
        var interaction = new TestInteractionService();
        IWorkloadLoader loader = Substitute.For<IWorkloadLoader>();
        loader.Load(Arg.Any<IReadOnlyList<WorkloadEntry>>()).Returns(_ => throw new InvalidOperationException("Broken workload."));

        RuntimeWorkloadInfo? loaded = await WorkloadRegistration.LoadAsync(
            loader, new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)), entry, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), [], token);

        loaded.Should().BeNull();
        loader.Received(1).Load(Arg.Any<IReadOnlyList<WorkloadEntry>>());
        interaction.Lines.Should().ContainSingle(l => l.StartsWith("WARNING:", StringComparison.Ordinal) && l.Contains("Broken workload."));
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }

    [Theory]
    [InlineData(null, "native", "Comet", "Fixture stack", "does not declare a stack")]
    [InlineData("lunar", "native", "Comet", "Fixture stack", "Identifier")]
    [InlineData("comet", "other-host", "Comet", "Fixture stack", "WorkerRuntime")]
    [InlineData("comet", "native", "Renamed", "Fixture stack", "DisplayName")]
    [InlineData("COMET", "native", "Comet", "Fixture stack", "Identifier")]
    [InlineData("comet", "NATIVE", "Comet", "Fixture stack", "WorkerRuntime")]
    [InlineData("comet", "native", "COMET", "Fixture stack", "DisplayName")]
    [InlineData("comet", "native", "Comet", "Fixture Stack", "Description")]
    [InlineData("comet", "native", "Comet", "Fixture stack", null)]
    public async Task Catalog_ChecksTypeRegistrationAgainstItsPackage(string? id, string runtime, string label, string description, string? expectedError)
    {
        const string type = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.FixedStackWorkload";
        await StageWorkloadAsync("Contoso.DevKit", type, id is null ? null : new(id, runtime, label, description), TestContext.Current.CancellationToken);
        using IHost host = await StartHostAsync(new TestInteractionService());
        var catalog = host.Services.GetRequiredService<InstalledProjectStackCatalog>();

        if (expectedError is null)
        {
            catalog.FindStack("comet").Should().NotBeNull();
        }
        else
        {
            FluentActions.Invoking(() => catalog.FindStack("comet")).Should().Throw<ProjectStackResolutionException>().WithMessage($"*Contoso.DevKit@1.0.0*{expectedError}*");
        }
    }

    [Fact]
    public async Task Catalog_RejectsStacksRegisteredByEachOthersPackage()
    {
        const string type = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.SwappedStackWorkload";
        var token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync("Contoso.Comet", type, new("comet", "native", "Comet"), token);
        await StageWorkloadAsync("Contoso.Lunar", type, new("lunar", "lunar", "Lunar"), token);
        using IHost host = await StartHostAsync(new TestInteractionService());
        var catalog = host.Services.GetRequiredService<InstalledProjectStackCatalog>();

        FluentActions.Invoking(() => catalog.Stacks).Should().Throw<ProjectStackResolutionException>().WithMessage("*Contoso.*@1.0.0*");
    }

    [Fact]
    public async Task CreateHostAsync_StackConstructorWithoutDeclaredStack_ReportsPackageAndSkipsActivation()
    {
        StageFixtureWorkload("Contoso.DevKit", "1.0.0", StackWorkloadType);
        WriteRegistry(("Contoso.DevKit", "1.0.0", StackWorkloadType));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain(line => line.Contains("Contoso.DevKit@1.0.0")
            && line.Contains("requires a StackDescriptor") && line.Contains("Declare StackIdentifier"));
        host.Services.GetServices<IProjectStack>().Should().BeEmpty();
        host.Services.GetRequiredService<IWorkloadProvider>().GetWorkloads().Should().BeEmpty();
    }

    [Fact]
    public async Task CreateHostAsync_ContentWorkloads_AreIncludedInProviderInventory()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        StageContentPackage("host.content", "4.0.0");
        StageContentPackage("host.content", "4.1.0");
        WriteRegistry(
            ("withcommand.fixture", "1.0.0", CommandWorkloadType, WorkloadKind.Workload),
            ("host.content", "4.0.0", null, WorkloadKind.Content),
            ("host.content", "4.1.0", null, WorkloadKind.Content));

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        IWorkloadProvider provider = host.Services.GetRequiredService<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Should().ContainSingle();
        provider.GetContentWorkloads().Count.Should().Be(2);
        provider.GetWorkloads().Count.Should().Be(3);
        provider.GetContentWorkloads().Should().AllSatisfy(w => w.DisplayName.Should().Be(w.PackageId));
        provider.GetContentWorkloads().Should().AllSatisfy(w =>
        {
            string packageRoot = Path.Combine(_home, "workloads", w.PackageId, w.PackageVersion);
            w.InstallDirectory.Should().Be(packageRoot);
            w.ContentRoot.Should().Be(Path.Combine(packageRoot, "tools", "any"));
        });
    }

    [Fact]
    public async Task CreateHostAsync_IncompatibleRidWorkload_IsSkippedWithUpdateGuidance()
    {
        StageFixtureWorkload("withcommand.fixture.incompatible-rid", "1.0.0", CommandWorkloadType);
        WriteRegistryWithRuntimeIdentifier(
            "withcommand.fixture.incompatible-rid",
            "1.0.0",
            CommandWorkloadType,
            "incompatible-rid");

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain(line => line.StartsWith("WARNING:", StringComparison.Ordinal)
            && line.Contains("func workload update", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("packageId")]
    [InlineData("packageVersion")]
    public async Task CreateHostAsync_IncompatibleRidWorkloadWithNullIdentityField_IsSkippedWithWarning(string nullField)
    {
        string packageId = nullField == "packageId" ? "null" : "\"incompatible.fixture\"";
        string packageVersion = nullField == "packageVersion" ? "null" : "\"1.0.0\"";
        Directory.CreateDirectory(_home);
        File.WriteAllText(
            Path.Combine(_home, WorkloadPathsOptions.WorkloadRegistryFileName),
            $$"""
            {
              "$schema": "{{WorkloadManifestSchema.RegistryV1Schema}}",
              "workloads": [
                {
                  "packageId": {{packageId}},
                  "packageVersion": {{packageVersion}},
                  "runtimeIdentifier": "incompatible-{{Guid.NewGuid():N}}"
                }
              ]
            }
            """);

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "version", StringComparison.OrdinalIgnoreCase));
        interaction.Lines.Should().Contain(line => line.StartsWith("WARNING:", StringComparison.Ordinal)
            && line.Contains("targets runtime identifier", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateHostAsync_WorkloadNeedingNewerCli_IsSkippedWithReasonInsteadOfLoaded()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "version", StringComparison.OrdinalIgnoreCase));
        interaction.Lines.Should().Contain("WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.");
        host.Services.GetRequiredService<IWorkloadProvider>().GetWorkloads().Should().BeEmpty();
        IncompatibleWorkload skipped = host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Subject;
        skipped.PackageId.Should().Be("withcommand.fixture");
        skipped.PackageVersion.Should().Be("1.0.0");
        skipped.Reason.Should().Be("requires a newer version of the Azure Functions CLI");
    }

    [Fact]
    public async Task CreateHostAsync_CleanCheck_RecordsTheFullCliVersion()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);

        using IHost host = await StartHostAsync(new TestInteractionService());

        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent()).And.StartWith($"{AssemblyCliVersionProvider.Instance.InformationalVersion}\n{new WorkloadRuntimeIdentifierProvider().Current}\nsha256:");
    }

    [Fact]
    public async Task CreateHostAsync_ExistingEmptyStore_RecordsTheCheck()
    {
        Directory.CreateDirectory(_home);
        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);
        File.WriteAllText(marker, "5.0.0-rc.2+0123456789abcdef");

        using IHost host = await StartHostAsync(new TestInteractionService());

        File.ReadAllText(marker).Should().Be($"{AssemblyCliVersionProvider.Instance.InformationalVersion}\n{new WorkloadRuntimeIdentifierProvider().Current}\n{WorkloadStore.NoRegistryFingerprint}\n");
    }

    [Fact]
    public async Task CreateHostAsync_MissingStore_IsNotCreated()
    {
        using IHost host = await StartHostAsync(new TestInteractionService());

        Directory.Exists(_home).Should().BeFalse("checking the installed workloads must not create the workload home");
    }

    [Fact]
    public async Task CreateHostAsync_MarkerMatchesThisCliAndTheStore_DoesNotRecheckInstalledWorkloads()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        File.WriteAllText(Path.Combine(_home, WorkloadCheckMarker.FileName), CurrentMarkerContent());
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal), "this CLI checked the store last");
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateHostAsync_AfterACliChange_RechecksAndRepeatsTheWarningUntilTheStoreFits()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);
        File.WriteAllText(marker, "5.0.0-rc.2+0123456789abcdef");

        for (int run = 0; run < 2; run++)
        {
            var interaction = new TestInteractionService();
            using IHost host = await StartHostAsync(interaction);

            Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
            interaction.Lines.Should().ContainSingle(l => l.StartsWith("WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded.", StringComparison.Ordinal));
            File.Exists(marker).Should().BeFalse("a check that skipped a workload records nothing");
        }

        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.0");
        var fixedInteraction = new TestInteractionService();
        using (IHost host = await StartHostAsync(fixedInteraction))
        {
            Parser.CreateCommand(host.Services).Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        }

        fixedInteraction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        File.ReadAllText(marker).Should().Be(CurrentMarkerContent());
    }

    [Fact]
    public async Task CreateHostAsync_OlderCliChangesTheStoreAfterACleanCheck_RechecksAndSkipsTheNewVersion()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        using (IHost host = await StartHostAsync(new TestInteractionService()))
        {
            Parser.CreateCommand(host.Services).Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        }

        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);
        string recorded = File.ReadAllText(marker);

        // A CLI that predates the marker updates the workload to a package built for a newer CLI: it adds the package folder and
        // replaces the registry entry, and leaves the marker alone.
        StageFixtureWorkload("withcommand.fixture", "2.0.0", CommandWorkloadType);
        WriteManifest("withcommand.fixture", "2.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        WriteRegistry(("withcommand.fixture", "2.0.0", CommandWorkloadType));
        File.ReadAllText(marker).Should().Be(recorded);

        var interaction = new TestInteractionService();
        using IHost after = await StartHostAsync(interaction);

        Parser.CreateCommand(after.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().ContainSingle(l => l.StartsWith("WARNING: Version 2.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded.", StringComparison.Ordinal));
        File.Exists(marker).Should().BeFalse("a check that skipped a workload records nothing");
    }

    [Fact]
    public async Task RegisterWorkloads_MarkerWrittenUnderAnotherRuntimeIdentifier_RechecksThisRuntimeIdentifiersPackages()
    {
        // Only the ARM64 implementation is installed, and it needs a newer CLI. An x64 CLI of the same build doesn't use it.
        const string packageId = "withcommand.fixture.linux-arm64";
        StageFixtureWorkload(packageId, "1.0.0", CommandWorkloadType);
        WriteManifest(packageId, "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1", WorkloadPackageTypes.RuntimeIdentifierPackage);
        WriteRegistryWithRuntimeIdentifier(packageId, "1.0.0", CommandWorkloadType, "linux-arm64");
        var paths = new WorkloadPathsOptions(_home);
        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);

        await WorkloadRegistration.RegisterWorkloadsAsync(new ServiceCollection(), paths, new TestInteractionService(), new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), new WorkloadMetadataReader(), new FixedRuntimeIdentifier("linux-x64"), TestContext.Current.CancellationToken);
        File.Exists(marker).Should().BeTrue("the x64 CLI found nothing to skip among its own packages");

        var interaction = new TestInteractionService();
        var services = new ServiceCollection();
        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), new WorkloadMetadataReader(), new FixedRuntimeIdentifier("linux-arm64"), TestContext.Current.CancellationToken);

        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo), "the x64 marker doesn't cover the ARM64 package");
        interaction.Lines.Should().ContainSingle(l => l.StartsWith($"WARNING: Version 1.0.0 of the {packageId} workload requires a newer version of the Azure Functions CLI, so it wasn't loaded.", StringComparison.Ordinal));
        File.Exists(marker).Should().BeFalse("a check that skipped a workload records nothing");
    }

    [Fact]
    public async Task RegisterWorkloads_StoreChangesDuringTheCheck_RecordsNothingUntilACheckReadsTheNewStore()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        StageFixtureWorkload("withcommand.fixture", "2.0.0", CommandWorkloadType);
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        WriteManifest("withcommand.fixture", "2.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        var marker = new StoreChangingMarker(
            new WorkloadCheckMarker(paths),
            () => WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType), ("withcommand.fixture", "2.0.0", CommandWorkloadType)));

        await WorkloadRegistration.RegisterWorkloadsAsync(
            new ServiceCollection(), paths, new TestInteractionService(), new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), marker, new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        marker.Writes.Should().Be(0, "the check didn't read the store as it is now");
        string markerPath = Path.Combine(_home, WorkloadCheckMarker.FileName);
        File.Exists(markerPath).Should().BeFalse();

        using IHost host = await StartHostAsync(new TestInteractionService());

        File.ReadAllText(markerPath).Should().Be(CurrentMarkerContent(), "the next command checks the new store and records it");
    }

    [Fact]
    public async Task RegisterWorkloads_PackageReplacedDuringTheCheck_ChecksTheNewRegistryBeforeWarning()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        StageFixtureWorkload("withcommand.fixture", "2.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);

        // Another CLI updates the workload after startup read the registry: it registers 2.0.0, then deletes the 1.0.0 folder.
        var marker = new StoreChangingMarker(new WorkloadCheckMarker(paths), () =>
        {
            WriteRegistry(("withcommand.fixture", "2.0.0", CommandWorkloadType));
            Directory.Delete(paths.GetInstallDirectory("withcommand.fixture", "1.0.0"), recursive: true);
        });
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), marker, new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal), "an update removed the 1.0.0 folder; nothing is damaged");
        services.Where(d => d.ServiceType == typeof(WorkloadInfo)).Select(d => ((WorkloadInfo)d.ImplementationInstance!).PackageVersion).Should().Equal("2.0.0");
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent(), "the second check read the store as it is now");
    }

    [Fact]
    public async Task RegisterWorkloads_StoreChangesButAPackageIsStillDamaged_WarnsOnceAndRecordsNothing()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("missing.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        var marker = new StoreChangingMarker(new WorkloadCheckMarker(paths), () => WriteRegistry(("missing.fixture", "1.0.0", CommandWorkloadType), ("withcommand.fixture", "1.0.0", CommandWorkloadType)));
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), marker, new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().StartWith("WARNING: Version 1.0.0 of the missing.fixture workload can't be read (No package folder found at ");
        services.Where(d => d.ServiceType == typeof(WorkloadInfo)).Select(d => ((WorkloadInfo)d.ImplementationInstance!).PackageId).Should().Equal("withcommand.fixture");
        marker.Writes.Should().Be(0);
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task CreateHostAsync_DamagedRidPackage_GivesTheReinstallCommandForThePointerFromItsSource()
    {
        string runtimeIdentifier = new WorkloadRuntimeIdentifierProvider().Current;
        string packageId = $"withcommand.fixture.{runtimeIdentifier}";
        const string packageSource = "https://contoso.example/v3/index.json";
        StageFixtureWorkload(packageId, "1.0.0", CommandWorkloadType);
        WriteManifest(packageId, "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, packageType: WorkloadPackageTypes.RuntimeIdentifierPackage);
        await new WorkloadStore(new WorkloadPathsOptions(_home)).SaveWorkloadAsync(new WorkloadEntry
        {
            PackageId = packageId,
            PackageVersion = "1.0.0",
            RuntimeIdentifier = runtimeIdentifier,
            IsImplicitlyInstalled = true,
            Source = packageSource,
            LogicalPackage = new LogicalPackage { PackageId = "withcommand.fixture", PackageVersion = "1.0.0", Aliases = ["fixture"], Source = packageSource },
            EntryPoint = new() { AssemblyPath = FixtureAssembly, Type = CommandWorkloadType },
        }, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, "1.0.0"), WorkloadMetadataReader.MetadataFileName));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain(l => l.StartsWith($"WARNING: Version 1.0.0 of the {packageId} workload can't be read (No workload.json found in ", StringComparison.Ordinal)
            && l.EndsWith("), so it wasn't loaded. Reinstall it with the command below.", StringComparison.Ordinal));
        ShouldPrintRepairCommand(interaction, $"func workload install withcommand.fixture --version 1.0.0 --exact --force --source {packageSource}");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task CreateHostAsync_NewestVersionIncompatible_OlderCompatibleVersionLoads()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        StageFixtureWorkload("withcommand.fixture", "2.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType), ("withcommand.fixture", "2.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        WriteManifest("withcommand.fixture", "2.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        host.Services.GetRequiredService<IWorkloadProvider>().GetWorkloads().Should().ContainSingle().Which.PackageVersion.Should().Be("1.0.0");
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal), "a usable version replaced the skipped one, so every command would otherwise repeat the warning");
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.PackageVersion.Should().Be("2.0.0");
    }
    [Fact]
    public async Task CreateHostAsync_WorkloadBuiltForADifferentCli_IsSkippedWithCompatibilityMessageInsteadOfCrashing()
    {
        StageFixtureWorkload("mismatch.fixture", "1.5.0", BinaryMismatchWorkloadType);
        WriteRegistry(("mismatch.fixture", "1.5.0", BinaryMismatchWorkloadType));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "version", StringComparison.OrdinalIgnoreCase));
        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:", StringComparison.Ordinal)
            && l.Contains("mismatch.fixture 1.5.0 was built for a different version of the Azure Functions CLI than ", StringComparison.Ordinal)
            && l.Contains("Update the CLI, or run func workload update mismatch.fixture.", StringComparison.Ordinal));
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.PackageVersion.Should().Be("1.5.0");
    }

    [Fact]
    public async Task CreateHostAsync_TypeLoadFailureWithNoMessage_NamesTheExceptionInsteadOfEmptyParentheses()
    {
        StageFixtureWorkload("mismatch.fixture", "1.5.0", UnnamedTypeLoadWorkloadType);
        WriteRegistry(("mismatch.fixture", "1.5.0", UnnamedTypeLoadWorkloadType));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:", StringComparison.Ordinal) && l.Contains("can't run (TypeLoadException). Update the CLI", StringComparison.Ordinal));
        interaction.Lines.Should().NotContain(l => l.Contains("()", StringComparison.Ordinal));
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.Reason.Should().EndWith("can't run (TypeLoadException)");
    }

    [Fact]
    public async Task CreateHostAsync_ManifestCannotBeRead_StillLoadsTheWorkload()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        string manifest = Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), WorkloadMetadataReader.MetadataFileName);
        var interaction = new TestInteractionService();

        IHost host;
        using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            host = await StartHostAsync(interaction);
        }

        using (host)
        {
            Parser.CreateCommand(host.Services).Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
            host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().BeEmpty();
        }

        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a manifest the CLI couldn't read is not a clean check");
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("1.0")]
    public async Task CreateHostAsync_NuspecCannotBeRead_IsSkippedUntilItCanBeRead(string contract)
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract);
        string nuspec = Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), "withcommand.fixture.nuspec");
        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);
        var locked = new TestInteractionService();

        IHost host;
        using (new FileStream(nuspec, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            host = await StartHostAsync(locked);
        }

        using (host)
        {
            Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        }

        locked.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle().Which.Should()
            .StartWith("WARNING: Version 1.0.0 of the withcommand.fixture workload's package details couldn't be read (")
            .And.EndWith("), so it wasn't loaded. Close any program that's using the file or restore read access, then run the command again.");
        File.Exists(marker).Should().BeFalse("a package whose contract couldn't be read is not a clean check");

        var released = new TestInteractionService();
        using IHost next = await StartHostAsync(released);

        bool loads = contract == "1.0";
        Parser.CreateCommand(next.Services).Subcommands.Any(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal)).Should().Be(loads);
        if (loads)
        {
            released.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
            File.ReadAllText(marker).Should().Be(CurrentMarkerContent());
        }
        else
        {
            released.Lines.Should().Contain("WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.");
            File.Exists(marker).Should().BeFalse("a skipped package is not a clean check");
        }
    }

    [Fact]
    public async Task RegisterWorkloads_NuspecLockedBeforeItsSecondRead_IsSkippedAsUnreadableAndRecordsNoMarker()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string nuspec = Path.Combine(paths.GetInstallDirectory("withcommand.fixture", "1.0.0"), "withcommand.fixture.nuspec");
        FileStream? held = null;
        var reader = new PackageChangingReader(() => held = new FileStream(nuspec, FileMode.Open, FileAccess.Read, FileShare.None));
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        try
        {
            await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);
        }
        finally
        {
            held?.Dispose();
        }

        reader.ContractReads.Should().Be(2);
        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo), "the contract couldn't be read the second time");
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle().Which.Should()
            .StartWith("WARNING: Version 1.0.0 of the withcommand.fixture workload's package details couldn't be read (")
            .And.EndWith("), so it wasn't loaded. Close any program that's using the file or restore read access, then run the command again.");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a contract the CLI couldn't read is not a clean check");
    }

    [Theory]
    [InlineData("1.1", false)]
    [InlineData("", true)]
    public async Task RegisterWorkloads_ContractChangesBeforeItsSecondRead_DecidesOnTheNewContractAndRecordsNoMarker(string contract, bool loads)
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        var reader = new PackageChangingReader(() => WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract));
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        reader.ContractReads.Should().Be(2);
        services.Any(d => d.ServiceType == typeof(WorkloadInfo)).Should().Be(loads);
        if (loads)
        {
            interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        }
        else
        {
            interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().Equal("WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.");
        }

        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("the check saw two different contracts");
    }

    [Fact]
    public async Task CreateHostAsync_MalformedNuspec_IsSkippedAsDamagedAndRecordsNoMarker()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        File.WriteAllText(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), "withcommand.fixture.nuspec"), "<package><metadata>");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (Failed to read ", StringComparison.Ordinal)
            && l.EndsWith("), so it wasn't loaded. Reinstall it with the command below.", StringComparison.Ordinal));
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("1.0")]
    public async Task CreateHostAsync_PhysicalMetaPackage_IsCheckedLikeAnyOtherPackageAndActivatesNothing(string contract)
    {
        WriteRegistry(("meta.fixture", "1.0.0", null, WorkloadKind.Meta));
        string directory = new WorkloadPathsOptions(_home).GetInstallDirectory("meta.fixture", "1.0.0");
        Directory.CreateDirectory(directory);
        WriteManifest("meta.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract);
        File.WriteAllText(Path.Combine(directory, WorkloadMetadataReader.MetadataFileName), $$"""{ "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}", "kind": "meta" }""");
        string marker = Path.Combine(_home, WorkloadCheckMarker.FileName);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        host.Services.GetServices<WorkloadInfo>().Should().BeEmpty("a meta package has no payload, and nothing is activated through it");
        if (contract == "1.1")
        {
            interaction.Lines.Should().Contain("WARNING: Version 1.0.0 of the meta.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall meta.fixture, then func workload install meta.fixture.");
            host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.PackageId.Should().Be("meta.fixture");
            File.Exists(marker).Should().BeFalse("a skipped package is not a clean check");
        }
        else
        {
            interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
            File.ReadAllText(marker).Should().Be(CurrentMarkerContent());
        }
    }

    [Fact]
    public async Task CreateHostAsync_PayloadFreeMetaRecord_IsNotReadAndAllowsACleanCheck()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WorkloadRegistry registry = new()
        {
            Workloads = [new WorkloadEntry { PackageId = "withcommand.fixture", PackageVersion = "1.0.0", Source = Constants.DefaultNuGetSource.Url, EntryPoint = new() { AssemblyPath = FixtureAssembly, Type = CommandWorkloadType } }],
            Metas = [new MetaEntry { PackageId = "meta.record", PackageVersion = "1.0.0", Members = [new MetaMember { PackageId = "withcommand.fixture", PackageVersion = "1.0.0" }] }],
        };
        Directory.CreateDirectory(_home);
        File.WriteAllText(Path.Combine(_home, WorkloadPathsOptions.WorkloadRegistryFileName), JsonSerializer.Serialize(registry, WorkloadJsonContext.Default.WorkloadRegistry));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Directory.Exists(new WorkloadPathsOptions(_home).GetInstallDirectory("meta.record", "1.0.0")).Should().BeFalse();
        Parser.CreateCommand(host.Services).Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent());
    }

    [Fact]
    public async Task CreateHostAsync_DamagedManifest_IsSkippedWithReinstallGuidance()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        File.WriteAllText(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), WorkloadMetadataReader.MetadataFileName), "{ not json");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:", StringComparison.Ordinal)
            && l.Contains("Version 1.0.0 of the withcommand.fixture workload can't be read (", StringComparison.Ordinal)
            && l.EndsWith("), so it wasn't loaded. Reinstall it with the command below.", StringComparison.Ordinal)
            && !l.Contains("Update the CLI", StringComparison.Ordinal));
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task CreateHostAsync_NewerContractWithAnUnreadableManifest_IsSkippedAsNeedingANewerCli()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        File.WriteAllText(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), WorkloadMetadataReader.MetadataFileName), "{ written for a newer CLI");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain("WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.");
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.Reason.Should().Be("requires a newer version of the Azure Functions CLI");
    }

    [Fact]
    public async Task CreateHostAsync_MissingNuspec_IsSkippedAsDamagedAndRecordsNoMarker()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: null);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (No .nuspec found in ", StringComparison.Ordinal)
            && l.EndsWith("), so it wasn't loaded. Reinstall it with the command below.", StringComparison.Ordinal));
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateHostAsync_NewerContractWithoutAManifest_IsSkippedAsNeedingANewerCliAndRecordsNoMarker(bool ridPackage)
    {
        string runtimeIdentifier = new WorkloadRuntimeIdentifierProvider().Current;
        string packageId = ridPackage ? $"withcommand.fixture.{runtimeIdentifier}" : "withcommand.fixture";
        StageFixtureWorkload(packageId, "1.0.0", CommandWorkloadType);
        await new WorkloadStore(new WorkloadPathsOptions(_home)).SaveWorkloadAsync(new WorkloadEntry
        {
            PackageId = packageId,
            PackageVersion = "1.0.0",
            RuntimeIdentifier = ridPackage ? runtimeIdentifier : null,
            LogicalPackage = ridPackage ? new LogicalPackage { PackageId = "withcommand.fixture", PackageVersion = "1.0.0", Aliases = ["fixture"] } : null,
            EntryPoint = new() { AssemblyPath = FixtureAssembly, Type = CommandWorkloadType },
        }, TestContext.Current.CancellationToken);
        WriteManifest(packageId, "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1", ridPackage ? WorkloadPackageTypes.RuntimeIdentifierPackage : WorkloadPackageTypes.Workload);
        File.Delete(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, "1.0.0"), WorkloadMetadataReader.MetadataFileName));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        string updateId = ridPackage ? "fixture" : "withcommand.fixture";
        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain($"WARNING: Version 1.0.0 of the {packageId} workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall {updateId}, then func workload install {updateId}.");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a skipped package is not a clean check");
    }

    [Fact]
    public async Task CreateHostAsync_MissingManifest_IsSkippedAsDamagedAndRecordsNoMarker()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        File.Delete(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), WorkloadMetadataReader.MetadataFileName));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (No workload.json found in ", StringComparison.Ordinal)
            && l.EndsWith("), so it wasn't loaded. Reinstall it with the command below.", StringComparison.Ordinal));
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task RegisterWorkloads_DamagedPackage_PrintsTheRepairCommandAloneOnOneUnwrappedStderrLine()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        File.Delete(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0"), WorkloadMetadataReader.MetadataFileName));
        using var stdout = new BufferedConsole(interactive: false, ansi: false, noColor: true);
        using var stderr = new BufferedConsole(interactive: false, ansi: false, noColor: true);
        stderr.Profile.Width = 40;
        var interaction = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);

        await WorkloadRegistration.RegisterWorkloadsAsync(new ServiceCollection(), new WorkloadPathsOptions(_home), interaction, TestContext.Current.CancellationToken);

        stdout.Output.Should().BeEmpty();
        string[] lines = stderr.Output.Split(Environment.NewLine);
        lines.Length.Should().BeGreaterThan(4, "the warning wraps at the console width");
        lines[^3].TrimEnd().Should().EndWith("command below.");
        lines[^2].Should().Be("func workload install withcommand.fixture --version 1.0.0 --exact --force");
        lines[^1].Should().BeEmpty();
    }

    [Fact]
    public async Task CreateHostAsync_MissingPackageFolder_IsSkippedAsDamagedAndRecordsNoMarker()
    {
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        string packageRoot = new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Be($"WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (No package folder found at '{packageRoot}'), so it wasn't loaded. Reinstall it with the command below.");
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task RegisterWorkloads_PackageReplacedDuringTheCheck_WaitsForTheReplacementAndRecordsACleanMarker()
    {
        var token = TestContext.Current.CancellationToken;
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        Task? replacement = null;
        var reader = new PackageChangingReader(() =>
        {
            // Another CLI process takes the registry lock and moves the folder aside just before the check reads it, then
            // puts the new copy in place and releases the lock.
            var held = new FileStream(paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var otherProcess = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths));
            string asidePath = otherProcess.MoveAside(installPath)!;
            replacement = Task.Run(async () =>
            {
                await Task.Delay(300, token);
                CopyDirectory(asidePath, installPath);
                otherProcess.Complete(installPath);
                held.Dispose();
            }, token);
        }, beforeRead: 1);
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), token);
        await replacement!;

        reader.ContractReads.Should().Be(3, "the package was read once while it was moved aside, then again after the replacement");
        services.Should().Contain(d => d.ServiceType == typeof(WorkloadInfo));
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent());
    }

    [Fact]
    public async Task RegisterWorkloads_PackageFolderMissingWithAPendingReplacement_ChecksOnceMoreAndStillReportsDamage()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string packageRoot = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        string replacing = Path.Combine(Path.GetDirectoryName(packageRoot)!, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0");
        var reader = new PackageChangingReader(() =>
        {
            // A replacement that stopped after moving the folder aside, and whose aside copy is gone as well.
            Directory.Delete(packageRoot, recursive: true);
            File.WriteAllText(replacing, "1.0.0" + WorkloadDirectoryReplacer.AsideSeparator + new string('0', 32));
        }, beforeRead: 1);
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        reader.ContractReads.Should().Be(2, "the package was read once more after recovery");
        File.Exists(replacing).Should().BeFalse("recovery cleared the replacement it couldn't restore");
        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Be($"WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (No package folder found at '{packageRoot}'), so it wasn't loaded. Reinstall it with the command below.");
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a damaged package is not a clean check");
    }

    [Fact]
    public async Task RegisterWorkloads_NuspecUnreadableWithAPendingReplacement_IsNotRetriedAndFailsClosed()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string packageRoot = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        FileStream? held = null;
        var reader = new PackageChangingReader(() =>
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(packageRoot)!, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0"), string.Empty);
            held = new FileStream(Path.Combine(packageRoot, "withcommand.fixture.nuspec"), FileMode.Open, FileAccess.Read, FileShare.None);
        }, beforeRead: 1);
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        try
        {
            await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);
        }
        finally
        {
            held?.Dispose();
        }

        reader.ContractReads.Should().Be(1);
        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle().Which.Should()
            .StartWith("WARNING: Version 1.0.0 of the withcommand.fixture workload's package details couldn't be read (");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Fact]
    public async Task RegisterWorkloads_ReplacementStillPendingAfterTheWait_SkipsItAsBeingUpdatedAndRecordsNoMarker()
    {
        var token = TestContext.Current.CancellationToken;
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        await WorkloadRegistration.RegisterWorkloadsAsync(new ServiceCollection(), paths, new TestInteractionService(), token);
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeTrue("the store was checked clean before the replacement started");
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        // Another CLI holds the registry lock past both waits with the folder still moved aside.
        using (new FileStream(paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)).MoveAside(installPath);

            await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, token);
        }

        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle().Which.Should()
            .Be("WARNING: Version 1.0.0 of the withcommand.fixture workload is being updated by another command, so it wasn't loaded. Wait for that command to finish, then run this command again.");
        interaction.Lines.Should().NotContain(l => l.Contains("func workload install", StringComparison.Ordinal), "the package isn't damaged");
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle()
            .Which.Reason.Should().Be(WorkloadCompatibilityMessages.BeingUpdatedReason);
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Fact]
    public async Task RegisterWorkloads_NewCopyInPlaceWhileItsReplacementIsPending_RecordsNoMarkerSoARollbackIsCheckedNext()
    {
        var token = TestContext.Current.CancellationToken;
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        string healthy = Path.Combine(_home, "healthy-copy");
        CopyDirectory(installPath, healthy);
        File.Delete(Path.Combine(installPath, WorkloadMetadataReader.MetadataFileName));
        var otherProcess = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths));
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        // A forced reinstall of the damaged copy has its new copy in place but hasn't recorded it when startup's wait ends,
        // then rolls back to the damaged copy without changing workloads.json.
        using (new FileStream(paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            string asidePath = otherProcess.MoveAside(installPath)!;
            CopyDirectory(healthy, installPath);

            await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, token);

            services.Should().Contain(d => d.ServiceType == typeof(WorkloadInfo));
            interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
            File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("the replacement can still roll back to a copy this check didn't read");
            otherProcess.Restore(installPath, asidePath);
        }

        var next = new TestInteractionService();
        await WorkloadRegistration.RegisterWorkloadsAsync(new ServiceCollection(), paths, next, token);

        next.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().ContainSingle().Which.Should()
            .StartWith("WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (");
        ShouldPrintRepairCommand(next, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
    }

    [Fact]
    public async Task RegisterWorkloads_RecoveryRestoresAPayload_RechecksEvenWhenTheMarkerStillMatches()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");

        // A CLI exited after moving the folder aside; the copy recovery puts back has no workload.json, and the marker it
        // vouched for couldn't be deleted.
        string asidePath = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)).MoveAside(installPath)!;
        File.Delete(Path.Combine(asidePath, WorkloadMetadataReader.MetadataFileName));
        IWorkloadCheckMarker marker = Substitute.For<IWorkloadCheckMarker>();
        marker.Matches(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), marker, new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        services.Should().NotContain(d => d.ServiceType == typeof(WorkloadInfo));
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        marker.DidNotReceive().Write(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task RegisterWorkloads_ReplacementStartsBeforeThePackageIsRead_RecordsNoMarkerWhileItIsPending()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");

        // After startup recovery found nothing to wait for, another CLI moves the folder aside and puts its new copy in place.
        var marker = new StoreChangingMarker(new WorkloadCheckMarker(paths), () =>
        {
            string asidePath = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)).MoveAside(installPath)!;
            CopyDirectory(asidePath, installPath);
        });
        var interaction = new TestInteractionService();
        var services = new ServiceCollection();

        await WorkloadRegistration.RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), marker, new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        services.Should().Contain(d => d.ServiceType == typeof(WorkloadInfo));
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        marker.Writes.Should().Be(0);
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Fact]
    public async Task RegisterWorkloads_PackageSwappedAndRestoredDuringItsRead_RecordsNoMarker()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        string installPath = paths.GetInstallDirectory("withcommand.fixture", "1.0.0");
        string healthy = Path.Combine(_home, "healthy-copy");
        CopyDirectory(installPath, healthy);
        File.Delete(Path.Combine(installPath, WorkloadMetadataReader.MetadataFileName));
        var otherProcess = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths));
        string? asidePath = null;

        // A forced reinstall puts its new copy in place just before the check reads workload.json, then rolls back to the
        // damaged copy before the check finishes; the restored folder carries its original timestamps.
        var reader = new ContractReadHookReader(read =>
        {
            if (read == 1)
            {
                asidePath = otherProcess.MoveAside(installPath)!;
                CopyDirectory(healthy, installPath);
            }
            else if (read == 2)
            {
                otherProcess.Restore(installPath, asidePath!);
            }
        });
        var interaction = new TestInteractionService();

        await WorkloadRegistration.RegisterWorkloadsAsync(new ServiceCollection(), paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), reader, new WorkloadRuntimeIdentifierProvider(), TestContext.Current.CancellationToken);

        File.Exists(Path.Combine(installPath, WorkloadMetadataReader.MetadataFileName)).Should().BeFalse("the damaged copy is back");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("the check read a copy that's gone");
    }

    [Theory]
    [InlineData("0.0")]
    [InlineData("")]
    public async Task CreateHostAsync_WorkloadBuiltBeforeTheContract_IsSkippedAsBuiltForAnOlderCli(string contract)
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0-rc.2", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0-rc.2", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0-rc.2", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract);
        WriteEntryAssembly("withcommand.fixture", "1.0.0-rc.2", contract: null);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().Equal(
            "WARNING: Version 1.0.0-rc.2 of the withcommand.fixture workload was built for an older version of the Azure Functions CLI, so it wasn't loaded. Run func workload update withcommand.fixture.");
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.Reason.Should().Be("was built for an older version of the Azure Functions CLI");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Theory]
    [InlineData("1.1", "WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.")]
    [InlineData(null, "WARNING: Version 1.0.0 of the withcommand.fixture workload was built for an older version of the Azure Functions CLI, so it wasn't loaded. Run func workload update withcommand.fixture.")]
    public async Task CreateHostAsync_RecheckFindsAnAssemblyContractThisCliRefuses_SkipsItWithoutLoading(string? assemblyContract, string expectedWarning)
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteEntryAssembly("withcommand.fixture", "1.0.0", assemblyContract);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().Equal(expectedWarning);
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.PackageId.Should().Be("withcommand.fixture");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("a skipped workload is not a clean check");
    }

    [Fact]
    public async Task CreateHostAsync_AssemblyContractDiffersFromThePackage_IsSkippedAsDamaged()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: string.Empty);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().Contain("WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (its assembly declares workload contract 1.0, but its package declares 0.0), so it wasn't loaded. Reinstall it with the command below.");
        ShouldPrintRepairCommand(interaction, "func workload install withcommand.fixture --version 1.0.0 --exact --force");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Fact]
    public async Task CreateHostAsync_EntryAssemblyMissing_IsSkippedAsDamaged()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        string packageRoot = new WorkloadPathsOptions(_home).GetInstallDirectory("withcommand.fixture", "1.0.0");
        File.Delete(Path.Combine(packageRoot, "tools", "any", FixtureAssembly));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        interaction.Lines.Should().Contain($"WARNING: Version 1.0.0 of the withcommand.fixture workload can't be read (No entry assembly '{FixtureAssembly}' found in '{packageRoot}'), so it wasn't loaded. Reinstall it with the command below.");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse();
    }

    [Theory]
    [InlineData("1.1", "WARNING: Version 1.0.0 of the withcommand.fixture workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall withcommand.fixture, then func workload install withcommand.fixture.")]
    [InlineData(null, "WARNING: Version 1.0.0 of the withcommand.fixture workload was built for an older version of the Azure Functions CLI, so it wasn't loaded. Run func workload update withcommand.fixture.")]
    public async Task CreateHostAsync_AssemblyChangedAfterACleanCheck_IsRefusedAtLoadAndTheMarkerDeleted(string? assemblyContract, string expectedWarning)
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));
        File.WriteAllText(Path.Combine(_home, WorkloadCheckMarker.FileName), CurrentMarkerContent());
        WriteEntryAssembly("withcommand.fixture", "1.0.0", assemblyContract);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Should().Equal(expectedWarning);
        host.Services.GetRequiredService<IncompatibleWorkloads>().Workloads.Should().ContainSingle().Which.PackageId.Should().Be("withcommand.fixture");
        File.Exists(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().BeFalse("the next command rechecks every package");
    }

    [Fact]
    public async Task CreateHostAsync_ContentPackageWithAnAssemblyWithoutAContract_LoadsWithACleanCheck()
    {
        StageContentPackage("content.fixture", "1.0.0");
        TestWorkloadAssembly.Write(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory("content.fixture", "1.0.0"), "tools", "any", "Host.dll"), contract: null);
        WriteRegistry(("content.fixture", "1.0.0", null, WorkloadKind.Content));
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        host.Services.GetServices<WorkloadInfo>().Should().ContainSingle(w => w.PackageId == "content.fixture");
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be(CurrentMarkerContent());
    }

    [Fact]
    public async Task CreateHostAsync_ReadingWorkloadManifests_MakesNoNetworkCalls()
    {
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        StageFixtureWorkload("withcommand.fixture", "2.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType), ("withcommand.fixture", "2.0.0", CommandWorkloadType));
        WriteManifest("withcommand.fixture", "1.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        WriteManifest("withcommand.fixture", "2.0.0", WorkloadManifestSchema.PackageManifestV1Schema, string.Empty, contract: "1.1");
        using var root = new Activity(nameof(CreateHostAsync_ReadingWorkloadManifests_MakesNoNetworkCalls));
        root.Start();
        List<string> networkActivities = [];
        using var listener = new ActivityListener
        {
            // HttpClient, DNS and socket activities; matched by trace so parallel tests don't interfere.
            ShouldListenTo = source => source.Name.StartsWith("System.Net.", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.TraceId == root.TraceId)
                {
                    lock (networkActivities)
                    {
                        networkActivities.Add($"{activity.Source.Name}: {activity.DisplayName}");
                    }
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        Parser.CreateCommand(host.Services);

        host.Services.GetRequiredService<IWorkloadProvider>().GetWorkloads().Should().ContainSingle().Which.PackageVersion.Should().Be("1.0.0");
        lock (networkActivities)
        {
            networkActivities.Should().BeEmpty("startup reads installed manifests only and never contacts a package source");
        }
    }

    [Fact]
    public async Task CreateHostAsync_WhenWorkloadConfigureThrows_WarnsAndContinues()
    {
        StageFixtureWorkload("throwing.fixture", "1.0.0", ThrowingWorkloadType);
        WriteRegistry(("throwing.fixture", "1.0.0", ThrowingWorkloadType));

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:", StringComparison.Ordinal)
                 && l.Contains("throwing.fixture@1.0.0", StringComparison.Ordinal)
                 && l.Contains("Boom from ThrowingWorkload", StringComparison.Ordinal));

        // Built-ins must still be there: a single misbehaving workload cannot brick the CLI.
        rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "version", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateHostAsync_WithEmptyHome_LoadsHostWithoutWorkloadCommands()
    {
        Directory.CreateDirectory(_home);
        // No workloads.json written: WorkloadStore returns an empty list.

        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);
        var rootCommand = Parser.CreateCommand(host.Services);

        var workloads = host.Services.GetRequiredService<IWorkloadProvider>().GetWorkloads();
        workloads.Should().BeEmpty();
        rootCommand.Subcommands.Should().NotContain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));
        interaction.Lines.Should().NotContain(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateHostAsync_IgnoresWorkloadsHomeFromIConfiguration()
    {
        // Stage a workload at the override home so it should load.
        StageFixtureWorkload("withcommand.fixture", "1.0.0", CommandWorkloadType);
        WriteRegistry(("withcommand.fixture", "1.0.0", CommandWorkloadType));

        // Point IConfiguration at a *different* directory. If a future
        // change ever rewires WorkloadPathsOptions to honour IConfiguration,
        // the loader would look here instead and the workload command would
        // be missing.
        var configHome = Path.Combine(Path.GetTempPath(), "func-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configHome);

        try
        {
            var interaction = new TestInteractionService();
            HostApplicationBuilder builder = CreateBuilderWithHome(interaction, _home);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workloads:Home"] = configHome,
            });

            await builder.RegisterWorkloadsAsync(cancellationToken: TestContext.Current.CancellationToken);
            using IHost host = builder.Build();
            await host.StartAsync(TestContext.Current.CancellationToken);

            var rootCommand = Parser.CreateCommand(host.Services);

            // The registered WorkloadPathsOptions wins: the staged workload's command is present.
            rootCommand.Subcommands.Should().Contain(c => string.Equals(c.Name, "hello-from-workload", StringComparison.Ordinal));

            // And the bound IWorkloadPaths reflects the override, not IConfiguration.
            var paths = host.Services.GetRequiredService<IWorkloadPaths>();
            paths.Home.Should().Be(Path.GetFullPath(_home));
        }
        finally
        {
            if (Directory.Exists(configHome))
            {
                try
                {
                    Directory.Delete(configHome, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }
    }

    // The damage warning points to the command, which follows on its own stderr line, unwrapped and with nothing after it.
    private static void ShouldPrintRepairCommand(TestInteractionService interaction, string command)
    {
        int warning = interaction.Lines.ToList().FindIndex(l => l.StartsWith("WARNING:", StringComparison.Ordinal) && l.Contains("Reinstall it with the command below.", StringComparison.Ordinal));
        warning.Should().BeGreaterThanOrEqualTo(0);
        interaction.Lines.Should().HaveCountGreaterThan(warning + 1);
        interaction.Lines[warning + 1].Should().Be($"STDERR: {command}");
    }

    private string CurrentMarkerContent()
        => $"{AssemblyCliVersionProvider.Instance.InformationalVersion}\n{new WorkloadRuntimeIdentifierProvider().Current}\n{new WorkloadStore(new WorkloadPathsOptions(_home)).ReadFingerprint()}\n";

    /// <summary>
    /// Builds a host with a pre-registered <see cref="WorkloadPathsOptions"/>
    /// pointing at <paramref name="home"/>, so tests can redirect the
    /// workload root without mutating the real process environment (which
    /// would leak across parallel xUnit runs).
    /// </summary>
    private static HostApplicationBuilder CreateBuilderWithHome(TestInteractionService interaction, string home)
    {
        HostApplicationBuilder builder = CliHostFactory.CreateBuilder(interaction);

        // RegisterWorkloadsAsync's descriptor scan picks up this
        // ImplementationInstance and skips constructing a default
        // WorkloadPathsOptions (which would read the real env var).
        builder.Services.AddSingleton(new WorkloadPathsOptions(home));
        return builder;
    }

    /// <summary>
    /// Mirrors the production boot sequence in Program.cs: build, register
    /// workloads (which reads the substituted workload home), build, start.
    /// </summary>
    private async Task<IHost> StartHostAsync(TestInteractionService interaction)
    {
        HostApplicationBuilder builder = CreateBuilderWithHome(interaction, _home);

        await builder.RegisterWorkloadsAsync();
        IHost host = builder.Build();
        await host.StartAsync();
        return host;
    }

    /// <summary>
    /// Lays out one installed workload package the way install leaves it: the runtime payload at
    /// <c>&lt;Home&gt;/workloads/&lt;pkg&gt;/&lt;ver&gt;/tools/any/</c>, copied from where the test build's
    /// <c>LayoutFixtureWorkloadsForTests</c> target staged it, plus a v1 <c>workload.json</c> and a contract <c>1.0</c>
    /// <c>.nuspec</c> at the package root.
    /// </summary>
    private void StageFixtureWorkload(string packageId, string version, string typeName)
    {
        // typeName is unused at the filesystem layer; it lives in the registry entry
        // (see WriteRegistry). It's a method parameter purely for callsite readability.
        _ = typeName;
        var installDir = Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, version), "tools", "any");
        Directory.CreateDirectory(installDir);

        var stagedFixtureRoot = Path.Combine(AppContext.BaseDirectory, "tools", "any");
        foreach (var file in Directory.EnumerateFiles(stagedFixtureRoot))
        {
            var dest = Path.Combine(installDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }

        WriteManifest(packageId, version, WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
    }

    /// <summary>
    /// Lays out one installed content package: a v1 <c>workload.json</c> of kind <c>content</c> and a contract <c>1.0</c>
    /// <c>.nuspec</c>.
    /// </summary>
    private void StageContentPackage(string packageId, string version)
    {
        string directory = new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, version);
        Directory.CreateDirectory(Path.Combine(directory, "tools", "any"));
        WriteManifest(packageId, version, WorkloadManifestSchema.PackageManifestV1Schema, string.Empty);
        File.WriteAllText(Path.Combine(directory, WorkloadMetadataReader.MetadataFileName), $$"""{ "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}", "kind": "content" }""");
    }

    // Replaces a staged fixture's entry assembly with one that declares contract, or none when it's null; nothing loads it.
    private void WriteEntryAssembly(string packageId, string version, string? contract)
        => TestWorkloadAssembly.Write(Path.Combine(new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, version), "tools", "any", FixtureAssembly), contract);

    // contract: the package type version; empty writes the type without a version, as RC1 and RC2 packages do; null removes the .nuspec.
    private void WriteManifest(string packageId, string version, string schema, string extraProperties, string? contract = "1.0", string packageType = WorkloadPackageTypes.Workload)
    {
        string directory = new WorkloadPathsOptions(_home).GetInstallDirectory(packageId, version);
        File.WriteAllText(
            Path.Combine(directory, WorkloadMetadataReader.MetadataFileName),
            $$"""
            {
              "$schema": "{{schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "{{FixtureAssembly}}", "type": "{{CommandWorkloadType}}" }{{extraProperties}}
            }
            """);
        string nuspec = Path.Combine(directory, $"{packageId}.nuspec");
        if (contract is null)
        {
            File.Delete(nuspec);
        }
        else
        {
            string versionAttribute = contract.Length == 0 ? string.Empty : $" version=\"{contract}\"";
            File.WriteAllText(nuspec, $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{packageId}</id>
                    <version>{version}</version>
                    <authors>test</authors>
                    <description>Fixture.</description>
                    <packageTypes><packageType name="{packageType}"{versionAttribute} /></packageTypes>
                  </metadata>
                </package>
                """);
        }
    }
    private void WriteRegistry(params (string PackageId, string Version, string TypeName)[] entries)
        => WriteRegistry([.. entries.Select(e => (
            e.PackageId,
            e.Version,
            TypeName: (string?)e.TypeName,
            Kind: WorkloadKind.Workload))]);

    private async Task StageWorkloadAsync(string id, string type, StackDescriptor? stack, CancellationToken cancellationToken)
    {
        StageFixtureWorkload(id, "1.0.0", type);
        var store = new WorkloadStore(new WorkloadPathsOptions(_home));
        await store.SaveWorkloadAsync(new WorkloadEntry
        {
            PackageId = id,
            PackageVersion = "1.0.0",
            DisplayName = "Package title",
            Description = "Package description",
            Stack = stack,
            EntryPoint = new() { AssemblyPath = FixtureAssembly, Type = type },
        }, cancellationToken);
    }

    private void WriteRegistry(params (string PackageId, string Version, string? TypeName, WorkloadKind Kind)[] entries)
    {
        WorkloadRegistry registry = new()
        {
            Workloads = [.. entries.Select(e => new WorkloadEntry
            {
                PackageId = e.PackageId,
                PackageVersion = e.Version,
                Aliases = [],
                Kind = e.Kind,
                Source = Constants.DefaultNuGetSource.Url,
                EntryPoint = e.TypeName is null
                    ? null
                    : new EntryPointSpec
                {
                    AssemblyPath = FixtureAssembly,
                    Type = e.TypeName,
                },
            })],
        };

        Directory.CreateDirectory(_home);
        string json = JsonSerializer.Serialize(registry, WorkloadJsonContext.Default.WorkloadRegistry);
        File.WriteAllText(Path.Combine(_home, WorkloadPathsOptions.WorkloadRegistryFileName), json);
    }

    private void WriteRegistryWithRuntimeIdentifier(string packageId, string version, string typeName, string runtimeIdentifier)
    {
        WorkloadRegistry registry = new()
        {
            Workloads =
            [
                new WorkloadEntry
                {
                    PackageId = packageId,
                    PackageVersion = version,
                    RuntimeIdentifier = runtimeIdentifier,
                    Aliases = [],
                    Kind = WorkloadKind.Workload,
                    EntryPoint = new EntryPointSpec
                    {
                        AssemblyPath = FixtureAssembly,
                        Type = typeName,
                    },
                },
            ],
        };

        Directory.CreateDirectory(_home);
        string json = JsonSerializer.Serialize(registry, WorkloadJsonContext.Default.WorkloadRegistry);
        File.WriteAllText(Path.Combine(_home, WorkloadPathsOptions.WorkloadRegistryFileName), json);
    }

    /// <summary>
    /// Changes the store after startup read the registry and before it checks the packages, as another CLI writing at that
    /// moment would.
    /// </summary>
    private sealed class StoreChangingMarker(IWorkloadCheckMarker inner, Action changeStore) : IWorkloadCheckMarker
    {
        public int Writes { get; private set; }

        public bool Matches(string cliVersion, string runtimeIdentifier, string storeFingerprint)
        {
            changeStore();
            return inner.Matches(cliVersion, runtimeIdentifier, storeFingerprint);
        }

        public void Write(string cliVersion, string runtimeIdentifier, string storeFingerprint)
        {
            Writes++;
            inner.Write(cliVersion, runtimeIdentifier, storeFingerprint);
        }

        public void Clear() => inner.Clear();
    }

    private sealed class FixedRuntimeIdentifier(string current) : IWorkloadRuntimeIdentifierProvider
    {
        public string Current => current;
    }

    /// <summary>
    /// Runs <paramref name="changePackage"/> just before the check reads a package's contract for the
    /// <paramref name="beforeRead"/>th time (by default the second, after <c>workload.json</c>), as a program changing the
    /// package at that moment would.
    /// </summary>
    private sealed class PackageChangingReader(Action changePackage, int beforeRead = 2) : WorkloadMetadataReader
    {
        public int ContractReads { get; private set; }

        public override Version ReadContractVersion(string packageDirectory)
        {
            if (++ContractReads == beforeRead)
            {
                changePackage();
            }

            return base.ReadContractVersion(packageDirectory);
        }
    }

    /// <summary>
    /// Runs <paramref name="beforeRead"/> with the 1-based number of each contract read just before it, so a test can change
    /// the package more than once during the check.
    /// </summary>
    private sealed class ContractReadHookReader(Action<int> beforeRead) : WorkloadMetadataReader
    {
        private int _reads;

        public override Version ReadContractVersion(string packageDirectory)
        {
            beforeRead(++_reads);
            return base.ReadContractVersion(packageDirectory);
        }
    }
}
