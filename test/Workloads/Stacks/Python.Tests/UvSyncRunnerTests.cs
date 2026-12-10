// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public sealed class UvSyncRunnerTests
{
    private readonly UvLocator _locator = Substitute.For<UvLocator>();
    private readonly PythonProcessRunner _processes = Substitute.For<PythonProcessRunner>();

    [Fact]
    public async Task RunAsync_MissingUv_DoesNotLaunchProcess()
    {
        _locator.Find().Returns((string?)null);
        UvSyncRunner runner = new(_locator, _processes);

        (int ExitCode, bool Launched) result = await runner.RunAsync("project", _ => { }, _ => { }, TestContext.Current.CancellationToken);

        result.Should().Be((-1, false));
        _processes.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(-1, false)]
    public async Task RunAsync_UsesLocatedExecutableAndForwardsOutcome(int exitCode, bool launched)
    {
        _locator.Find().Returns("custom-uv");
        Action<string> stdout = _ => { };
        Action<string> stderr = _ => { };
        string[] expectedArguments = ["sync", "--project", "project"];
        using CancellationTokenSource cancellation = new();
        _processes.TryRunStreamingAsync(
            "custom-uv", Arg.Is<IReadOnlyList<string>>(args => args.SequenceEqual(expectedArguments)),
            "project", stdout, stderr, cancellation.Token).Returns(Task.FromResult((exitCode, launched)));
        UvSyncRunner runner = new(_locator, _processes);

        (int ExitCode, bool Launched) result = await runner.RunAsync("project", stdout, stderr, cancellation.Token);

        result.Should().Be((exitCode, launched));
        await _processes.Received(1).TryRunStreamingAsync(
            "custom-uv", Arg.Is<IReadOnlyList<string>>(args => args.SequenceEqual(expectedArguments)),
            "project", stdout, stderr, cancellation.Token);
    }

    [Fact]
    public async Task RunAsync_Canceled_DoesNotLocateOrLaunchUv()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        UvSyncRunner runner = new(_locator, _processes);

        await FluentActions.Awaiting(() => runner.RunAsync("project", _ => { }, _ => { }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        _locator.ReceivedCalls().Should().BeEmpty();
        _processes.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void Constructor_NullDependencies_Throws()
    {
        FluentActions.Invoking(() => new UvSyncRunner(null!, _processes)).Should().ThrowExactly<ArgumentNullException>();
        FluentActions.Invoking(() => new UvSyncRunner(_locator, null!)).Should().ThrowExactly<ArgumentNullException>();
    }
}
