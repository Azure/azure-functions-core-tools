// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Commands.Start.Azurite.Launching;

internal partial class UnixAzuriteSupervisor
{
    internal const string InvocationArgument = "--internal-azurite-supervisor";

    internal async Task<int> RunAsync(string executable, string[] arguments, Stream owner, Stream stdout, Stream stderr, CancellationToken cancellationToken)
    {
        using StreamWriter status = new(stdout, leaveOpen: true) { AutoFlush = true };
        if (!OwnsSession())
        {
            await status.WriteLineAsync("The Azurite supervisor must run in a dedicated session.".AsMemory(), cancellationToken);
            return 1;
        }

        // Only azfunc owns the write end. Its exit closes the pipe even if no cleanup runs.
        Task<int> ownerClosed = owner.ReadAsync(new byte[1], cancellationToken).AsTask();
        if (ownerClosed.IsCompleted)
        {
            await ownerClosed;
            return 1;
        }

        using SafeFileHandle nullInput = File.OpenNullHandle();
        using Process process = new()
        {
            StartInfo = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                StandardInputHandle = nullInput,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        try
        {
            if (!process.Start())
            {
                await status.WriteLineAsync($"Failed to start Azurite via '{executable}'.".ReplaceLineEndings(" ").AsMemory(), cancellationToken);
                return 1;
            }
        }
        catch (Win32Exception ex)
        {
            string message = $"Failed to start Azurite via '{executable}': {ex.Message}";
            await status.WriteLineAsync(message.ReplaceLineEndings(" ").AsMemory(), cancellationToken);
            return 1;
        }

        bool exitedNormally = false;
        try
        {
            await status.WriteLineAsync(process.Id.ToString(CultureInfo.InvariantCulture).AsMemory(), cancellationToken);
            var output = Task.WhenAll(
                process.StandardOutput.BaseStream.CopyToAsync(stdout, cancellationToken),
                process.StandardError.BaseStream.CopyToAsync(stderr, cancellationToken));
            Task exited = process.WaitForExitAsync(cancellationToken);
            Task completed = await Task.WhenAny(ownerClosed, exited, output);
            if (completed == output)
            {
                await output;
                await Task.WhenAny(ownerClosed, exited);
            }

            if (ownerClosed.IsCompleted)
            {
                await ownerClosed;
                return 1;
            }

            await exited;
            int exitCode = process.ExitCode;
            // A descendant can inherit the output handles even after Azurite itself exits.
            await Task.WhenAny(ownerClosed, output, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken));
            if (ownerClosed.IsCompleted)
            {
                await ownerClosed;
                return 1;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!output.IsCompleted)
            {
                return 1;
            }

            await output;
            exitedNormally = true;
            return exitCode;
        }
        finally
        {
            if (!exitedNormally)
            {
                // Signal our own group rather than a remembered PID that the OS could reuse.
                KillOwnedGroup();
            }
        }
    }

    protected virtual bool OwnsSession() => GetSession(0) == Environment.ProcessId && GetProcessGroup() == Environment.ProcessId;

    protected virtual void KillOwnedGroup()
    {
        const int sigkill = 9;
        if (Kill(0, sigkill) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Failed to stop the managed Azurite process group.");
        }
    }

    [LibraryImport("libc", EntryPoint = "getsid")]
    private static partial int GetSession(int pid);

    [LibraryImport("libc", EntryPoint = "getpgrp")]
    private static partial int GetProcessGroup();

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
