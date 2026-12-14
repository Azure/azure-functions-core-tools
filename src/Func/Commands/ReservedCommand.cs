// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// A hidden subcommand that holds a name for future use and fails when invoked.
/// </summary>
/// <remarks>
/// Reserving the name keeps it from being taken by something else, such as a template short name, before the command
/// is implemented.
/// </remarks>
internal sealed class ReservedCommand : FuncCliCommand
{
    public ReservedCommand(string name)
        : base(name, "Reserved for future use.")
    {
        Hidden = true;

        // Accept any arguments so every invocation reports the reservation rather than a parse error.
        TreatUnmatchedTokensAsErrors = false;
    }

    protected override Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        List<string> path = [Name];
        for (Command? parent = Parents.OfType<Command>().FirstOrDefault(); parent is not null and not RootCommand;
            parent = parent.Parents.OfType<Command>().FirstOrDefault())
        {
            path.Insert(0, parent.Name);
        }

        throw new GracefulException($"'func {string.Join(' ', path)}' is reserved for future use.", isUserError: true);
    }
}
