// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Security.Cryptography;
using Azure.Functions.Cli.Telemetry;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderLauncherTests
{
    private static readonly TelemetryStorageOptions _options = new()
    {
        StorageDirectory = Path.Combine("home", "telemetry", "storage"),
        FuncHomeDirectory = "home",
        LaunchLockFilePath = Path.Combine("home", "telemetry", "launch.lock"),
        SourceUploaderExecutablePath = Path.Combine("install", "func-telemetry"),
        RunnerDirectory = Path.Combine("home", "telemetry", "runners"),
    };

    [Fact]
    public async Task EnsureRunningAsync_NoPendingTelemetry_DoesNotPrepareOrLaunch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        TelemetryUploaderExecutable executable = CreateExecutable();
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, executable, processLauncher);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        fileLock.DidNotReceive().TryAcquire(Arg.Any<string>());
        await executable.DidNotReceive().PrepareAsync(Arg.Any<CancellationToken>());
        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    public class TelemetryUploaderExecutableTests
    {
        [Fact]
        public async Task PrepareAsync_InstalledExecutable_CopiesToContentAddressedRunnerDirectory()
        {
            string root = CreateTemporaryDirectory();
            string source = Path.Combine(root, "install", "func-telemetry");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, "expected", TestContext.Current.CancellationToken);
            TelemetryUploaderExecutable executable = CreateExecutable(source, Path.Combine(root, "runners"));

            try
            {
                string prepared = await executable.PrepareAsync(TestContext.Current.CancellationToken);

                prepared.Should().NotBe(source);
                (await File.ReadAllTextAsync(prepared, TestContext.Current.CancellationToken)).Should().Be("expected");
                Path.GetFileName(Path.GetDirectoryName(prepared)).Should().Be(ComputeHash("expected"));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public async Task PrepareAsync_TamperedRunner_ReplacesItBeforeLaunch()
        {
            string root = CreateTemporaryDirectory();
            string source = Path.Combine(root, "install", "func-telemetry");
            string runners = Path.Combine(root, "runners");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, "expected", TestContext.Current.CancellationToken);
            string destinationDirectory = Path.Combine(runners, ComputeHash("expected"));
            Directory.CreateDirectory(destinationDirectory);
            string destination = Path.Combine(destinationDirectory, Path.GetFileName(source));
            await File.WriteAllTextAsync(destination, "tampered", TestContext.Current.CancellationToken);
            TelemetryUploaderExecutable executable = CreateExecutable(source, runners);

            try
            {
                string prepared = await executable.PrepareAsync(TestContext.Current.CancellationToken);

                prepared.Should().Be(destination);
                (await File.ReadAllTextAsync(prepared, TestContext.Current.CancellationToken)).Should().Be("expected");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        public class BackgroundProcessLauncherTests
        {
            [Fact]
            public void Start_RedirectedCaller_DoesNotInheritStandardHandles()
            {
                TestBackgroundProcessLauncher launcher = new();

                launcher.Start("func-telemetry", "storage", "home");

                launcher.StartInfo.Should().NotBeNull();
                launcher.StartInfo!.InheritedHandles.Should().BeEmpty();
                launcher.StartInfo.StandardInputHandle.Should().NotBeNull();
                launcher.StartInfo.StandardOutputHandle.Should().BeSameAs(launcher.StartInfo.StandardInputHandle);
                launcher.StartInfo.StandardErrorHandle.Should().BeSameAs(launcher.StartInfo.StandardInputHandle);
            }

            private sealed class TestBackgroundProcessLauncher : BackgroundProcessLauncher
            {
                public ProcessStartInfo? StartInfo { get; private set; }

                protected override void Start(ProcessStartInfo startInfo)
                {
                    StartInfo = startInfo;
                }
            }
        }

        private static TelemetryUploaderExecutable CreateExecutable(string source, string runners)
        {
            return new(Options.Create(new TelemetryStorageOptions
            {
                SourceUploaderExecutablePath = source,
                RunnerDirectory = runners,
            }));
        }

        private static string CreateTemporaryDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), $"func-telemetry-runner-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            return path;
        }

        private static string ComputeHash(string content)
        {
            return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
        }
    }

    [Fact]
    public async Task EnsureRunningAsync_AnotherLauncherOwnsLock_DoesNotPrepareOrLaunch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry(_options.StorageDirectory).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(_options.LaunchLockFilePath).Returns((IDisposable?)null);
        TelemetryUploaderExecutable executable = CreateExecutable();
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, executable, processLauncher);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        await executable.DidNotReceive().PrepareAsync(Arg.Any<CancellationToken>());
        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task EnsureRunningAsync_PendingTelemetry_LocksBeforePreparingAndLaunching()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry(_options.StorageDirectory).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire(_options.LaunchLockFilePath).Returns(lease);
        TelemetryUploaderExecutable executable = CreateExecutable();
        executable.PrepareAsync(Arg.Any<CancellationToken>()).Returns("runner");
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, executable, processLauncher);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        Received.InOrder(() =>
        {
            fileLock.TryAcquire(_options.LaunchLockFilePath);
            executable.PrepareAsync(Arg.Any<CancellationToken>());
            processLauncher.Start("runner", _options.StorageDirectory, _options.FuncHomeDirectory);
        });
        lease.Received(1).Dispose();
    }

    private static TelemetryUploaderLauncher CreateLauncher(
        ITelemetryStorage storage,
        ITelemetryFileLock fileLock,
        TelemetryUploaderExecutable executable,
        IBackgroundProcessLauncher processLauncher)
    {
        return new(storage, fileLock, executable, processLauncher, Options.Create(_options));
    }

    private static TelemetryUploaderExecutable CreateExecutable()
    {
        return Substitute.For<TelemetryUploaderExecutable>(Options.Create(_options));
    }
}
