// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Python;

internal interface IUvSyncRunner
{
    public Task<(int ExitCode, bool Launched)> RunAsync(
        string workingDirectory, Action<string> onOutput, Action<string> onError, CancellationToken cancellationToken);
}

internal sealed class UvSyncRunner(UvLocator locator, PythonProcessRunner processes) : IUvSyncRunner
{
    private readonly UvLocator _locator = locator ?? throw new ArgumentNullException(nameof(locator));
    private readonly PythonProcessRunner _processes = processes ?? throw new ArgumentNullException(nameof(processes));

    public Task<(int ExitCode, bool Launched)> RunAsync(
        string workingDirectory, Action<string> onOutput, Action<string> onError, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? uv = _locator.Find();
        return uv is null
            ? Task.FromResult((-1, false))
            : _processes.TryRunStreamingAsync(
                uv, ["sync", "--project", workingDirectory], workingDirectory, onOutput, onError, cancellationToken);
    }
}
