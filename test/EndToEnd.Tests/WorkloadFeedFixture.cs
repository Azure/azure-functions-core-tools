// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.EndToEnd.Tests;

[assembly: AssemblyFixture(typeof(WorkloadFeedFixture))]

namespace Azure.Functions.Cli.EndToEnd.Tests;

public sealed class WorkloadFeedFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lazy<Task<IReadOnlyDictionary<string, string>>> _packages;
    private DirectoryInfo? _root;

    public WorkloadFeedFixture() => _packages = new(() => PackAsync(_lifetime.Token));

    internal Task<IReadOnlyDictionary<string, string>> GetPackagesAsync(CancellationToken cancellationToken) =>
        _packages.Value.WaitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        if (_packages.IsValueCreated)
        {
            // Consumers observe setup failures; teardown only waits for their work to stop.
            await Task.WhenAny(_packages.Value);
        }

        _lifetime.Dispose();
        _root?.Delete(recursive: true);
    }

    private async Task<IReadOnlyDictionary<string, string>> PackAsync(CancellationToken cancellationToken)
    {
        DirectoryInfo root = _root = Directory.CreateTempSubdirectory("func-e2e-feed-");
        Dictionary<string, string> packages = [];
        await PackAsync("Stacks/DotNet/Workloads.DotNet.csproj", "DotNet", null);
        await PackAsync("Host/Workloads.Host.csproj", "Host", CliTestSession.WindowsX64);
        return packages;

        async Task PackAsync(string project, string workload, string? runtimeIdentifier)
        {
            string packageId = $"Azure.Functions.Cli.Workloads.{workload}";
            packages.Add(packageId, await CliTestSession.PackWorkloadAsync(
                root, Path.Combine("src", "Workloads", project), packageId, runtimeIdentifier, cancellationToken));
        }
    }
}
