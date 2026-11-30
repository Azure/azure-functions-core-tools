// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Xml.Linq;

namespace Azure.Functions.Cli.EndToEnd.Tests;

public sealed class DotNetJourneyTests(ITestOutputHelper output)
{
    private const string DotNetPackageVariable = "FUNC_E2E_DOTNET_PACKAGE";
    private const string HostPackageVariable = "FUNC_E2E_HOST_PACKAGE";
    private const string DotNetPackageId = "Azure.Functions.Cli.Workloads.DotNet";
    private const string HostPackageId = "Azure.Functions.Cli.Workloads.Host";

    public static bool HasWorkloadPackageInput => Environment.GetEnvironmentVariable(DotNetPackageVariable) is not null
        || Environment.GetEnvironmentVariable(HostPackageVariable) is not null;

    [Fact(Skip = "Set FUNC_E2E_DOTNET_PACKAGE and FUNC_E2E_HOST_PACKAGE to run the .NET end-to-end test.", SkipUnless = nameof(HasWorkloadPackageInput))]
    public async Task DotNet_InstalledWorkloads_InitAndRunHelloWorld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string dotnetPackage = GetPackagePath(DotNetPackageVariable, DotNetPackageId);
        string hostPackage = GetPackagePath(HostPackageVariable, HostPackageId);
        using CliTestSession cli = new();

        await RunAsync(["workload", "install", dotnetPackage, "--allow-untrusted"]);
        await RunAsync(["workload", "install", hostPackage, "--allow-untrusted"]);

        using var inventory = JsonDocument.Parse(await RunAsync(["workload", "list", "--json"]));
        var installed = inventory.RootElement.EnumerateArray().ToDictionary(
            item => item.GetProperty("packageId").GetString()!,
            item => item.GetProperty("packageVersion").GetString()!);
        installed.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [DotNetPackageId] = GetVersion(dotnetPackage, DotNetPackageId),
            [HostPackageId] = GetVersion(hostPackage, HostPackageId),
        });

        await RunAsync(["init", "--stack", "dotnet", "--language", "csharp", "--name", "EndToEndApp", "--no-telemetry"]);
        File.Exists(Path.Combine(cli.ProjectPath, "EndToEndApp.csproj")).Should().BeTrue();
        File.Exists(Path.Combine(cli.ProjectPath, "host.json")).Should().BeTrue();

        string restoreSource = Environment.GetEnvironmentVariable("FUNC_E2E_NUGET_SOURCE") ?? "https://api.nuget.org/v3/index.json";
        XElement nugetConfig = new("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "end-to-end"), new XAttribute("value", restoreSource))));
        await File.WriteAllTextAsync(Path.Combine(cli.ProjectPath, "NuGet.Config"), nugetConfig.ToString(), cancellationToken);

        int port = GetLoopbackPort();
        using HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readiness.CancelAfter(TimeSpan.FromMinutes(2));
        CliTestSession.RunningCli host = await cli.StartAsync(
            ["run", "--offline", "--no-azurite", "--format", "plain", "--port", port.ToString(CultureInfo.InvariantCulture)],
            readiness.Token);
        string response;
        try
        {
            await using (host)
            {
                response = await WaitForFunctionAsync(host, client, new Uri($"http://127.0.0.1:{port}/api/HelloWorld"), readiness.Token);
            }
        }
        finally
        {
            if (host.Completion.IsCompletedSuccessfully)
            {
                CliTestSession.CliResult result = await host.Completion;
                output.WriteLine($"Host exit: {result.ExitCode}\nstdout:\n{result.StandardOutput}\nstderr:\n{result.StandardError}");
            }
        }

        response.Should().Be("Hello, world!");
        using TcpClient probe = new();
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        shutdown.CancelAfter(TimeSpan.FromSeconds(5));
        Func<Task> connect = async () => await probe.ConnectAsync(IPAddress.Loopback, port, shutdown.Token);
        (await connect.Should().ThrowAsync<SocketException>()).Which.SocketErrorCode.Should().Be(SocketError.ConnectionRefused);

        async Task<string> RunAsync(string[] arguments)
        {
            CliTestSession.CliResult result = await cli.InvokeAsync(arguments, cancellationToken);
            output.WriteLine($"func {string.Join(' ', arguments)}: {result.ExitCode}\nstdout:\n{result.StandardOutput}\nstderr:\n{result.StandardError}");
            result.ExitCode.Should().Be(0);
            return result.StandardOutput;
        }
    }

    private static async Task<string> WaitForFunctionAsync(
        CliTestSession.RunningCli host, HttpClient client, Uri endpoint, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (host.Completion.IsCompleted)
            {
                CliTestSession.CliResult result = await host.Completion;
                throw new InvalidOperationException($"func run exited with code {result.ExitCode} before invoking the function.");
            }

            try
            {
                using HttpResponseMessage response = await client.GetAsync(endpoint, cancellationToken);
                if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable))
                {
                    response.StatusCode.Should().Be(HttpStatusCode.OK);
                    return await response.Content.ReadAsStringAsync(cancellationToken);
                }
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                // The host has not started listening yet.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
    }

    private static int GetLoopbackPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string GetPackagePath(string variable, string packageId)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        if (path is null || !Path.IsPathFullyQualified(path) || !File.Exists(path)
            || !Path.GetFileName(path).StartsWith($"{packageId}.", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(path), ".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{variable} must be the absolute path to a local {packageId} .nupkg.");
        }

        return path;
    }

    private static string GetVersion(string path, string packageId) =>
        Path.GetFileNameWithoutExtension(path)[(packageId.Length + 1)..];
}
