// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.EndToEnd.Tests;

public sealed class DotNetCliSessionFixture : IAsyncDisposable
{
    private static readonly string[] _requiredPackageIds =
    [
        "Azure.Functions.Cli.Workloads.DotNet",
        "Azure.Functions.Cli.Workloads.Host",
    ];

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lazy<Task<ICliTestClient>> _client;
    private CliTestSession? _session;

    public DotNetCliSessionFixture(WorkloadFeedFixture feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        _client = new(() => PrepareClientAsync(feed, _lifetime.Token));
    }

    internal Task<ICliTestClient> GetClientAsync(CancellationToken cancellationToken) =>
        _client.Value.WaitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        if (_client.IsValueCreated)
        {
            await Task.WhenAny(_client.Value);
        }

        _lifetime.Dispose();
        _session?.Dispose();
    }

    private async Task<ICliTestClient> PrepareClientAsync(WorkloadFeedFixture feed, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> packages = await feed.GetPackagesAsync(cancellationToken);
        // The shared feed can contain other stacks; install only what the .NET journey uses.
        Dictionary<string, string> required = _requiredPackageIds.ToDictionary(
            id => id,
            id => packages.TryGetValue(id, out string? path)
                ? path
                : throw new InvalidOperationException($"The workload feed did not pack '{id}'."));
        CliTestSession session = _session = new();
        await session.InstallWorkloadsAsync(required, cancellationToken);
        return session;
    }
}
