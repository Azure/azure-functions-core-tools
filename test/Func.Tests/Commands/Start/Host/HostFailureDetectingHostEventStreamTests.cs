// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting.Events;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Tests.Commands.Start.Host;

public class HostFailureDetectingHostEventStreamTests
{
    [Fact]
    public async Task EntryLabelledHostFailed_IsRecorded_AndPassesThrough()
    {
        var inner = new InMemoryHostEventStream();
        inner.Write(Entry("Host started.", kind: null));
        inner.Write(Entry("The host failed.", kind: CliEventKinds.HostFailed));
        inner.Complete();

        await using var stream = new HostFailureDetectingHostEventStream(inner, entry => entry.Message);
        List<HostLogEntry> observed = await DrainAsync(stream);

        observed.Should().HaveCount(2);
        stream.Failure.Should().NotBeNull();
        stream.Failure!.Message.Should().Be("The host failed.");
    }

    [Fact]
    public async Task WaitForExitAsync_AfterAHostFailure_ThrowsGracefulExceptionWithBuiltMessage()
    {
        var inner = new InMemoryHostEventStream();
        inner.Write(Entry("The host failed.", kind: CliEventKinds.HostFailed));
        inner.Complete();

        await using var stream = new HostFailureDetectingHostEventStream(inner, entry => $"Failed: {entry.Message}");
        await DrainAsync(stream);

        var ex = (await FluentActions.Awaiting(() => stream.WaitForExitAsync(CancellationToken.None))
            .Should().ThrowAsync<GracefulException>()).Which;
        ex.Message.Should().Be("Failed: The host failed.");
    }

    [Fact]
    public async Task UnlabelledEntry_IsNotAFailure_EvenWithFailureText()
    {
        var inner = new InMemoryHostEventStream();
        inner.Write(Entry("Exceeded language worker restart retry count for runtime:node.", kind: null));
        inner.Complete();

        await using var stream = new HostFailureDetectingHostEventStream(inner, entry => entry.Message);
        await DrainAsync(stream);

        stream.Failure.Should().BeNull();
        (await stream.WaitForExitAsync(CancellationToken.None)).Should().Be(0);
    }

    private static async Task<List<HostLogEntry>> DrainAsync(IHostEventStream stream)
    {
        List<HostLogEntry> entries = [];
        await foreach (HostLogEntry entry in stream.ReadAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        return entries;
    }

    private static HostLogEntry Entry(string message, string? kind)
        => new(
            DateTimeOffset.UtcNow,
            "Host.Process",
            LogLevel.Error,
            default,
            message,
            Exception: null,
            kind is null
                ? HostLogEntry.EmptyAttributes
                : new Dictionary<string, object?> { [HostLogAttributeKeys.CliEventKind] = kind });
}
