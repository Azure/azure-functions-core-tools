// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common;

/// <summary>
/// Reports operation status and log output to the CLI.
/// </summary>
public interface IFunctionsReporter
{
    /// <summary>
    /// Reports an operation's current status.
    /// </summary>
    public void ReportStatus(string message);

    /// <summary>
    /// Writes a plain-text output line. Calls may occur concurrently from separate output streams.
    /// </summary>
    public void WriteLog(string line, FunctionsReportSeverity severity = FunctionsReportSeverity.Info);

    /// <summary>
    /// Gets the writer for a child process's standard output. Text is passed through as written, with no prefix or severity.
    /// </summary>
    /// <remarks>
    /// The CLI decides where the text goes: the terminal's standard output, standard error when standard output is
    /// reserved for a machine-readable result, or its own output events. Writes may occur concurrently with writes to
    /// <see cref="Error"/>.
    /// </remarks>
    public TextWriter Output { get; }

    /// <summary>
    /// Gets the writer for a child process's standard error. Text is passed through as written, with no prefix or severity.
    /// </summary>
    /// <remarks>
    /// Tools such as npm write warnings to standard error even when they succeed, so writing here does not report a
    /// failure; callers decide failure from the process exit code. Writes may occur concurrently with writes to
    /// <see cref="Output"/>.
    /// </remarks>
    public TextWriter Error { get; }
}
