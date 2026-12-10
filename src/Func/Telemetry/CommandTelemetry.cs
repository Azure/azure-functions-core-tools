// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Scopes telemetry for a single CLI invocation: the command activity, its duration metric, and the
/// export pipeline. Disposal ends the activity before shutting the pipeline down, so both are persisted.
/// </summary>
internal sealed class CommandTelemetry : IDisposable
{
    private readonly IDisposable? _pipeline;
    private readonly Stopwatch _stopwatch;
    private bool _completed;
    private bool _disposed;

    /// <summary>
    /// Starts the command activity. Pass the pipeline already built so the activity is sampled.
    /// </summary>
    /// <param name="pipeline">The export pipeline to shut down on dispose, or <c>null</c> when telemetry is disabled.</param>
    public CommandTelemetry(IDisposable? pipeline)
    {
        _pipeline = pipeline;
        _stopwatch = Stopwatch.StartNew();
        Activity = CliTelemetry.Trace.StartCommandActivity();
    }

    /// <summary>
    /// Creates command telemetry with an export pipeline when telemetry is enabled.
    /// </summary>
    public static CommandTelemetry Create(TelemetryExportSettings? settings)
        => new(settings is null ? null : new TelemetryPipelineFactory().CreateCommandPipeline(settings));

    /// <summary>
    /// Gets the command activity, or <c>null</c> when nothing is listening.
    /// </summary>
    public Activity? Activity { get; }

    /// <summary>
    /// Ends the command activity and records the command metric. Subsequent calls are ignored.
    /// </summary>
    public void Complete(string commandName, int exitCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);

        if (_completed)
        {
            return;
        }

        _completed = true;
        _stopwatch.Stop();
        Activity?.Dispose();
        CliTelemetry.Metric.RecordCommand(commandName, exitCode, _stopwatch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Ends the activity if <see cref="Complete"/> was not called, then shuts the pipeline down,
    /// persisting pending telemetry to offline storage.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Activity?.Dispose();
        _pipeline?.Dispose();
    }
}
