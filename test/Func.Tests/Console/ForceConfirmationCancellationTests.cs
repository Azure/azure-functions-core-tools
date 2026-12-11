// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workloads;
using NSubstitute;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Console;

public class ForceConfirmationCancellationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_TemplateForceCancellationBeforeClearingPreservesDirectory(bool gitOnly)
    {
        using CancellationTokenSource cancellation = new();
        var interaction = Substitute.For<IInteractionService>();
        interaction.ConfirmAsync("Continue?", false, true, Arg.Any<CancellationToken>()).Returns(call =>
        {
            cancellation.Cancel();
            call.Arg<CancellationToken>().IsCancellationRequested.Should().BeTrue();
            return Task.FromResult(true);
        });

        var stack = Substitute.For<IProjectStack>();
        stack.Descriptor.Returns(new StackDescriptor("python", "python", "Python"));
        stack.SupportedLanguages.Returns([new LanguageDescriptor("python", "Python")]);
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<KeyValuePair<string, string>>>([]));
        stack.GetInitTemplateAsync(Arg.Any<ProjectInitContext>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (gitOnly)
            {
                cancellation.Cancel();
            }

            return new ValueTask<string?>(TemplateFixtures.InitProjectTemplateIdentity);
        });
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string directory = Path.Combine(root.Path, "App");
        string home = Path.Combine(root.Path, "home");
        string git = Path.Combine(directory, ".git");
        Directory.CreateDirectory(git);
        string gitSentinel = Path.Combine(git, "keep.txt");
        File.WriteAllText(gitSentinel, "git content");
        string sentinel = Path.Combine(directory, "keep.txt");
        if (!gitOnly)
        {
            File.WriteAllText(sentinel, "original content");
        }

        string package = TemplateFixtures.WriteInitProjectPackage(root.Path);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        var bundles = Substitute.For<IInstalledBundleWorkloads>();
        bundles.ListInstalledAsync(Arg.Any<CancellationToken>()).Returns([]);
        var localSettings = Substitute.For<ILocalSettingsProvider>();
        localSettings.Get(Arg.Any<DirectoryInfo>()).Returns(LocalSettingsSnapshot.Empty);
        InitCommand command = new(
            interaction,
            Substitute.For<IWorkloadHintRenderer>(),
            new ProjectStackConfiguration(new PhysicalFileSystem(), localSettings),
            Substitute.For<IFunctionsProjectResolver>(),
            Substitute.For<IHostJsonBundleSectionReader>(),
            new InstalledBundleScanner(bundles),
            new InstalledProjectStackCatalog([stack]),
            TemplateFixtures.CreateTemplaterFactory(home),
            [stack],
            new SystemFileSystem());
        ParseResult parsed = command.Parse(["--output", directory, "--stack", "python", "--language", "python", "--force"]);

        await FluentActions.Awaiting(() => parsed.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        cancellation.IsCancellationRequested.Should().BeTrue();
        Directory.GetFileSystemEntries(directory).Should().HaveCount(gitOnly ? 1 : 2);
        File.ReadAllText(gitSentinel).Should().Be("git content");
        if (!gitOnly)
        {
            File.ReadAllText(sentinel).Should().Be("original content");
        }

        File.Exists(Path.Combine(directory, "Program.cs")).Should().BeFalse();
        File.Exists(Path.Combine(directory, ".func", "config.json")).Should().BeFalse();
        await interaction.Received(gitOnly ? 0 : 1).ConfirmAsync("Continue?", false, true, Arg.Any<CancellationToken>());
    }
}
