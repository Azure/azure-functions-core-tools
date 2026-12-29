// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class HostShellTests
{
    [Fact]
    public async Task RunAsync_RunsHostWithProvidedArguments()
    {
        var hostRunner = new TestHostRunner();
        var shell = new HostShell(hostRunner);

        int exitCode = await shell.RunAsync(
            ["--urls", "http://0.0.0.0:7072", "--hostid", "abc"],
            CancellationToken.None);

        exitCode.Should().Be(0);
        hostRunner.Args.Should().Equal(["--urls", "http://0.0.0.0:7072", "--hostid", "abc"]);
        hostRunner.EnableAuth.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_EnableAuth_RemovesShellArgumentAndEnablesHostAuth()
    {
        var hostRunner = new TestHostRunner();
        var shell = new HostShell(hostRunner);

        await shell.RunAsync(
            ["--urls", "http://0.0.0.0:7072", "--enable-auth", "--hostid", "abc"],
            CancellationToken.None);

        hostRunner.Args.Should().Equal(["--urls", "http://0.0.0.0:7072", "--hostid", "abc"]);
        hostRunner.EnableAuth.Should().BeTrue();
    }

    [Fact]
    public async Task RunAsync_PassesCancellationTokenToHost()
    {
        var hostRunner = new TestHostRunner();
        var shell = new HostShell(hostRunner);
        using CancellationTokenSource cancellationTokenSource = new();

        await shell.RunAsync([], cancellationTokenSource.Token);

        hostRunner.CancellationToken.Should().Be(cancellationTokenSource.Token);
    }

    [Fact]
    public async Task RunAsync_HttpsArguments_PassesOnlyExplicitEndpointAndPathsToRunner()
    {
        var hostRunner = new TestHostRunner();
        var shell = new HostShell(hostRunner);
        string certificate = Path.Combine(Path.GetTempPath(), "local cert.pfx");
        string passwordFile = Path.Combine(Path.GetTempPath(), "local password.txt");

        int exitCode = await shell.RunAsync(
            ["--https-endpoint", "[::1]:0", "--https-cert", certificate, "--https-password-file", passwordFile, "--hostid", "abc"],
            TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        hostRunner.Args.Should().Equal("--hostid", "abc");
        hostRunner.Https.Should().Be(new HostHttpsOptions(new IPEndPoint(IPAddress.IPv6Loopback, 0), certificate, passwordFile));
    }

    [Theory]
    [InlineData("--https-endpoint")]
    [InlineData("--https-endpoint", "127.0.0.1:0")]
    [InlineData("--https-cert", "<absolute-cert>")]
    [InlineData("--https-endpoint", "not-an-endpoint", "--https-cert", "<absolute-cert>")]
    [InlineData("--https-endpoint", "127.0.0.1:0", "--https-cert", "relative.pfx")]
    [InlineData("--https-endpoint", "127.0.0.1:0", "--https-cert", "<absolute-cert>", "--https-password-file")]
    [InlineData("--https-endpoint", "127.0.0.1:0", "--https-cert", "<absolute-cert>", "--https-password-file", "relative.txt")]
    public async Task RunAsync_MalformedHttpsArguments_DoesNotStartHost(params string[] args)
    {
        var hostRunner = new TestHostRunner();
        var shell = new HostShell(hostRunner);
        string certificate = Path.Combine(Path.GetTempPath(), "local cert.pfx");
        string[] hostArguments = [.. args.Select(arg => arg == "<absolute-cert>" ? certificate : arg)];

        int exitCode = await shell.RunAsync(hostArguments, TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        hostRunner.RunCalls.Should().Be(0);
    }

    private sealed class TestHostRunner : IFunctionsHostRunner
    {
        public IReadOnlyList<string> Args { get; private set; } = [];

        public bool EnableAuth { get; private set; }

        public HostHttpsOptions? Https { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public int RunCalls { get; private set; }

        public Task RunAsync(string[] args, bool enableAuth, HostHttpsOptions? https, CancellationToken cancellationToken)
        {
            RunCalls++;
            Args = args;
            EnableAuth = enableAuth;
            Https = https;
            CancellationToken = cancellationToken;
            return Task.CompletedTask;
        }
    }
}
