// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Azure.Functions.Cli.Commands.Start.Host;

namespace Azure.Functions.Cli.Commands.Start.Azurite.Launching;

/// <summary>
/// Wraps the native Azurite process, Unix supervisor, or Docker client.
/// </summary>
internal sealed class AzuriteProcess : IAzuriteProcess
{
    private static readonly TimeSpan _dockerStopTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _supervisorStopTimeout = TimeSpan.FromSeconds(5);

    private readonly Process _process;
    private readonly AzuriteLaunchMode _mode;
    private readonly string? _containerName;
    private readonly string _dockerCommand;
    private readonly Channel<string> _stdout;
    private readonly Channel<string> _stderr;
    private readonly object _stopLock = new();
    private readonly WindowsProcessJob? _job;
    private readonly Stream? _lifetimePipe;
    private int? _supervisedProcessId;
    private Task? _stopTask;
    private int _disposed;

    public AzuriteProcess(Process process, AzuriteLaunchMode mode, string? containerName = null, string dockerCommand = "docker", bool supervised = false)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _mode = mode;
        _lifetimePipe = supervised ? _process.StandardInput.BaseStream : null;

        // Like the host, native Azurite runs in a kill-on-close job on Windows, so it stops even when azfunc exits
        // without disposing it (a second Ctrl+C, a crash or a killed azfunc). It runs in its own hidden console, so
        // console Ctrl+C never reaches it.
        if (mode == AzuriteLaunchMode.Native)
        {
            _job = WindowsProcessJob.TryAssign(process);
        }
        _containerName = containerName;
        _dockerCommand = dockerCommand;

        _stdout = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = true,
        });
        _stderr = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = true,
        });

        _process.OutputDataReceived += OnStdoutLine;
        _process.ErrorDataReceived += OnStderrLine;

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public int ProcessId => _supervisedProcessId ?? _process.Id;

    internal async Task WaitForSupervisedLaunchAsync(string fileName, CancellationToken cancellationToken)
    {
        string? status = null;
        if (await _stdout.Reader.WaitToReadAsync(cancellationToken))
        {
            _stdout.Reader.TryRead(out status);
        }

        if (!int.TryParse(status, NumberStyles.None, CultureInfo.InvariantCulture, out int processId) || processId <= 0)
        {
            throw new AzuriteLaunchException(_mode, fileName, status ?? "The Azurite supervisor exited before reporting startup.");
        }

        _supervisedProcessId = processId;
    }

    // For tests only: reports whether the kill-on-close job was assigned. Don't build behavior on it.
    internal bool StopsWhenFuncExits => _job is not null;

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
    {
        await _process.WaitForExitAsync(cancellationToken);
        CompleteChannels();
        return _process.ExitCode;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_stopLock)
        {
            _stopTask ??= StopCoreAsync(cancellationToken);
            return _stopTask;
        }
    }

    public async IAsyncEnumerable<string> ReadStdoutLinesAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (string line in _stdout.Reader.ReadAllAsync(cancellationToken))
        {
            yield return line;
        }
    }

    public async IAsyncEnumerable<string> ReadStderrLinesAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (string line in _stderr.Reader.ReadAllAsync(cancellationToken))
        {
            yield return line;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync(CancellationToken.None);
        }
        catch
        {
            // Best-effort cleanup: stop has already done what it can. Swallowing
            // here keeps disposal from masking earlier failures.
        }

        _process.OutputDataReceived -= OnStdoutLine;
        _process.ErrorDataReceived -= OnStderrLine;
        CompleteChannels();
        _job?.Dispose();
        _process.Dispose();
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource? supervisorTimeout = _lifetimePipe is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        supervisorTimeout?.CancelAfter(_supervisorStopTimeout);

        if (_lifetimePipe is not null)
        {
            // Closing the pipe lets the supervisor stop its own group, even during startup.
            _lifetimePipe.Dispose();
        }
        else if (!_process.HasExited)
        {
            if (_mode == AzuriteLaunchMode.Docker && !string.IsNullOrEmpty(_containerName))
            {
                await TryGracefulDockerStopAsync(cancellationToken);
            }

            TryKillTree(_process);
        }

        try
        {
            await _process.WaitForExitAsync(supervisorTimeout?.Token ?? cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Caller wanted to bail out; the process may still be exiting in
            // the background. Disposal will continue to clean up handles.
        }

        CompleteChannels();
    }

    private async Task TryGracefulDockerStopAsync(CancellationToken cancellationToken)
    {
        ProcessStartInfo psi = new()
        {
            FileName = _dockerCommand,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("stop");
        psi.ArgumentList.Add("--time");
        psi.ArgumentList.Add(((int)_dockerStopTimeout.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(_containerName!);

        Process? stop = null;
        try
        {
            stop = Process.Start(psi);
        }
        catch
        {
            // If we cannot even start `docker stop`, the caller will fall back
            // to killing the parent docker process.
            return;
        }

        if (stop is null)
        {
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_dockerStopTimeout);
            try
            {
                await stop.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // `docker stop` is taking too long; fall through to force kill.
            }
        }
        finally
        {
            TryKillTree(stop);
            stop.Dispose();
        }
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort: the process may have exited between the check and
            // the kill, or we may not have permission. Either way there is
            // nothing more we can do here.
        }
    }

    private void OnStdoutLine(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is not null)
        {
            _stdout.Writer.TryWrite(e.Data);
        }
        else
        {
            _stdout.Writer.TryComplete();
        }
    }

    private void OnStderrLine(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is not null)
        {
            _stderr.Writer.TryWrite(e.Data);
        }
        else
        {
            _stderr.Writer.TryComplete();
        }
    }

    private void CompleteChannels()
    {
        _stdout.Writer.TryComplete();
        _stderr.Writer.TryComplete();
    }
}
