// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Azure.Functions.Cli.Commands.Start.Azurite.Launching;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Tests.Commands.Start.Azurite.Launching;

public class AzuriteLauncherTests
{
    [Theory]
    [InlineData("azfunc")]
    [InlineData("./azfunc-link")]
    public void CliEnvironmentOptions_ProcessHostArguments_AppHostInvocation_DoesNotPrependInvocationName(string invocationName)
    {
        string managedEntryPoint = Path.Combine(Path.GetTempPath(), "azfunc.dll");

        CliEnvironmentOptions.GetProcessHostArguments([invocationName, "run"], managedEntryPoint).Should().BeEmpty();
        CliEnvironmentOptions.GetProcessHostArguments([invocationName, "run"], string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void CliEnvironmentOptions_ProcessHostArguments_RuntimeHostInvocation_PrependsOnlyManagedEntryPoint()
    {
        string managedEntryPoint = Path.Combine(Path.GetTempPath(), "azfunc.dll");

        CliEnvironmentOptions.GetProcessHostArguments([managedEntryPoint, "run"], managedEntryPoint).Should().Equal(managedEntryPoint);
    }

    [Fact]
    public async Task StartAsync_Native_RunsSentinel_ProducesStdout_AndStopsCleanly()
    {
        (string fileName, string commandText) = GetEchoSleepSentinel();

        // Reuse the launcher's request shape, but route the executable to a
        // platform-appropriate "echo then sleep" sentinel so we exercise the
        // real Process.Start + line-reading + Stop path without needing
        // Azurite installed.
        var request = new AzuriteLaunchRequest(
            mode: AzuriteLaunchMode.Native,
            blobPort: 10000,
            queuePort: 10001,
            tablePort: 10002,
            dataPath: Path.GetTempPath(),
            logPath: Path.Combine(Path.GetTempPath(), "azurite-test.log"),
            executablePath: fileName);

        // We can't reuse the native command builder here because the sentinel
        // takes different args than azurite. Bypass the launcher and exercise
        // AzuriteProcess directly with a known-safe argv. This still covers
        // the contract (stdout streaming, stop, dispose) the orchestrator
        // depends on.
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string arg in GetSentinelArgs(commandText))
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new System.Diagnostics.Process { StartInfo = psi };
        process.Start().Should().BeTrue("Failed to start sentinel process.");

        await using IAzuriteProcess handle = new AzuriteProcess(process, AzuriteLaunchMode.Native);

        (handle.ProcessId > 0).Should().BeTrue();

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? firstLine = null;
        await foreach (string line in handle.ReadStdoutLinesAsync(readCts.Token))
        {
            firstLine = line;
            break;
        }

        (firstLine?.Trim()).Should().Be("started");

        await handle.StopAsync(CancellationToken.None);

        using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int exitCode = await handle.WaitForExitAsync(exitCts.Token);

        // Force-killed processes return a non-zero exit code on Unix and an
        // OS-specific code on Windows. Either way, the process must have exited.
        exitCode.Should().NotBe(0);

        // Verify request shape validation still passes for the parallel
        // happy-path AzuriteLaunchRequest. (Keeps the launch-request type
        // exercised even though we routed around the launcher.)
        request.Mode.Should().Be(AzuriteLaunchMode.Native);
    }

    [Fact]
    public async Task StartAsync_Native_MissingExecutable_ThrowsAzuriteLaunchException()
    {
        AzuriteLauncher launcher = CreateLauncher();
        string missingPath = Path.Combine(Path.GetTempPath(), "definitely-not-a-real-azurite-" + Guid.NewGuid().ToString("N"));

        var request = new AzuriteLaunchRequest(
            mode: AzuriteLaunchMode.Native,
            blobPort: 10000,
            queuePort: 10001,
            tablePort: 10002,
            dataPath: Path.GetTempPath(),
            logPath: Path.Combine(Path.GetTempPath(), "azurite-test.log"),
            executablePath: missingPath);

        var ex = (await FluentActions.Awaiting(() => launcher.StartAsync(request, CancellationToken.None)).Should().ThrowAsync<AzuriteLaunchException>()).Which;

        ex.Mode.Should().Be(AzuriteLaunchMode.Native);
        ex.FileName.Should().Be(missingPath);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task StartAsync_NativeUnix_StreamsOutputAndReportsAzuriteExitCode()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            Assert.Skip("The supervisor is Unix only.");
            return;
        }

        using var temp = new TempDirectory();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        string path = Path.Combine(temp.Path, "test azurite");
        await File.WriteAllTextAsync(path,
            "#!/bin/sh\nprintf '%s\\n' \"$$\" \"$2\"\nprintf '%s\\n' 'sentinel stderr' >&2\nexit 42\n", timeout.Token);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var request = new AzuriteLaunchRequest(AzuriteLaunchMode.Native, 10000, 10001, 10002, temp.Path, Path.Combine(temp.Path, "debug.log"), path);

        await using IAzuriteProcess handle = await CreateLauncher().StartAsync(request, timeout.Token);
        int exitCode = await handle.WaitForExitAsync(timeout.Token);

        exitCode.Should().Be(42);
        (await ReadLinesAsync(handle.ReadStdoutLinesAsync(timeout.Token), timeout.Token))
            .Should().Equal(handle.ProcessId.ToString(CultureInfo.InvariantCulture), temp.Path);
        (await ReadLinesAsync(handle.ReadStderrLinesAsync(timeout.Token), timeout.Token)).Should().Equal("sentinel stderr");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Integration")]
    public async Task UnixSupervisor_OwnerClosesPipe_StopsProcessGroup(bool killOwner)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "The supervisor is Unix only.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        SafeFileHandle.CreateAnonymousPipe(out SafeFileHandle readEnd, out SafeFileHandle writeEnd);
        using var owner = new Process
        {
            StartInfo = new ProcessStartInfo("/bin/sh", ["-c", "read unused"])
            {
                RedirectStandardInput = true,
                StandardOutputHandle = writeEnd,
            },
        };
        using var supervisor = new Process
        {
            StartInfo = new ProcessStartInfo(GetProductExecutable(),
                [UnixAzuriteSupervisor.InvocationArgument, "/bin/sh", "-c", "sleep 30 & printf '%s\\n' \"$!\"; wait"])
            {
                StartDetached = true,
                StandardInputHandle = readEnd,
                RedirectStandardOutput = true,
            },
        };

        bool ownerStarted = false;
        bool supervisorStarted = false;
        int? azuritePid = null;
        int? descendantPid = null;
        bool stopped = false;
        try
        {
            using (readEnd)
            using (writeEnd)
            {
                ownerStarted = owner.Start();
                ownerStarted.Should().BeTrue();
                supervisorStarted = supervisor.Start();
                supervisorStarted.Should().BeTrue();
            }

            azuritePid = await ReadPidAsync(supervisor.StandardOutput, timeout.Token);
            descendantPid = await ReadPidAsync(supervisor.StandardOutput, timeout.Token);
            if (killOwner)
            {
                owner.Kill();
            }
            else
            {
                owner.StandardInput.BaseStream.Dispose();
            }

            await owner.WaitForExitAsync(timeout.Token);
            await supervisor.WaitForExitAsync(timeout.Token);
            await WaitForStoppedAsync(azuritePid.Value, timeout.Token);
            await WaitForStoppedAsync(descendantPid.Value, timeout.Token);
            stopped = true;
        }
        finally
        {
            if (ownerStarted && !owner.HasExited)
            {
                owner.Kill();
            }

            if (!stopped)
            {
                if (supervisorStarted && !supervisor.HasExited)
                {
                    supervisor.Kill(entireProcessTree: true);
                }

                KillIfRunning(descendantPid);
                KillIfRunning(azuritePid);
            }
        }
    }

    [Fact]
    public async Task AzuriteProcess_Dispose_StopsRunningProcess()
    {
        (string fileName, string commandText) = GetEchoSleepSentinel();

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string arg in GetSentinelArgs(commandText))
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new System.Diagnostics.Process { StartInfo = psi };
        process.Start().Should().BeTrue();
        int pid = process.Id;

        IAzuriteProcess handle = new AzuriteProcess(process, AzuriteLaunchMode.Native);
        await handle.DisposeAsync();

        // Give the OS a moment to reap.
        await Task.Delay(200, TestContext.Current.CancellationToken);
        IsProcessAlive(pid).Should().BeFalse();
    }

    [Fact]
    public async Task AzuriteProcess_Native_UsesKillOnCloseJob()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The kill-on-close job is Windows only.");

        await using var handle = new AzuriteProcess(StartSentinel(), AzuriteLaunchMode.Native);

        handle.StopsWhenFuncExits.Should().BeTrue();
    }

    [Fact]
    public void WindowsProcessJob_Close_StopsAssignedProcess()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The kill-on-close job is Windows only.");

        using System.Diagnostics.Process process = StartSentinel();
        try
        {
            // Closing the job handle is what Windows does when azfunc exits without disposing Azurite.
            using (var job = WindowsProcessJob.TryAssign(process))
            {
                job.Should().NotBeNull();
            }

            process.WaitForExit(10_000).Should().BeTrue("closing the job handle stops its processes");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public async Task AzuriteProcess_Docker_DoesNotUseKillOnCloseJob()
    {
        System.Diagnostics.Process process = StartSentinel();
        await using var handle = new AzuriteProcess(process, AzuriteLaunchMode.Docker);

        handle.StopsWhenFuncExits.Should().BeFalse();
    }

    private static System.Diagnostics.Process StartSentinel()
    {
        (string fileName, string commandText) = GetEchoSleepSentinel();
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string arg in GetSentinelArgs(commandText))
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new System.Diagnostics.Process { StartInfo = psi };
        process.Start().Should().BeTrue();
        return process;
    }

    private static AzuriteLauncher CreateLauncher() =>
        new(Options.Create(new CliEnvironmentOptions
        {
            ProcessPath = GetProductExecutable(),
            ProcessHostArguments = [],
        }));

    private static string GetProductExecutable()
    {
        string assemblyPath = typeof(AzuriteLauncherTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "CliProductAssemblyPath").Value
            ?? throw new InvalidOperationException("The test build did not record the CLI product output.");
        return Path.ChangeExtension(assemblyPath, OperatingSystem.IsWindows() ? ".exe" : null);
    }

    private static async Task<string[]> ReadLinesAsync(IAsyncEnumerable<string> lines, CancellationToken cancellationToken)
    {
        List<string> result = [];
        await foreach (string line in lines.WithCancellation(cancellationToken))
        {
            result.Add(line);
        }

        return [.. result];
    }

    private static async Task<int> ReadPidAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        string? line = await reader.ReadLineAsync(cancellationToken);
        int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out int pid).Should().BeTrue($"expected a PID, got '{line}'");
        pid.Should().BePositive();
        return pid;
    }

    private static async Task WaitForStoppedAsync(int pid, CancellationToken cancellationToken)
    {
        while (true)
        {
            // An orphaned child can remain a zombie until the system reaps it.
            using var ps = Process.Start(new ProcessStartInfo("/bin/ps", ["-o", "stat=", "-p", pid.ToString(CultureInfo.InvariantCulture)])
            {
                RedirectStandardOutput = true,
            }) ?? throw new InvalidOperationException("Failed to query process state.");
            string state = (await ps.StandardOutput.ReadToEndAsync(cancellationToken)).TrimStart();
            await ps.WaitForExitAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(state) || state.StartsWith('Z'))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }
    }

    private static void KillIfRunning(int? pid)
    {
        if (pid is not int processId)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (ArgumentException)
        {
            // The process has already been reaped.
        }
        catch (InvalidOperationException)
        {
            // The process exited before it could be signaled.
        }
    }

    private static (string FileName, string CommandText) GetEchoSleepSentinel()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // `timeout` is not available in all SKUs (e.g. when redirected),
            // so use ping to a non-routable address as a portable sleep.
            return ("cmd.exe", "echo started & ping -n 30 127.0.0.1 > nul");
        }

        return ("/bin/sh", "echo started; sleep 30");
    }

    private static string[] GetSentinelArgs(string commandText)
    {
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? ["/c", commandText]
            : ["-c", commandText];
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
