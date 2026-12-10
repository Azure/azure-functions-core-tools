// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Threading.Channels;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Commands.Start.Initialization;

/// <summary>
/// Bridges synchronous project reports into the asynchronous initialization renderer.
/// </summary>
internal sealed class FunctionsProjectHostRunReporter : IFunctionsReporter, IAsyncDisposable
{
    private readonly StartInitializationStepContext _context;
    private readonly CancellationToken _cancellationToken;
    private readonly Channel<Func<CancellationToken, Task>> _reports = Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });
    private readonly Task _reader;
    private readonly LogLineWriter _output;
    private readonly LogLineWriter _error;

    public FunctionsProjectHostRunReporter(StartInitializationStepContext context, CancellationToken cancellationToken)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _cancellationToken = cancellationToken;
        _output = new(this, FunctionsReportSeverity.Info);
        _error = new(this, FunctionsReportSeverity.Error);
        _reader = Task.Run(ProcessReportsAsync, CancellationToken.None);
    }

    /// <inheritdoc />
    /// <remarks>Each line becomes an initialization log event at <see cref="FunctionsReportSeverity.Info"/>.</remarks>
    public TextWriter Output => _output;

    /// <inheritdoc />
    /// <remarks>
    /// Each line becomes an initialization log event at <see cref="FunctionsReportSeverity.Error"/>, as stderr lines were reported
    /// before. Plain and compact output show the line without a prefix; JSON output reports <c>"severity":"error"</c>. Lines are
    /// reported as they arrive, before the exit code is known, so the severity can't depend on it.
    /// </remarks>
    public TextWriter Error => _error;

    public void ReportStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        Enqueue(ct => _context.ReportStatusAsync(message, ct));
    }

    public void WriteLog(string line, FunctionsReportSeverity severity = FunctionsReportSeverity.Info)
    {
        if (line is null)
        {
            return;
        }

        Enqueue(ct => _context.ReportLogAsync(line, severity, ct));
    }

    public async Task CompleteAsync()
    {
        _output.Flush();
        _error.Flush();
        _reports.Writer.TryComplete();
        await _reader;
    }

    public async ValueTask DisposeAsync()
        => await CompleteAsync();

    private void Enqueue(Func<CancellationToken, Task> report)
    {
        if (!_reports.Writer.TryWrite(report))
        {
            return;
        }
    }

    private async Task ProcessReportsAsync()
    {
        await foreach (Func<CancellationToken, Task> report in _reports.Reader.ReadAllAsync(CancellationToken.None))
        {
            try
            {
                await report(_cancellationToken);
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception)
            {
                // Project reporting is best-effort UI feedback; renderer failures must not escape into workload preparation.
            }
        }
    }

    /// <summary>
    /// Reports each line written to it through <see cref="FunctionsProjectHostRunReporter.WriteLog"/>, without its line terminator.
    /// <see cref="Flush"/> reports a pending partial line.
    /// </summary>
    private sealed class LogLineWriter(FunctionsProjectHostRunReporter reporter, FunctionsReportSeverity severity) : TextWriter
    {
        private readonly StringBuilder _line = new();
        private readonly Lock _gate = new();

        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value)
        {
            lock (_gate)
            {
                Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            lock (_gate)
            {
                foreach (char c in value)
                {
                    Append(c);
                }
            }
        }

        public override void Flush()
        {
            lock (_gate)
            {
                if (_line.Length > 0)
                {
                    ReportLine();
                }
            }
        }

        private void Append(char value)
        {
            if (value == '\n')
            {
                ReportLine();
                return;
            }

            _line.Append(value);
        }

        private void ReportLine()
        {
            if (_line.Length > 0 && _line[^1] == '\r')
            {
                _line.Length--;
            }

            reporter.WriteLog(_line.ToString(), severity);
            _line.Clear();
        }
    }
}
