// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Runs the hidden <c>func __upload-telemetry</c> command: uploads telemetry that earlier CLI
/// processes persisted to offline storage, then exits once storage is empty or its lifetime ends.
/// </summary>
/// <remarks>
/// Dispatched from <c>Program</c> before the host and workloads are built, so it never appears in
/// the parser and records no telemetry of its own.
/// </remarks>
internal sealed class TelemetryUploader(
    TelemetryExportSettings settings,
    ITelemetryStorage storage,
    ITelemetryPipelineFactory pipelineFactory,
    TimeProvider timeProvider,
    TelemetryUploaderOptions? options = null)
{
    public const string CommandName = "__upload-telemetry";

    /// <summary>
    /// Resolves uploader settings and runs the hidden background uploader without initializing the CLI host.
    /// </summary>
    public static async Task<int> RunAsync()
    {
        // Re-check opt-out: the user may have opted out since the uploader was launched.
        if (TelemetryExportSettings.Resolve() is not TelemetryExportSettings settings)
        {
            return 0;
        }

        // Detached with no console: there is no Ctrl+C to observe, and a kill just leaves the
        // remaining telemetry in storage for the next uploader.
        TelemetryUploader uploader = new(settings, new TelemetryStorage(settings), new TelemetryPipelineFactory(), TimeProvider.System);
        return await uploader.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// Starts the detached uploader when persisted telemetry is available, without waiting for network delivery.
    /// </summary>
    public static void LaunchBackground(TelemetryExportSettings? settings, string commandName)
    {
        if (settings is not null)
        {
            new TelemetryUploaderLauncher(new TelemetryStorage(settings), new UploaderProcessStarter()).TryLaunch(commandName);
        }
    }

    private readonly TelemetryExportSettings _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryPipelineFactory _pipelineFactory = pipelineFactory ?? throw new ArgumentNullException(nameof(pipelineFactory));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly TelemetryUploaderOptions _options = options ?? new();

    /// <summary>
    /// Returns <c>true</c> when the arguments invoke the hidden upload command and nothing else.
    /// </summary>
    public static bool IsUploadInvocation(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Count == 1 && string.Equals(args[0], CommandName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Uploads persisted telemetry until storage is empty or <see cref="TelemetryUploaderOptions.MaxLifetime"/> elapses.
    /// Exits immediately when another uploader is already running.
    /// </summary>
    /// <returns>Always <c>0</c>; upload failures leave telemetry in storage for a later attempt.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        long started = _timeProvider.GetTimestamp();
        bool cancellationRequested = false;

        while (_timeProvider.GetElapsedTime(started) < _options.MaxLifetime && !cancellationRequested)
        {
            using (IDisposable? uploaderLock = _storage.TryAcquireUploaderLock())
            {
                if (uploaderLock is null)
                {
                    return 0;
                }

                if (_storage.HasPendingTelemetry())
                {
                    using ITelemetryUploadSession session = _pipelineFactory.CreateUploadSession(_settings);
                    try
                    {
                        while (_timeProvider.GetElapsedTime(started) < _options.MaxLifetime)
                        {
                            await Task.Delay(_options.PollInterval, _timeProvider, cancellationToken);
                            if (!_storage.HasPendingTelemetry())
                            {
                                break;
                            }

                            // Each upload also reclaims blobs whose lease expired, e.g. ones a CLI process
                            // leased as it exited, without waiting for the exporter's own retry timer.
                            session.RequestUpload();
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Stopping early is fine: anything not uploaded stays in storage for the next uploader.
                        cancellationRequested = true;
                    }
                }
            }

            // A foreground process can persist telemetry after the empty check but before this
            // uploader releases its lock. Recheck after release so this process or a successor drains it.
            if (cancellationRequested || !_storage.HasPendingTelemetry())
            {
                return 0;
            }
        }

        return 0;
    }
}
