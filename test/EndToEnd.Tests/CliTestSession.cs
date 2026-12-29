// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Azure.Functions.Cli.EndToEnd.Tests;

internal interface ICliTestClient
{
    public Task<string> RunCheckedAsync(string workspace, IReadOnlyList<string> arguments, ITestOutputHelper? output, CancellationToken cancellationToken);

    public Task<CliTestSession.RunningCli> StartAsync(string workspace, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

internal sealed class CliTestSession : ICliTestClient, IDisposable
{
    internal const string WindowsX64 = "win-x64";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-e2e-");

    internal string AssemblyPath { get; } = GetBuildMetadata("CliProductAssemblyPath");

    internal static string RepositoryPath => GetBuildMetadata("RepositoryPath");

    internal string RootPath => _root.FullName;

    public static bool IsWindowsX64 => RuntimeInformation.RuntimeIdentifier == WindowsX64;

    internal async Task InstallWorkloadsAsync(IReadOnlyDictionary<string, string> packages, CancellationToken cancellationToken)
    {
        Dictionary<string, string> expected = [];
        foreach ((string packageId, string packagePath) in packages)
        {
            await RunCheckedAsync(RootPath, ["workload", "install", packagePath, "--allow-untrusted"], null, cancellationToken);
            expected.Add(packageId, Path.GetFileNameWithoutExtension(packagePath)[(packageId.Length + 1)..]);
        }

        using var inventory = JsonDocument.Parse(await RunCheckedAsync(RootPath, ["workload", "list", "--format", "json"], null, cancellationToken));
        var installed = inventory.RootElement.EnumerateArray().ToDictionary(
            item => item.GetProperty("packageId").GetString()!,
            item => item.GetProperty("packageVersion").GetString()!);
        installed.Should().BeEquivalentTo(expected);
    }

    public async Task<string> RunCheckedAsync(
        string workspace, IReadOnlyList<string> arguments, ITestOutputHelper? output, CancellationToken cancellationToken)
    {
        CliResult result = await InvokeAsync(workspace, arguments, cancellationToken);
        string command = $"azfunc {string.Join(' ', arguments)}";
        output?.WriteLine($"{command}: {result.ExitCode}\nstdout:\n{result.StandardOutput}\nstderr:\n{result.StandardError}");
        result.ExitCode.Should().Be(0, "{0} must succeed.\nstdout:\n{1}\nstderr:\n{2}", command, result.StandardOutput, result.StandardError);
        return result.StandardOutput;
    }

    internal static async Task AssertHttpFunctionAsync(
        ICliTestClient clientSession, string workspace, string route, string expectedResponse, TimeSpan timeout,
        ITestOutputHelper output, CancellationToken cancellationToken)
    {
        int port = GetLoopbackPort();
        using HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readiness.CancelAfter(timeout);
        RunningCli host = await clientSession.StartAsync(
            workspace, ["run", "--offline", "--no-azurite", "--format", "plain", "--port", port.ToString(CultureInfo.InvariantCulture)],
            readiness.Token);
        string response;
        try
        {
            await using (host)
            {
                response = await WaitForFunctionAsync(host, client, new Uri($"http://127.0.0.1:{port}/api/{route}"), readiness.Token);
            }
        }
        finally
        {
            if (host.Completion.IsCompletedSuccessfully)
            {
                CliResult result = await host.Completion;
                output.WriteLine($"Host exit: {result.ExitCode}\nstdout:\n{result.StandardOutput}\nstderr:\n{result.StandardError}");
            }
        }

        response.Should().Be(expectedResponse);
        using TcpClient probe = new();
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        shutdown.CancelAfter(TimeSpan.FromSeconds(5));
        Func<Task> connect = async () => await probe.ConnectAsync(IPAddress.Loopback, port, shutdown.Token);
        (await connect.Should().ThrowAsync<SocketException>()).Which.SocketErrorCode.Should().Be(SocketError.ConnectionRefused);
    }

    internal async Task<CliResult> InvokeAsync(string workspace, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        execution.CancelAfter(TimeSpan.FromSeconds(60));
        await using RunningCli cli = await StartAsync(workspace, arguments, execution.Token);
        try
        {
            return await cli.Completion.WaitAsync(execution.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"CLI command '{string.Join(' ', arguments)}' did not finish within 60 seconds.", ex);
        }
    }

    public async Task<RunningCli> StartAsync(string workspace, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string executable = Path.ChangeExtension(AssemblyPath, OperatingSystem.IsWindows() ? ".exe" : null);
        ProcessStartInfo startInfo = new(executable)
        {
            WorkingDirectory = Directory.CreateDirectory(Path.Combine(workspace, "project")).FullName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Clear();
        string[] inheritedVariables =
        [
            "PATH", "SystemRoot", "WINDIR", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData", "ALLUSERSPROFILE",
            "DOTNET_ROOT",
        ];
        foreach (string name in inheritedVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                startInfo.Environment[name] = value;
            }
        }

        string[] isolatedDirectories =
        [
            "FUNC_CLI_HOME", "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
            "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME", "DOTNET_CLI_HOME",
            "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "TEMP", "TMP", "TMPDIR",
        ];
        foreach (string name in isolatedDirectories)
        {
            startInfo.Environment[name] = Directory.CreateDirectory(Path.Combine(workspace, name)).FullName;
        }

        startInfo.Environment["FUNC_CLI_WORKLOADS_HOME"] = _root.CreateSubdirectory("FUNC_CLI_WORKLOADS_HOME").FullName;
        startInfo.Environment["FUNC_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        // Build servers can keep assemblies in the isolated NuGet cache locked after the CLI exits.
        startInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["UseSharedCompilation"] = "false";
        startInfo.Environment["NO_COLOR"] = "1";
        // A fresh cache suppresses update network traffic and advisories.
        string cachePath = Path.Combine(startInfo.Environment["FUNC_CLI_HOME"]!, ".version-check");
        await File.WriteAllTextAsync(cachePath, "0.0.0", cancellationToken);

        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start CLI apphost '{executable}'.");
        return new RunningCli(process);
    }

    public void Dispose()
    {
        _root.Delete(recursive: true);
    }

    internal static async Task<string> PackWorkloadAsync(
        DirectoryInfo root, string projectPath, string packageId, string? runtimeIdentifier, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string packages = root.CreateSubdirectory("packages").FullName;
        string artifacts = root.CreateSubdirectory("build").FullName;
        ProcessStartInfo startInfo = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = RepositoryPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string[] arguments =
        [
            "pack", projectPath, "--configuration", GetBuildMetadata("WorkloadBuildConfiguration"),
            "--artifacts-path", artifacts, "--output", packages, "--disable-build-servers",
        ];
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (runtimeIdentifier is not null)
        {
            startInfo.ArgumentList.Add($"-p:RuntimeIdentifiers={runtimeIdentifier}");
        }

        using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        execution.CancelAfter(TimeSpan.FromMinutes(10));
        Process pack = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start dotnet pack for '{projectPath}'.");
        await using RunningCli runningPack = new(pack);
        CliResult result;
        try
        {
            result = await runningPack.Completion.WaitAsync(execution.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"dotnet pack did not finish within 10 minutes for '{projectPath}'.", ex);
        }

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet pack failed for '{projectPath}' (exit code {result.ExitCode}).\n{result.StandardOutput}\n{result.StandardError}");
        }

        string prefix = $"{packageId}.";
        string[] candidates =
        [
            .. Directory.EnumerateFiles(packages, "*.nupkg")
                .Where(path => Path.GetFileName(path) is { } name && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && name.Length > prefix.Length && char.IsAsciiDigit(name[prefix.Length])),
        ];
        if (candidates.Length != 1)
        {
            throw new InvalidOperationException($"Expected one '{packageId}' package in '{packages}', found {candidates.Length}.");
        }

        return candidates[0];
    }

    private static async Task<string> WaitForFunctionAsync(
        RunningCli host, HttpClient client, Uri endpoint, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (host.Completion.IsCompleted)
            {
                CliResult result = await host.Completion;
                throw new InvalidOperationException($"azfunc run exited with code {result.ExitCode} before invoking the function.");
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

    private static string GetBuildMetadata(string key) =>
        typeof(CliTestSession).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == key)?.Value
        ?? throw new InvalidOperationException($"The test build did not record '{key}'.");

    internal sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);

    internal sealed class RunningCli : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly CancellationTokenSource _captureCancellation = new();

        internal RunningCli(Process process)
        {
            _process = process;
            process.StandardInput.Close();
            Completion = CaptureAsync(_captureCancellation.Token);
        }

        internal Task<CliResult> Completion { get; }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_process.HasExited)
                {
                    try
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException) when (_process.HasExited)
                    {
                        // The process exited between the check and the kill.
                    }
                }

                using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(10));
                await Completion.WaitAsync(cleanup.Token);
            }
            finally
            {
                await _captureCancellation.CancelAsync();
                _captureCancellation.Dispose();
                _process.Dispose();
            }
        }

        private async Task<CliResult> CaptureAsync(CancellationToken cancellationToken)
        {
            Task<string> stdout = _process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderr = _process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(_process.WaitForExitAsync(cancellationToken), stdout, stderr);
            return new CliResult(_process.ExitCode, await stdout, await stderr);
        }
    }
}
