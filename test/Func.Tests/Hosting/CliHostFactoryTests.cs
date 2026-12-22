// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;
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
public sealed class CliHostFactoryTests(ITestOutputHelper output) : IDisposable
{
    private const string FixtureAssembly = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.dll";
    private const string CommandWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.StubWorkload";
    private const string StackWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.StackWorkload";
    private const string ThrowingStartOptionsWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.ThrowingStartOptionsWorkload";
    private const string ThrowingWorkloadType = "Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand.ThrowingWorkload";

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
    public void WorkloadContracts_DoNotReferenceHostImplementationLibraries()
    {
        typeof(Workload).Assembly.GetReferencedAssemblies().Should().NotContain(assembly => IsHostImplementation(assembly.Name!));
    }

    [Fact]
    public async Task CreateBuilder_DoesNotExposeHostImplementationTypesAsServices()
    {
        var builder = CreateBuilderWithHome(new TestInteractionService(), _home);
        builder.Services.Select(descriptor => descriptor.ServiceType).Should().NotContain(type => ExposesImplementation(type));

        await builder.RegisterWorkloadsAsync(TestContext.Current.CancellationToken);
        await using var provider = builder.Services.BuildServiceProvider();

        provider.GetRequiredService<ITemplaterFactory>().Should().BeOfType<TemplaterFactory>();
        provider.GetService<Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem.IPhysicalFileSystem>().Should().BeNull();
    }

    private static bool ExposesImplementation(Type type) =>
        IsHostImplementation(type.Assembly.GetName().Name!)
        || type.GetGenericArguments().Any(ExposesImplementation)
        || (type.GetElementType() is Type element && ExposesImplementation(element));

    private static bool IsHostImplementation(string assembly) =>
        assembly is "System.CommandLine" or "Spectre.Console" or "Microsoft.TemplateEngine"
        || assembly.StartsWith("System.CommandLine.", StringComparison.Ordinal)
        || assembly.StartsWith("Spectre.Console.", StringComparison.Ordinal)
        || assembly.StartsWith("Microsoft.TemplateEngine.", StringComparison.Ordinal);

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
    public async Task BuildWithoutWorkloadActivation_ResolvesUninstallWithoutLoadingInstalledWorkload()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, cancellationToken);
        HostApplicationBuilder builder = CreateBuilderWithHome(new TestInteractionService(), _home);

        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(builder);
        await host.StartAsync(cancellationToken);
        var root = Parser.CreateCommand(host.Services);
        var parsed = Parser.Parse(root, ["workload", "uninstall", PackageId]);

        parsed.Errors.Should().BeEmpty();
        parsed.CommandResult.Command.Should().BeOfType<WorkloadUninstallCommand>();
        root.Subcommands.Should().NotContain(command => command.Name == "hello-from-workload");
        (await host.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(cancellationToken))
            .Should().ContainSingle().Which.PackageId.Should().Be(PackageId);
    }

    [Fact]
    public async Task BulkUninstall_RequiresConfirmationThenPurgesAndBecomesANoOp()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var interaction = new TestInteractionService();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));
        string install = paths.GetInstallDirectory(PackageId, "1.0.0");
        IWorkloadStore store = host.Services.GetRequiredService<IWorkloadStore>();

        await FluentActions.Awaiting(() => InvokeBulkUninstallAsync(host, token))
            .Should().ThrowAsync<GracefulException>().WithMessage("*Pass --yes*");
        Directory.Exists(install).Should().BeTrue();
        (await store.GetWorkloadsAsync(token)).Should().ContainSingle();

        (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(0);
        Directory.Exists(install).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(install)!).Should().BeEmpty();
        (await store.GetWorkloadsAsync(token)).Should().BeEmpty();
        interaction.Lines.Should().Contain(l => l.Contains($"'{PackageId}' version '1.0.0'"));

        (await InvokeBulkUninstallAsync(host, token)).Should().Be(0);
        interaction.Lines.Should().Contain("Nothing to uninstall.");
    }

    [Fact]
    public async Task BulkUninstall_ConfirmationRunsWithoutLocksAndPurgesWorkloadsAddedMeanwhile()
    {
        const string First = "first.fixture";
        const string Late = "late.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(First, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var registryLock = new FileWorkloadRegistryLock(paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));
        var store = new WorkloadStore(paths);
        var service = new WorkloadPurgeService(store, paths, registryLock, new WorkloadUsageLock(paths),
            new WorkloadDirectoryReplacer(paths, registryLock));

        WorkloadPurgeStatus status = await service.PurgeAsync(async confirmToken =>
        {
            using (new WorkloadUsageLock(paths).Acquire(exclusive: false))
            {
                await registryLock.RunAsync(async () =>
                {
                    StageFixtureWorkload(Late, "1.0.0", CommandWorkloadType);
                    await store.SaveWorkloadAsync(new WorkloadEntry { PackageId = Late, PackageVersion = "1.0.0" }, confirmToken);
                    return true;
                }, confirmToken);
            }

            return true;
        }, (_, _, error) => error.Should().BeNull(), token);

        status.Should().Be(WorkloadPurgeStatus.Complete);
        (await store.GetWorkloadsAsync(token)).Should().BeEmpty();
        Directory.Exists(paths.GetInstallDirectory(First, "1.0.0")).Should().BeFalse();
        Directory.Exists(paths.GetInstallDirectory(Late, "1.0.0")).Should().BeFalse();
    }

    [Fact]
    public async Task CliInvocation_PurgeWithInstalledWorkloads_RunsWithoutActivationOrLease()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);

        using CliInvocation invocation = await CliInvocation.CreateAsync(new TestInteractionService(), interrupts: null, paths,
            ["workload", "uninstall", "--all", "--yes"], (_, _) => { }, token);

        invocation.Host.Services.GetServices<WorkloadInfo>().Should().BeEmpty("purge must never load the payloads it deletes");
        invocation.ParseResult.CommandResult.Command.Should().BeOfType<WorkloadUninstallCommand>();
        using IDisposable purge = new WorkloadUsageLock(paths).Acquire(exclusive: true);
    }

    [Fact]
    public async Task CliInvocation_WorkloadCommand_ActivatesUnderSharedLease()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        List<Type> builtInCommands = [];

        using CliInvocation invocation = await CliInvocation.CreateAsync(new TestInteractionService(), interrupts: null, paths,
            ["hello-from-workload"], (_, parse) => builtInCommands.Add(parse.CommandResult.Command.GetType()), token);

        builtInCommands.Should().Equal(typeof(FuncRootCommand));
        invocation.ParseResult.CommandResult.Command.Name.Should().Be("hello-from-workload");
        invocation.ParseResult.Errors.Should().BeEmpty();
        Action purge = () => new WorkloadUsageLock(paths).Acquire(exclusive: true);
        purge.Should().Throw<WorkloadBusyException>();
    }

    [Fact]
    public async Task CliInvocation_LeaseBusy_ReportsBuiltInParseBeforeFailing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        using IDisposable purge = new WorkloadUsageLock(paths).Acquire(exclusive: true);
        bool reservesStandardOutput = false;

        Func<Task> create = () => CliInvocation.CreateAsync(new TestInteractionService(), interrupts: null, paths,
            ["new", "list", "--format", "json"], (_, parse) => reservesStandardOutput =
                parse.CommandResult.Command is FuncCliCommand command && command.ReservesStandardOutput(parse), token);

        await create.Should().ThrowAsync<GracefulException>().WithMessage("*purging workloads*");
        reservesStandardOutput.Should().BeTrue();
    }

    [Fact]
    public async Task BulkUninstall_DeclinedConfirmationDoesNotStartRetirement()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var interaction = new InteractiveDecline();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));

        (await InvokeBulkUninstallAsync(host, token)).Should().Be(0);

        string install = paths.GetInstallDirectory(PackageId, "1.0.0");
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(install)!).Should().Equal(install);
        (await host.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(token)).Should().ContainSingle();
        interaction.Lines.Should().Contain(line => line.StartsWith("CONFIRM:", StringComparison.Ordinal));
        interaction.Lines.Should().Contain("Uninstall cancelled. No workloads were removed.");
    }

    [Fact]
    public async Task BulkUninstall_CancellationAfterOneVersionLeavesRemainingVersionsIntact()
    {
        const string PackageId = "multi.version.fixture";
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var paths = new WorkloadPathsOptions(_home);
        var interaction = new TestInteractionService();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));
        IWorkloadStore store = host.Services.GetRequiredService<IWorkloadStore>();
        foreach (string version in new[] { "1.0.0", "2.0.0" })
        {
            StageFixtureWorkload(PackageId, version, CommandWorkloadType);
            await store.SaveWorkloadAsync(new WorkloadEntry
            {
                PackageId = PackageId,
                PackageVersion = version,
                LogicalPackage = new LogicalPackage { PackageId = "logical.fixture", PackageVersion = version },
                InstallRefCount = 2,
            }, cancellation.Token);
        }

        List<string> removed = [];
        IWorkloadPurgeService service = host.Services.GetRequiredService<IWorkloadPurgeService>();
        await FluentActions.Awaiting(() => service.PurgeAsync(_ => Task.FromResult(true), (_, version, failure) =>
        {
            failure.Should().BeNull();
            removed.Add(version);
            cancellation.Cancel();
        }, cancellation.Token)).Should().ThrowAsync<OperationCanceledException>();

        string removedVersion = removed.Should().ContainSingle().Subject;
        WorkloadEntry remaining = (await store.GetWorkloadsAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        remaining.PackageVersion.Should().NotBe(removedVersion);
        remaining.LogicalPackage.Should().NotBeNull();
        Directory.Exists(paths.GetInstallDirectory(PackageId, removedVersion)).Should().BeFalse();
        Directory.Exists(paths.GetInstallDirectory(PackageId, remaining.PackageVersion)).Should().BeTrue();
    }

    [Fact]
    public async Task BulkUninstall_ActivatedReaderKeepsItsOriginalWorkloadPath()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var usage = new WorkloadUsageLock(paths);
        using IDisposable admission = usage.Acquire(exclusive: false);
        using IHost reader = await StartHostAsync(new TestInteractionService());
        using IHost maintenance = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(new TestInteractionService(), _home));

        await FluentActions.Awaiting(() => InvokeBulkUninstallAsync(maintenance, token, "--yes"))
            .Should().ThrowAsync<GracefulException>().WithMessage("*Close other Azure Functions CLI sessions*");

        Parser.CreateCommand(reader.Services).Subcommands.Should().Contain(c => c.Name == "hello-from-workload");
        string install = paths.GetInstallDirectory(PackageId, "1.0.0");
        Directory.EnumerateFiles(install, FixtureAssembly, SearchOption.AllDirectories).Should().ContainSingle();
        (await maintenance.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(token)).Should().ContainSingle();
    }

    [Fact]
    public async Task BulkUninstall_DuplicatePath_SkipsOnlyAmbiguousVersion()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        const string Ambiguous = "ambiguous.fixture";
        const string Healthy = "healthy.fixture";
        const string Version = "1.0.0";
        StageFixtureWorkload(Ambiguous, Version, CommandWorkloadType);
        StageFixtureWorkload(Healthy, Version, CommandWorkloadType);
        WriteRegistry((Ambiguous, Version, CommandWorkloadType), ("Ambiguous.Fixture", Version, CommandWorkloadType), (Healthy, Version, CommandWorkloadType));
        var paths = new WorkloadPathsOptions(_home);
        var interaction = new TestInteractionService();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));

        (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(1);

        IReadOnlyList<WorkloadEntry> entries = await host.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(token);
        entries.Select(entry => entry.PackageId).Should().BeEquivalentTo(Ambiguous, "Ambiguous.Fixture");
        Directory.Exists(paths.GetInstallDirectory(Ambiguous, Version)).Should().BeTrue();
        Directory.Exists(paths.GetInstallDirectory(Healthy, Version)).Should().BeFalse();
        interaction.Lines.Should().Contain(line => line.Contains("More than one registry entry points at"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BulkUninstall_RegistryWriteFailsOrCancels_RestoresRegisteredPayload(bool cancel)
    {
        const string PackageId = "withcommand.fixture";
        const string Version = "1.0.0";
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        CancellationToken token = cancellation.Token;
        StageFixtureWorkload(PackageId, Version, CommandWorkloadType);
        var paths = new WorkloadPathsOptions(_home);
        var registryLock = new FileWorkloadRegistryLock(paths);
        var replacer = new WorkloadDirectoryReplacer(paths, registryLock);
        string installPath = paths.GetInstallDirectory(PackageId, Version);
        IWorkloadStore store = Substitute.For<IWorkloadStore>();
        IReadOnlyList<WorkloadEntry> entries = [new() { PackageId = PackageId, PackageVersion = Version }];
        store.GetWorkloadsAsync(token).Returns(entries);
        store.RemoveWorkloadAsync(PackageId, Version, token).Returns(_ =>
        {
            Directory.Exists(installPath).Should().BeFalse();
            if (cancel)
            {
                cancellation.Cancel();
                return Task.FromCanceled<bool>(token);
            }

            return Task.FromException<bool>(new IOException("Registry write failed."));
        });
        var service = new WorkloadPurgeService(store, paths, registryLock, new WorkloadUsageLock(paths), replacer);
        List<Exception?> reports = [];
        Func<Task<WorkloadPurgeStatus>> purge = () => service.PurgeAsync(_ => Task.FromResult(true), (_, _, error) => reports.Add(error), token);

        if (cancel)
        {
            await purge.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            (await purge()).Should().Be(WorkloadPurgeStatus.Incomplete);
            reports.Should().ContainSingle().Which.Should().BeOfType<IOException>().Which.Message.Should().Be("Registry write failed.");
        }

        Directory.EnumerateFiles(installPath, FixtureAssembly, SearchOption.AllDirectories).Should().ContainSingle();
        replacer.GetPendingPurges().Should().BeEmpty();
    }

    [Fact]
    public async Task BulkUninstall_ActivationRestoresPayloadWhenInterruptedBeforeRegistryCommit()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var registryLock = new FileWorkloadRegistryLock(paths);
        var replacer = new WorkloadDirectoryReplacer(paths, registryLock);
        string installPath = paths.GetInstallDirectory(PackageId, "1.0.0");
        string? retired = await registryLock.RunAsync(() => Task.FromResult(replacer.RetireForPurge(installPath)), token);
        Directory.Exists(installPath).Should().BeFalse();

        using IHost reader = await StartHostAsync(new TestInteractionService());

        Parser.CreateCommand(reader.Services).Subcommands.Should().Contain(command => command.Name == "hello-from-workload");
        Directory.EnumerateFiles(installPath, FixtureAssembly, SearchOption.AllDirectories).Should().ContainSingle();
        Directory.Exists(retired).Should().BeFalse();
        replacer.GetPendingPurges().Should().BeEmpty();
    }

    [Fact]
    public async Task BulkUninstall_FailedDeletionContinuesAndCanRetryAfterRegistryIsEmpty()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Open file handles can block deletion on Windows.");
        CancellationToken token = TestContext.Current.CancellationToken;
        const string First = "first.fixture";
        const string Second = "second.fixture";
        await StageWorkloadAsync(First, CommandWorkloadType, stack: null, token);
        await StageWorkloadAsync(Second, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var interaction = new TestInteractionService();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));
        string firstInstall = paths.GetInstallDirectory(First, "1.0.0");
        string secondInstall = paths.GetInstallDirectory(Second, "1.0.0");
        string? retired = await host.Services.GetRequiredService<IWorkloadRegistryLock>().RunAsync(
            () => Task.FromResult(host.Services.GetRequiredService<WorkloadDirectoryReplacer>().RetireForPurge(firstInstall)), token);
        retired.Should().NotBeNull();
        (await host.Services.GetRequiredService<IWorkloadStore>().RemoveWorkloadAsync(First, "1.0.0", token)).Should().BeTrue();
        string assembly = Directory.EnumerateFiles(retired!, FixtureAssembly, SearchOption.AllDirectories).Single();

        using (FileStream holder = File.Open(assembly, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(1);
            File.Exists(assembly).Should().BeTrue();
            Directory.Exists(secondInstall).Should().BeFalse();
            (await host.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(token)).Should().BeEmpty();
            interaction.Lines.Should().Contain(l => l.Contains($"Could not fully uninstall workload '{First}'"));
            interaction.Lines.Should().Contain(l => l.Contains($"Uninstalled workload '{Second}'"));
        }

        (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(0);
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(firstInstall)!).Should().BeEmpty();
        (await InvokeBulkUninstallAsync(host, token)).Should().Be(0);
        interaction.Lines.Should().Contain("Nothing to uninstall.");
    }

    [Fact]
    public async Task BulkUninstall_ObsoleteRetirementFailsThenStartupRecovers_RetryDeletesObsoletePayload()
    {
        const string PackageId = "withcommand.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(PackageId, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var registryLock = new FileWorkloadRegistryLock(paths);
        var replacer = new WorkloadDirectoryReplacer(paths, registryLock);
        var store = new WorkloadStore(paths);
        string install = paths.GetInstallDirectory(PackageId, "1.0.0");
        string aside = replacer.MoveAside(install)!;
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "payload.txt"), "new");
        string lookAlike = Directory.CreateDirectory(install + WorkloadDirectoryReplacer.AsideSeparator + "user-backup").FullName;
        var failing = new WorkloadPurgeService(store, paths, registryLock, new WorkloadUsageLock(paths), new AsideRetirementFailsReplacer(paths, registryLock));
        List<Exception?> firstRun = [];

        (await failing.PurgeAsync(_ => Task.FromResult(true), (_, _, error) => firstRun.Add(error), token))
            .Should().Be(WorkloadPurgeStatus.Incomplete);
        firstRun.Should().ContainSingle().Which.Should().BeOfType<IOException>().Which.Message.Should().Be("Aside rename failed.");
        Directory.Exists(aside).Should().BeTrue();

        // Ordinary startup recovery keeps the new payload and forgets the obsolete aside.
        await replacer.RecoverInterruptedAsync(token);
        var service = new WorkloadPurgeService(store, paths, registryLock, new WorkloadUsageLock(paths), replacer);
        (await service.PurgeAsync(_ => Task.FromResult(true), (_, _, error) => error.Should().BeNull(), token))
            .Should().Be(WorkloadPurgeStatus.Complete);

        Directory.Exists(aside).Should().BeFalse();
        Directory.Exists(install).Should().BeFalse();
        Directory.Exists(lookAlike).Should().BeTrue("only generated aside names prove the CLI owns a directory");
        replacer.GetPendingPurges().Should().BeEmpty();
        (await store.GetWorkloadsAsync(token)).Should().BeEmpty();
    }

    [Fact]
    public async Task BulkUninstall_LeftoverDeletionFails_RetryAfterRegistryIsEmptyDeletesIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Open file handles can block deletion on Windows.");
        const string PackageId = "leftover.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        var paths = new WorkloadPathsOptions(_home);
        string aside = paths.GetInstallDirectory(PackageId, "1.0.0") + WorkloadDirectoryReplacer.AsideSeparator + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(aside);
        string payload = Path.Combine(aside, "payload.txt");
        File.WriteAllText(payload, "obsolete");
        var interaction = new TestInteractionService();
        using IHost host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilderWithHome(interaction, _home));

        using (FileStream holder = File.Open(payload, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(1);
            interaction.Lines.Should().Contain(l => l.Contains($"Could not fully uninstall workload '{PackageId}'") && l.Contains("leftover directory"));
        }

        (await InvokeBulkUninstallAsync(host, token, "--yes")).Should().Be(0);
        Directory.Exists(aside).Should().BeFalse();
        (await InvokeBulkUninstallAsync(host, token)).Should().Be(0);
        interaction.Lines.Should().Contain("Nothing to uninstall.");
    }

    [Fact]
    public async Task CreateHostAsync_LivePurgeCannotBeRestored_SkipsOnlyThatWorkload()
    {
        const string Broken = "broken.fixture";
        const string Healthy = "healthy.fixture";
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync(Broken, CommandWorkloadType, stack: null, token);
        await StageWorkloadAsync(Healthy, CommandWorkloadType, stack: null, token);
        var paths = new WorkloadPathsOptions(_home);
        var registryLock = new FileWorkloadRegistryLock(paths);
        var replacer = new WorkloadDirectoryReplacer(paths, registryLock);
        string brokenInstall = paths.GetInstallDirectory(Broken, "1.0.0");
        string retired = (await registryLock.RunAsync(() => Task.FromResult(replacer.RetireForPurge(brokenInstall)), token))!;
        string marker = Directory.EnumerateFiles(Path.GetDirectoryName(brokenInstall)!, ".purging-live-*").Single();
        File.WriteAllText(marker, "not-a-retirement");
        var interaction = new TestInteractionService();

        using IHost host = await StartHostAsync(interaction);

        Parser.CreateCommand(host.Services).Subcommands.Should().ContainSingle(command => command.Name == "hello-from-workload");
        host.Services.GetServices<WorkloadInfo>().Select(workload => workload.PackageId).Should().Equal(Healthy);
        interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:", StringComparison.Ordinal)
            && l.Contains($"'{Broken}@1.0.0' was not loaded because an interrupted uninstall could not be undone"));
        File.Exists(marker).Should().BeTrue("the retry marker must survive for a later run");
        Directory.Exists(retired).Should().BeTrue();
    }

    private sealed class AsideRetirementFailsReplacer(IWorkloadPaths paths, IWorkloadRegistryLock registryLock)
        : WorkloadDirectoryReplacer(paths, registryLock)
    {
        internal override void MoveDirectory(string source, string destination)
        {
            if (IsAsideName(Path.GetFileName(source)))
            {
                throw new IOException("Aside rename failed.");
            }

            base.MoveDirectory(source, destination);
        }
    }

    private static Task<int> InvokeBulkUninstallAsync(IHost host, CancellationToken cancellationToken, params string[] options)
        => Parser.Parse(Parser.CreateCommand(host.Services), ["workload", "uninstall", "--all", .. options])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellationToken);

    private sealed class InteractiveDecline : TestInteractionService
    {
        public override bool IsInteractive => true;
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
                new WorkloadLoader(new WorkloadRuntimeIdentifierProvider()), startup, entry, interaction, token);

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
            loader, new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)), entry, interaction, token);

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
            loader, new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths)), entry, interaction, token);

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
            && line.Contains("azfunc workload update", StringComparison.Ordinal));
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

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("run", "--format=json")]
    [InlineData("start", "--format", "JSON", "--verbose")]
    public async Task Program_ConflictingRunContributorsInJsonMode_ReportsOnlyOnStderr(params string[] args)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageConflictingStartContributorsAsync(token);
        var paths = new Cli.Configuration.CliConfigurationPathsOptions(_home);
        await File.WriteAllTextAsync(paths.VersionCachePath, "9999.0.0", token);

        var result = await new CliProcessTestRunner(output).RunAsync(_home, paths.Home, _home, _home, [.. args, "--offline"], token);

        result.ExitCode.Should().Be(1);
        result.StandardOutput.Should().BeEmpty();
        result.StandardError.Should().Contain("Multiple start option contributors").And.Contain("comet").And.NotContain("Usage");
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("--port", "not-a-number")]
    [InlineData("--portt")]
    public async Task Program_RunJsonParseError_DoesNotWriteHelpOrSuggestionsToStdout(params string[] invalidArgs)
    {
        Directory.CreateDirectory(_home);

        var result = await new CliProcessTestRunner(output).RunAsync(_home, _home, _home, _home,
            ["run", ".", "--format=json", "--offline", .. invalidArgs], TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(1);
        result.StandardOutput.Should().BeEmpty();
        result.StandardError.Should().Contain(invalidArgs[^1]).And.NotContain("Usage");
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(0, "--format=json", "--help")]
    [InlineData(1, "--format=plain")]
    public async Task Program_ConflictingRunContributors_PreservesExplicitAndPlainTextHelp(int exitCode, params string[] args)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageConflictingStartContributorsAsync(token);

        var result = await new CliProcessTestRunner(output).RunAsync(_home, _home, _home, _home, ["run", .. args], token);

        result.ExitCode.Should().Be(exitCode);
        result.StandardOutput.Should().Contain("azfunc run").And.Contain("--port");
        if (exitCode == 0)
        {
            result.StandardError.Should().BeEmpty();
        }
        else
        {
            result.StandardError.Should().Contain("comet");
        }
    }

    private async Task StageConflictingStartContributorsAsync(CancellationToken cancellationToken)
    {
        var stack = new StackDescriptor("comet", "native", "Comet");
        await StageWorkloadAsync("first.fixture", ThrowingStartOptionsWorkloadType, stack, cancellationToken);
        await StageWorkloadAsync("second.fixture", ThrowingStartOptionsWorkloadType, stack, cancellationToken);
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(false, "run", "--format=json")]
    [InlineData(true, "run", "--format=json", "--verbose")]
    [InlineData(true, "--verbose", "start", "--format", "plain")]
    public async Task Program_FailingStartContributor_WritesDetailsOnlyToVerboseStderr(bool verbose, params string[] args)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await StageWorkloadAsync("withcommand.fixture", ThrowingStartOptionsWorkloadType, new("comet", "native", "Comet"), token);
        var paths = new Cli.Configuration.CliConfigurationPathsOptions(_home);
        await File.WriteAllTextAsync(paths.VersionCachePath, "0.0.0", token);
        var project = Directory.CreateDirectory(Path.Combine(_home, "project"));

        var result = await new CliProcessTestRunner(output).RunAsync(_home, paths.Home, _home, project.FullName, [.. args, "--offline"], token);

        result.ExitCode.Should().Be(1);
        result.StandardOutput.Should().BeEmpty();
        result.StandardError.Should().Contain("comet").And.Contain("Fixture configuration");
        result.StandardError.Contains("FixtureInnerDetail", StringComparison.Ordinal).Should().Be(verbose);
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
    /// Lays out one workload's runtime payload at the path the loader expects:
    /// <c>&lt;Home&gt;/workloads/&lt;pkg&gt;/&lt;ver&gt;/tools/any/</c>, copying the
    /// fixture's DLL/deps/runtimeconfig from where the test build's
    /// <c>LayoutFixtureWorkloadsForTests</c> target staged them.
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
}
