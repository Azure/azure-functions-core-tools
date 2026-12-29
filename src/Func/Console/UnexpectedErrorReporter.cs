// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Console;

internal sealed class UnexpectedErrorReporter(IInteractionService interaction)
{
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));

    /// <summary>Writes the error and returns the one-line message that was reported.</summary>
    public string Report(Exception exception, bool verbose)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string detail = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : DiagnosticUrlRedactor.RedactText(exception.Message);
        string message = $"An unexpected error occurred: {detail}";
        _interaction.WriteError(message);
        if (verbose)
        {
            _interaction.WriteError(DiagnosticUrlRedactor.RedactText(exception.ToString()));
        }

        return message;
    }
}
