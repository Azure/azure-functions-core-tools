// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Shared helpers for running npm and reporting its output.
/// </summary>
internal static class NpmCliRunnerExtensions
{
    extension(INpmCliRunner npmCli)
    {
        /// <summary>
        /// Runs npm and reports its output: stdout lines as info while npm runs, then stderr lines after npm exits,
        /// as warnings when the exit code is 0 and as errors otherwise.
        /// </summary>
        /// <remarks>
        /// npm writes warnings such as <c>npm warn deprecated</c> to stderr even when it succeeds, so the exit code,
        /// not the stream, decides the severity. Stderr is held until npm exits, so it is not reported when npm
        /// cannot start or the run is cancelled.
        /// </remarks>
        /// <param name="arguments">Arguments passed to npm.</param>
        /// <param name="workingDirectory">The directory in which to run npm.</param>
        /// <param name="reporter">Receives npm's stdout and stderr lines.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The npm exit code.</returns>
        /// <exception cref="System.ComponentModel.Win32Exception">The npm process could not be started.</exception>
        /// <exception cref="InvalidOperationException">The process could not be started or its streams could not be read.</exception>
        public async Task<int> RunAndReportAsync(IReadOnlyList<string> arguments, string workingDirectory, IFunctionsReporter reporter, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(reporter);

            List<string> errorLines = [];
            int exitCode = await npmCli.RunStreamingAsync(arguments, workingDirectory, line => reporter.WriteLog(line), errorLines.Add, cancellationToken);

            FunctionsReportSeverity severity = exitCode == 0 ? FunctionsReportSeverity.Warning : FunctionsReportSeverity.Error;
            foreach (string line in errorLines)
            {
                reporter.WriteLog(line, severity);
            }

            return exitCode;
        }
    }
}
