// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Python;

internal interface IUvSyncRunner
{
    public Task<(int ExitCode, bool Launched)> RunAsync(
        string workingDirectory, Action<string> onOutput, Action<string> onError, CancellationToken cancellationToken);
}

internal sealed class UvSyncRunner : IUvSyncRunner
{
    public Task<(int ExitCode, bool Launched)> RunAsync(
        string workingDirectory, Action<string> onOutput, Action<string> onError, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? uv = UvLocator.Find();
        return uv is null
            ? Task.FromResult((-1, false))
            : PythonProcessRunner.TryRunStreamingAsync(uv, ["sync"], workingDirectory, onOutput, onError, cancellationToken);
    }
}
