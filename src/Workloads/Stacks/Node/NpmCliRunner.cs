// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Executes npm in a child process.
/// </summary>
internal class NpmCliRunner : INpmCliRunner
{
    /// <inheritdoc />
    public Task<int> RunStreamingAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Action<string> onOutputLine,
        Action<string> onErrorLine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(onOutputLine);
        ArgumentNullException.ThrowIfNull(onErrorLine);
        cancellationToken.ThrowIfCancellationRequested();

        bool isWindows = OperatingSystem.IsWindows();
        ProcessStartInfo startInfo = new()
        {
            FileName = isWindows ? "cmd.exe" : "npm",
            WorkingDirectory = workingDirectory,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (isWindows)
        {
            // npm.cmd requires the command interpreter; /d ignores user AutoRun commands.
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("npm");
        }

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return RunProcessAsync(startInfo, onOutputLine, onErrorLine, cancellationToken);
    }

    /// <summary>
    /// Starts the prepared npm process, streams its output, and kills it if it is still running on exit.
    /// </summary>
    /// <param name="startInfo">The fully configured process start information.</param>
    /// <param name="onOutputLine">Receives stdout lines.</param>
    /// <param name="onErrorLine">Receives stderr lines.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The process exit code.</returns>
    /// <exception cref="Win32Exception">The npm process could not be started.</exception>
    /// <exception cref="InvalidOperationException">The process could not be started or its streams could not be read.</exception>
    protected virtual async Task<int> RunProcessAsync(
        ProcessStartInfo startInfo,
        Action<string> onOutputLine,
        Action<string> onErrorLine,
        CancellationToken cancellationToken)
    {
        using Process process = new() { StartInfo = startInfo };

        TaskCompletionSource stdoutComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stderrComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutComplete.TrySetResult();
            }
            else
            {
                onOutputLine(e.Data);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrComplete.TrySetResult();
            }
            else
            {
                onErrorLine(e.Data);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start 'npm' process.");
        }

        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);

            // WaitForExitAsync can complete before the trailing output callbacks.
            await stdoutComplete.Task;
            await stderrComplete.Task;
            return process.ExitCode;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Best-effort cleanup must not mask the original outcome.
            }
            catch (Win32Exception)
            {
                // The process may have exited between the check and termination.
            }
        }
    }
}
