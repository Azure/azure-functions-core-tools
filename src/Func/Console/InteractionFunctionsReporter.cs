// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Console;

/// <summary>
/// Writes workload reports directly to the terminal through <see cref="IInteractionService"/>.
/// </summary>
/// <param name="interaction">The service used to write reports.</param>
internal sealed class InteractionFunctionsReporter(IInteractionService interaction) : IFunctionsReporter
{
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));

    // Workloads may report from separate stdout/stderr pumps; serialize writes so lines don't interleave.
    private readonly Lock _gate = new();

    /// <inheritdoc />
    /// <remarks>Writes go straight to the interaction service's unstyled output, outside the lock used by <see cref="WriteLog"/>.</remarks>
    public TextWriter Output => _interaction.Output;

    /// <inheritdoc />
    /// <remarks>Writes go straight to the interaction service's unstyled stderr, outside the lock used by <see cref="WriteLog"/>.</remarks>
    public TextWriter Error => _interaction.Error;

    /// <inheritdoc />
    public void ReportStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (_gate)
        {
            _interaction.WriteHint(message);
        }
    }

    /// <inheritdoc />
    public void WriteLog(string line, FunctionsReportSeverity severity = FunctionsReportSeverity.Info)
    {
        if (line is null)
        {
            return;
        }

        // TODO: Evaluate JSON output support for reporter messages and dispatcher routing if needed.
        lock (_gate)
        {
            switch (severity)
            {
                case FunctionsReportSeverity.Error:
                    _interaction.WriteError(line);
                    break;
                case FunctionsReportSeverity.Warning:
                    _interaction.WriteWarning(line);
                    break;
                default:
                    _interaction.WriteLine(line);
                    break;
            }
        }
    }
}
