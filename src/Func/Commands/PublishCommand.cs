// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Stub for the legacy v4 <c>func publish</c> command. Deployment is not part
/// of the v5 CLI; we redirect users to the publishing documentation, falling
/// back to v4 Core Tools for the legacy publish flow.
/// </summary>
internal sealed class PublishCommand : FuncCliCommand, IBuiltInCommand
{
    private static readonly HashSet<string> _settingsFlags = ["-i", "--publish-local-settings", "-o", "--publish-settings-only"];

    private readonly IInteractionService _interaction;

    public PublishCommand(IInteractionService interaction)
        : base("publish", "Publish a function app to Azure (not supported in v5).")
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Hidden = true;
        TreatUnmatchedTokensAsErrors = false;
    }

    protected override Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        _interaction.WriteWarning($"'{Constants.CliName} publish' is not supported in v5 of the Azure Functions CLI.");
        _interaction.WriteBlankLine();

        _interaction.WriteLine("To publish your function app, see:");
        _interaction.WriteLine(l => l.Muted("  ").Plain("https://aka.ms/cli-func-publish"));
        _interaction.WriteBlankLine();

        if (parseResult.UnmatchedTokens.Any(_settingsFlags.Contains))
        {
            _interaction.WriteLine("To publish app settings, see:");
            _interaction.WriteLine(l => l.Muted("  ").Plain("https://learn.microsoft.com/azure/azure-functions/functions-how-to-use-azure-function-app-settings"));
            _interaction.WriteBlankLine();
        }

        _interaction.WriteLine("Or use v4 of Core Tools for the legacy 'func azure functionapp publish' flow:");
        _interaction.WriteLine(l => l.Muted("  ").Plain("https://learn.microsoft.com/azure/azure-functions/functions-run-local"));
        return Task.FromResult(1);
    }
}
