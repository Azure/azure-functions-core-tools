// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Replaces System.CommandLine's built-in help action on every command
/// so that --help, -h, and -? render uniform Spectre-based output.
/// Uses the HelpCommand's renderer to generate help from real Command metadata.
/// </summary>
internal sealed class SpectreHelpAction : AsynchronousCommandLineAction
{
    private readonly HelpCommand _helpCommand;

    public SpectreHelpAction(HelpCommand helpCommand)
    {
        _helpCommand = helpCommand ?? throw new ArgumentNullException(nameof(helpCommand));
    }

    public override Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Command command = parseResult.CommandResult.Command;

        if (command is RootCommand)
        {
            return Task.FromResult(_helpCommand.ShowGeneralHelp());
        }

        if (command is FuncCliCommand funcCommand)
        {
            return funcCommand.ShowHelpAsync(parseResult, _helpCommand, cancellationToken);
        }

        _helpCommand.RenderCommandHelp(command);
        return Task.FromResult(0);
    }
}
