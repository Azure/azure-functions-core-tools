// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting.Events;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Wraps the host event stream and records the first entry the host labels as a host failure.
/// The host exits 0 after reporting one, so the failure is raised when the host's exit is awaited.
/// Entries flow through untouched.
/// </summary>
internal sealed class HostFailureDetectingHostEventStream(IHostEventStream inner, Func<HostLogEntry, string> buildFailureMessage)
    : IHostEventStream, IHostEventStreamLifecycle
{
    private readonly IHostEventStream _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly Func<HostLogEntry, string> _buildFailureMessage = buildFailureMessage ?? throw new ArgumentNullException(nameof(buildFailureMessage));

    /// <summary>The first entry labelled <see cref="CliEventKinds.HostFailed"/>, or <see langword="null"/> if none was seen.</summary>
    public HostLogEntry? Failure { get; private set; }

    public async IAsyncEnumerable<HostLogEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (HostLogEntry entry in _inner.ReadAsync(cancellationToken))
        {
            if (Failure is null && entry.GetAttribute<string>(HostLogAttributeKeys.CliEventKind) == CliEventKinds.HostFailed)
            {
                Failure = entry;
            }

            yield return entry;
        }
    }

    public Task RequestShutdownAsync(CancellationToken cancellationToken)
        => _inner is IHostEventStreamLifecycle lifecycle ? lifecycle.RequestShutdownAsync(cancellationToken) : Task.CompletedTask;

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
    {
        int exitCode = _inner is IHostEventStreamLifecycle lifecycle ? await lifecycle.WaitForExitAsync(cancellationToken) : 0;
        if (Failure is { } failure)
        {
            throw new GracefulException(_buildFailureMessage(failure), isUserError: true);
        }

        return exitCode;
    }

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
