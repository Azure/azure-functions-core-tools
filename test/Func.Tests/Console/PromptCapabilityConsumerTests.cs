// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workloads;
using NSubstitute;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Console;

public class PromptCapabilityConsumerTests
{
    [Theory]
    [MemberData(nameof(SpectreInteractionServiceTests.Capabilities), MemberType = typeof(SpectreInteractionServiceTests))]
    public async Task Init_MissingLanguage_UsesWholeCommandCapabilities(bool input, bool stdoutAnsi, bool stderrAnsi, bool noColor)
    {
        using var stdout = new BufferedConsole(input, stdoutAnsi, noColor);
        using var stderr = new BufferedConsole(input, stderrAnsi, noColor);
        stderr.Enqueue(ConsoleKey.DownArrow);
        stderr.Enqueue(ConsoleKey.Enter);
        var service = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);
        var stack = Substitute.For<IProjectStack>();
        stack.Descriptor.Returns(new StackDescriptor("node", "node", "Node.js"));

        stack.SupportedLanguages.Returns([new LanguageDescriptor("javascript", "JavaScript"), new LanguageDescriptor("typescript", "TypeScript")]);
        stack.GetInitTemplateAsync(Arg.Any<ProjectInitContext>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>(TemplateFixtures.InitProjectTemplateIdentity));
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<KeyValuePair<string, string>>>([]));
        using TempDirectory templates = new PhysicalFileSystem().CreateTempDirectory();
        string package = TemplateFixtures.WriteInitProjectPackage(templates.Path, language: "TypeScript");
        string home = Path.Combine(templates.Path, "home");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        var localSettings = Substitute.For<ILocalSettingsProvider>();
        localSettings.Get(Arg.Any<DirectoryInfo>()).Returns(LocalSettingsSnapshot.Empty);
        var installed = Substitute.For<IInstalledBundleWorkloads>();
        installed.ListInstalledAsync(Arg.Any<CancellationToken>()).Returns([]);
        var command = new InitCommand(service, Substitute.For<IWorkloadHintRenderer>(), new ProjectStackConfiguration(new PhysicalFileSystem(), localSettings),
            Substitute.For<IFunctionsProjectResolver>(), Substitute.For<IHostJsonBundleSectionReader>(),
            new InstalledBundleScanner(installed), new InstalledProjectStackCatalog([stack]),
            TemplateFixtures.CreateTemplaterFactory(home), [stack], new SystemFileSystem());
        string directory = Path.Combine(Path.GetTempPath(), $"func-5511-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            int result = await command.Parse(["--output", directory, "--stack", "node"]).InvokeAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            if (input && stdoutAnsi && stderrAnsi)
            {
                result.Should().Be(0);
                await stack.Received(1).GetInitTemplateAsync(
                    Arg.Is<ProjectInitContext>(context => context.Language.LanguageIdentifier == "typescript"), Arg.Any<CancellationToken>());
                stderr.Reads.Should().Be(2);
            }
            else
            {
                result.Should().Be(1);
                stderr.Output.Should().Contain("--language <javascript|typescript>");
                await stack.DidNotReceiveWithAnyArgs().GetInitTemplateAsync(
                    default!,
                    TestContext.Current.CancellationToken);
                Directory.GetFileSystemEntries(directory).Should().BeEmpty();
                stderr.Reads.Should().Be(0);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(SpectreInteractionServiceTests.Capabilities), MemberType = typeof(SpectreInteractionServiceTests))]
    public async Task FirstRun_UnsafeCommandConsole_DoesNotPromptInstallOrMark(bool input, bool stdoutAnsi, bool stderrAnsi, bool noColor)
    {
        using var stdout = new BufferedConsole(input, stdoutAnsi, noColor);
        using var stderr = new BufferedConsole(input, stderrAnsi, noColor);
        stdout.Enqueue(ConsoleKey.N, 'n');
        stdout.Enqueue(ConsoleKey.Enter);
        var service = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);
        var store = Substitute.For<IFirstRunStateStore>();
        store.GetStateAsync(Arg.Any<CancellationToken>()).Returns(FirstRunState.NeverPrompted);
        var setup = Substitute.For<ISetupRunner>();
        var telemetryNoticeStore = Substitute.For<ITelemetryNoticeStore>();
        telemetryNoticeStore.IsRecorded(Arg.Any<string>()).Returns(true);
        var telemetryNoticePolicy = Substitute.For<ITelemetryNoticePolicy>();
        telemetryNoticePolicy.ShouldShowNotice().Returns(true);
        var coordinator = new FirstRunCoordinator(
            service, store, setup, telemetryNoticeStore, telemetryNoticePolicy, new CliConfigurationPathsOptions(),
            Microsoft.Extensions.Options.Options.Create(new Azure.Functions.Cli.Workloads.Catalog.WorkloadCatalogOptions()));

        (await coordinator.EnsureFirstRunPromptedAsync("unknown", new RootCommand().Parse([]), CancellationToken.None)).Should().BeNull();

        await setup.DidNotReceiveWithAnyArgs().RunAsync(default!, TestContext.Current.CancellationToken);
        if (input && stdoutAnsi && stderrAnsi)
        {
            stdout.Reads.Should().Be(2);
            await store.Received(1).MarkCompleteAsync(Arg.Any<CancellationToken>());
        }
        else
        {
            stdout.Reads.Should().Be(0);
            stdout.Output.Should().BeEmpty();
            await store.DidNotReceiveWithAnyArgs().GetStateAsync(TestContext.Current.CancellationToken);
            await store.DidNotReceiveWithAnyArgs().MarkCompleteAsync(TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [MemberData(nameof(SpectreInteractionServiceTests.Capabilities), MemberType = typeof(SpectreInteractionServiceTests))]
    public void DashboardMode_UsesWholeCommandCapabilities(bool input, bool stdoutAnsi, bool stderrAnsi, bool noColor)
    {
        using var stdout = new BufferedConsole(input, stdoutAnsi, noColor);
        using var stderr = new BufferedConsole(input, stderrAnsi, noColor);
        var service = new SpectreInteractionService(new DefaultTheme(), stdout, stderr);
        bool interactive = input && stdoutAnsi && stderrAnsi;
        OutputMode expected = interactive ? OutputMode.Compact : OutputMode.Plain;

        OutputModeResolver.Resolve(null, false, service).Should().Be(expected);
        OutputModeResolver.ApplyTerminalSafetyFallback(OutputMode.Compact, service, out bool downgraded).Should().Be(expected);
        downgraded.Should().Be(!interactive);
        OutputModeResolver.Resolve(OutputMode.Json, false, service).Should().Be(OutputMode.Json);
        OutputModeResolver.ApplyTerminalSafetyFallback(OutputMode.Json, service, out bool jsonDowngraded).Should().Be(OutputMode.Json);
        jsonDowngraded.Should().BeFalse();
        OutputModeResolver.Resolve(null, true, service).Should().Be(OutputMode.Plain);
    }

}