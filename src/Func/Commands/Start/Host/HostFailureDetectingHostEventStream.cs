// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using Azure.Functions.Cli.Hosting.Events;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Wraps the host event stream and records the first entry the host labels as a host failure.
/// The host exits 0 after reporting one, so this is the only way the run can learn it failed.
/// Entries flow through untouched.
/// </summary>
internal sealed class HostFailureDetectingHostEventStream(IHostEventStream inner) : IHostEventStream, IHostEventStreamLifecycle
{
    private readonly IHostEventStream _inner = inner ?? throw new ArgumentNullException(nameof(inner));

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

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        => _inner is IHostEventStreamLifecycle lifecycle ? lifecycle.WaitForExitAsync(cancellationToken) : Task.FromResult(0);

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
