// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Terminal;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.Dashboard;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands;

public class RunInvocationPolicyTests
{
    [Theory]
    [InlineData("run", true)]
    [InlineData("start", true)]
    [InlineData("run --no-tui", true)]
    [InlineData("run --format=plain", true)]
    [InlineData("run --format=json", true)]
    [InlineData("run --no-tui --format=compact", true)]
    [InlineData("run --help --format=invalid", false)]
    [InlineData("run --unrecognized-option", false)]
    public void OwnedTermination_AppliesToEveryRunAction(string arguments, bool expected)
    {
        IInteractionService interaction = Substitute.For<IInteractionService>();
        ITerminalSessionFactory factory = Substitute.For<ITerminalSessionFactory>();
        interaction.IsInteractive.Returns(true);
        interaction.Theme.Returns(new DefaultTheme());
        interaction.CanUseFullScreen(factory).Returns(true);
        IPlatform platform = Substitute.For<IPlatform>();
        StartCommand command = new(interaction, new FunctionPalette(), Substitute.For<ICliVersionProvider>(),
            Substitute.For<IStartInitializationRunner>(), Substitute.For<IOptionsMonitor<HostStartupOptions>>(),
            new CompactDashboardShortcutLabels(platform), platform, terminalFactory: factory);
        RootCommand root = new() { Subcommands = { command } };

        ParseResult result = root.Parse(arguments);

        command.OwnsProcessTermination(result).Should().Be(expected);
    }

    [Theory]
    [InlineData("run --help")]
    [InlineData("run -h")]
    public void HelpAction_DoesNotOwnProcessTermination(string arguments)
    {
        IInteractionService interaction = Substitute.For<IInteractionService>();
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(interaction);
        FuncRootCommand root = Parser.CreateCommand(services);
        StartCommand command = root.Subcommands.OfType<StartCommand>().Single();

        ParseResult result = root.Parse(arguments);

        command.OwnsProcessTermination(result).Should().BeFalse();
    }

    [Fact]
    public void CapabilityFallback_StillOwnsTermination()
    {
        IInteractionService interaction = Substitute.For<IInteractionService>();
        ITerminalSessionFactory factory = Substitute.For<ITerminalSessionFactory>();
        interaction.IsInteractive.Returns(true);
        interaction.Theme.Returns(new DefaultTheme());
        interaction.CanUseFullScreen(factory).Returns(false);
        IPlatform platform = Substitute.For<IPlatform>();
        StartCommand command = new(interaction, new FunctionPalette(), Substitute.For<ICliVersionProvider>(),
            Substitute.For<IStartInitializationRunner>(), Substitute.For<IOptionsMonitor<HostStartupOptions>>(),
            new CompactDashboardShortcutLabels(platform), platform, terminalFactory: factory);
        RootCommand root = new() { Subcommands = { command } };

        command.OwnsProcessTermination(root.Parse("run --format=compact")).Should().BeTrue();
    }
}
