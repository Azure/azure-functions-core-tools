// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public sealed class NpmCliRunnerTests
{
    [Fact]
    public async Task RunStreamingAsync_BuildsNpmCommandAndStreamsOutput()
    {
        CapturingRunner runner = new();
        List<string> output = [];
        List<string> errors = [];
        string workingDirectory = Path.GetTempPath();

        int exitCode = await runner.RunStreamingAsync(
            ["install", "--no-audit"], workingDirectory, output.Add, errors.Add, TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        runner.StartInfo.Should().NotBeNull();
        runner.StartInfo!.FileName.Should().Be(OperatingSystem.IsWindows() ? "cmd.exe" : "npm");
        runner.StartInfo.WorkingDirectory.Should().Be(workingDirectory);
        runner.StartInfo.UseShellExecute.Should().BeFalse();
        runner.StartInfo.RedirectStandardOutput.Should().BeTrue();
        runner.StartInfo.RedirectStandardError.Should().BeTrue();
        string[] expectedArguments = OperatingSystem.IsWindows()
            ? ["/d", "/c", "npm", "install", "--no-audit"]
            : ["install", "--no-audit"];
        runner.StartInfo.ArgumentList.Should().Equal(expectedArguments);
        output.Should().Equal("stdout");
        errors.Should().Equal("stderr");
    }

    [Fact]
    public async Task RunStreamingAsync_AlreadyCancelled_DoesNotStartProcess()
    {
        CapturingRunner runner = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await FluentActions.Awaiting(() => runner.RunStreamingAsync(
            ["install"], Path.GetTempPath(), _ => { }, _ => { }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        runner.StartInfo.Should().BeNull();
    }

    private sealed class CapturingRunner : NpmCliRunner
    {
        public ProcessStartInfo? StartInfo { get; private set; }

        protected override Task<int> RunProcessAsync(
            ProcessStartInfo startInfo, Action<string> onOutputLine, Action<string> onErrorLine, CancellationToken cancellationToken)
        {
            StartInfo = startInfo;
            onOutputLine("stdout");
            onErrorLine("stderr");
            return Task.FromResult(0);
        }
    }
}
