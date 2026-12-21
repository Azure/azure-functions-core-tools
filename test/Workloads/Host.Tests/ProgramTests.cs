// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text.Json;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class ProgramTests
{
    [Fact]
    public async Task HostWorker_DoesNotShareMonitoredStandardInput_AndHostStopsOnParentEof()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows worker standard-input isolation.");

        DirectoryInfo directory = Directory.CreateTempSubdirectory("func-host-stdin-");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using Process process = new();
        bool started = false;
        try
        {
            string marker = Path.Combine(directory.FullName, "worker-read-eof.txt");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "host.json"), """{"version":"2.0"}""", deadline.Token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "stdin-worker.cmd"),
                $"@echo off\r\nset /p value=\r\necho EOF>\"{marker}\"\r\n", deadline.Token);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "worker.config.json"), JsonSerializer.Serialize(new
            {
                description = new
                {
                    language = "python",
                    extensions = new[] { ".py" },
                    defaultExecutablePath = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                    defaultWorkerPath = "stdin-worker.cmd",
                    arguments = new[] { "/d", "/c" },
                    workerIndexing = "true",
                },
            }), deadline.Token);
            string testAssembly = typeof(ProgramTests).Assembly.Location;
            process.StartInfo = new()
            {
                FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                WorkingDirectory = directory.FullName,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in new[]
            {
                "exec", "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"),
                "--depsfile", Path.ChangeExtension(testAssembly, ".deps.json"),
                typeof(Program).Assembly.Location, "--urls", "http://127.0.0.1:0",
            })
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            process.StartInfo.Environment["AzureWebJobsScriptRoot"] = directory.FullName;
            process.StartInfo.Environment["FUNCTIONS_WORKER_RUNTIME"] = "python";
            process.StartInfo.Environment["languageWorkers__python__workerDirectory"] = directory.FullName;
            process.StartInfo.Environment["AzureWebJobsSecretStorageType"] = "files";
            process.StartInfo.Environment[FunctionsHostRunner.SecretsPathEnvironmentVariable] = Path.Combine(directory.FullName, "secrets");
            process.StartInfo.Environment["AzureWebJobsStorage"] = string.Empty;
            process.StartInfo.Environment["TEMP"] = directory.FullName;
            process.StartInfo.Environment["TMP"] = directory.FullName;
            started = process.Start();
            started.Should().BeTrue();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(deadline.Token);

            while (!File.Exists(marker) && !process.HasExited)
            {
                await Task.Delay(50, deadline.Token);
            }

            File.Exists(marker).Should().BeTrue("the worker must see EOF without closing the host's input");
            process.HasExited.Should().BeFalse("the original parent pipe is still open");

            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            process.ExitCode.Should().Be(0, await stdout + await stderr);
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StartStandardInputClosedMonitorAsync_DoesNotBlockCallerWhenReadLineBlocks()
    {
        using CancellationTokenSource shutdownTokenSource = new();
        var reader = new BlockingTextReader();

        Task monitorTask = Program.StartStandardInputClosedMonitorAsync(reader, shutdownTokenSource);

        await reader.WaitForReadAsync();
        monitorTask.IsCompleted.Should().BeFalse();

        reader.Release();
        await monitorTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        shutdownTokenSource.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public void DeferredWorkerEnvironmentPrefix_MatchesExpectedContract()
    {
        // This prefix is a contract between the CLI and the host. The canonical definition lives in
        // StartHostConfiguration.DeferredWorkerEnvironmentPrefix (Abstractions). The host can't
        // reference that assembly, so we assert against the known literal to catch drift.
        Program.DeferredWorkerEnvironmentPrefix.Should().Be("FUNCTIONS_CORETOOLS_DEFER_ENV__");
    }

    [Fact]
    public void ReadDeferredWorkerEnvironment_ExtractsPrefixedVariables_StrippingPrefix()
    {
        var environment = new Dictionary<string, string>
        {
            ["PATH"] = "/usr/bin",
            ["FUNCTIONS_CORETOOLS_DEFER_ENV__DOTNET_STARTUP_HOOKS"] = "Microsoft.Azure.Functions.Worker.Core",
            ["FUNCTIONS_CORETOOLS_DEFER_ENV__DOTNET_gcServer"] = "0",
        };

        var deferred = Program.ReadDeferredWorkerEnvironment(environment).ToDictionary(x => x.Name, x => x.Value);

        deferred.Should().HaveCount(2);
        deferred["DOTNET_STARTUP_HOOKS"].Should().Be("Microsoft.Azure.Functions.Worker.Core");
        deferred["DOTNET_gcServer"].Should().Be("0");
    }

    [Fact]
    public void ReadDeferredWorkerEnvironment_WithoutPrefixedVariables_IsEmpty()
    {
        var environment = new Dictionary<string, string>
        {
            ["PATH"] = "/usr/bin",
            ["DOTNET_STARTUP_HOOKS"] = "already.set",
        };

        Program.ReadDeferredWorkerEnvironment(environment).Should().BeEmpty();
    }

    [Fact]
    public void ReadDeferredWorkerEnvironment_IgnoresBarePrefixWithNoTargetName()
    {
        var environment = new Dictionary<string, string>
        {
            ["FUNCTIONS_CORETOOLS_DEFER_ENV__"] = "orphaned",
        };

        Program.ReadDeferredWorkerEnvironment(environment).Should().BeEmpty();
    }

    [Theory]
    [InlineData("FUNCTIONS_CORETOOLS_DEFER_ENV__FUNC_CLI_SECRETS_PATH")]
    [InlineData("FUNCTIONS_CORETOOLS_DEFER_ENV__func_cli_secrets_path")]
    public void ReadDeferredWorkerEnvironment_SkipsSecretsPath(string key)
    {
        var environment = new Dictionary<string, string>
        {
            [key] = "/tmp/other",
            ["FUNCTIONS_CORETOOLS_DEFER_ENV__DOTNET_gcServer"] = "0",
        };

        Program.ReadDeferredWorkerEnvironment(environment).Should().Equal([("DOTNET_gcServer", "0")]);
    }

    private sealed class BlockingTextReader : TextReader
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitForReadAsync()
            => _readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void Release()
            => _release.SetResult();

        public override Task<string?> ReadLineAsync()
        {
            _readStarted.SetResult();
            _release.Task.GetAwaiter().GetResult();
            return Task.FromResult<string?>(null);
        }
    }
}
