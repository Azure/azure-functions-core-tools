// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Runs npm commands with streaming output.
/// </summary>
internal interface INpmCliRunner
{
    /// <summary>
    /// Runs npm and returns its exit code after both output streams have drained.
    /// </summary>
    /// <param name="arguments">Arguments passed to npm.</param>
    /// <param name="workingDirectory">The directory in which to run npm.</param>
    /// <param name="onOutputLine">Receives stdout lines, serialized per stream.</param>
    /// <param name="onErrorLine">Receives stderr lines, potentially concurrently with stdout.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The process exit code.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The npm process could not be started.</exception>
    /// <exception cref="InvalidOperationException">The process could not be started or its streams could not be read.</exception>
    public Task<int> RunStreamingAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Action<string> onOutputLine,
        Action<string> onErrorLine,
        CancellationToken cancellationToken);
}
