// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Azure.Functions.Cli.Hosting.Events;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Commands.Start.Host;

internal sealed partial class HostProcessEventStream : IHostEventStream, IHostEventStreamLifecycle
{
    private readonly IHostProcess _process;
    private readonly IHostProcessOutputParser _parser;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _shutdownTimeout;
    private readonly IHostOutputInterceptor? _outputInterceptor;
    private readonly ILogger? _logger;
    private readonly Channel<HostLogEntry> _channel;
    private readonly Task<int> _exitTask;
    private readonly Task _stdoutTask;
    private readonly Task _stderrTask;
    private int _shutdownRequested;
    private int _disposed;

    public HostProcessEventStream(
        IHostProcess process,
        IHostProcessOutputParser parser,
        HostProcessLaunchInfo launchInfo,
        TimeSpan shutdownTimeout,
        TimeProvider? timeProvider = null,
        IHostOutputInterceptor? outputInterceptor = null,
        ILogger? logger = null)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        ArgumentNullException.ThrowIfNull(launchInfo);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _shutdownTimeout = shutdownTimeout;
        _outputInterceptor = outputInterceptor;
        _logger = logger;
        _channel = Channel.CreateUnbounded<HostLogEntry>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });

        WriteProcessStarted(launchInfo);
        _stdoutTask = ReadLinesAsync(_process.StandardOutput, HostProcessStreamNames.StandardOutput);
        _stderrTask = ReadLinesAsync(_process.StandardError, HostProcessStreamNames.StandardError);
        _exitTask = CompleteWhenProcessExitsAsync();
    }

    public async IAsyncEnumerable<HostLogEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await _channel.Reader.WaitToReadAsync(cancellationToken))
        {
            while (_channel.Reader.TryRead(out HostLogEntry? entry))
            {
                yield return entry;
            }
        }
    }

    public async Task RequestShutdownAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _shutdownRequested, 1) == 0 && !_process.HasExited)
        {
            try
            {
                await _process.StandardInput.DisposeAsync();
            }
            catch (InvalidOperationException) when (_process.HasExited)
            {
            }
        }

        Task completed = await Task.WhenAny(_exitTask, Task.Delay(_shutdownTimeout, cancellationToken));
        if (!ReferenceEquals(completed, _exitTask))
        {
            _process.KillTree();
        }

        await _exitTask.WaitAsync(cancellationToken);
    }

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        => _exitTask.WaitAsync(cancellationToken);

    /// <summary>
    /// Idempotent, best-effort shutdown safe to call from <c>await using</c> on any exit path.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await RequestShutdownAsync(CancellationToken.None);
        }
        catch
        {
            // Graceful shutdown failed; force-kill and let _exitTask complete so it doesn't go unobserved.
            try
            {
                _process.KillTree();
            }
            catch
            {
                // Process already gone.
            }
        }

        // Always await _exitTask so stdout/stderr drain before the process and interceptor are released.
        try
        {
            await _exitTask;
        }
        catch
        {
            // _exitTask may fault after KillTree; we only need it to finish, not succeed.
        }

        // Disposed only here so shutdown never observes a disposed process.
        await _process.DisposeAsync();
        if (_outputInterceptor is not null)
        {
            await _outputInterceptor.DisposeAsync();
        }
    }

    private void WriteProcessStarted(HostProcessLaunchInfo launchInfo)
    {
        var attributes = new Dictionary<string, object?>
        {
            [HostLogAttributeKeys.Stream] = HostProcessStreamNames.Cli,
            [HostLogAttributeKeys.HostVersion] = launchInfo.HostVersion,
        };

        bool waitForBoundAddress = launchInfo.Port == 0 || launchInfo.ListenUri.Scheme == Uri.UriSchemeHttps;
        if (!waitForBoundAddress)
        {
            attributes[HostLogAttributeKeys.HostListenUri] = launchInfo.ListenUri.ToString();
        }

        _channel.Writer.TryWrite(new HostLogEntry(
            _timeProvider.GetUtcNow(),
            "Host.Process",
            LogLevel.Information,
            default,
            waitForBoundAddress
                ? "Host process started. Waiting for the host to report its listening address."
                : $"Host process started. Listening on {launchInfo.ListenUri}",
            Exception: null,
            attributes));
    }

    private async Task ReadLinesAsync(TextReader reader, string streamName)
    {
        bool canIntercept = _outputInterceptor is not null
            && string.Equals(streamName, HostProcessStreamNames.StandardOutput, StringComparison.Ordinal);

        string? line;
        while ((line = await reader.ReadLineAsync()) is not null)
        {
            if (canIntercept)
            {
                try
                {
                    if (_outputInterceptor!.TryIntercept(line))
                    {
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    // Interceptor failure must not crash the event loop — let the line through.
                    if (_logger is not null)
                    {
                        LogInterceptorFailure(_logger, ex);
                    }
                }
            }

            HostLogEntry entry = _parser.ParseLine(streamName, line, _timeProvider.GetUtcNow());
            await _channel.Writer.WriteAsync(entry);
        }
    }

    private async Task<int> CompleteWhenProcessExitsAsync()
    {
        try
        {
            await _process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(_stdoutTask, _stderrTask);
            int exitCode = _process.ExitCode;
            _channel.Writer.TryComplete();
            return exitCode;
        }
        catch (Exception ex)
        {
            _channel.Writer.TryComplete(ex);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Output interceptor failed to process line; continuing without interception.")]
    private static partial void LogInterceptorFailure(ILogger logger, Exception ex);
}
