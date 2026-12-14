// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderTests
{
    private readonly TelemetryExportSettings _settings = new("InstrumentationKey=test", Path.Combine(Path.GetTempPath(), "unused"));
    private readonly ITelemetryStorage _storage = Substitute.For<ITelemetryStorage>();
    private readonly ITelemetryPipelineFactory _factory = Substitute.For<ITelemetryPipelineFactory>();
    private readonly ITelemetryUploadSession _session = Substitute.For<ITelemetryUploadSession>();
    private readonly IDisposable _lock = Substitute.For<IDisposable>();

    public TelemetryUploaderTests()
    {
        _factory.CreateUploadSession(_settings).Returns(_session);
        _storage.TryAcquireUploaderLock().Returns(_lock);
    }

    [Theory]
    [InlineData(new[] { "__upload-telemetry" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "__UPLOAD-TELEMETRY" }, false)]
    [InlineData(new[] { "__upload-telemetry", "--verbose" }, false)]
    [InlineData(new[] { "start", "__upload-telemetry" }, false)]
    public void IsUploadInvocation_MatchesOnlyTheExactHiddenCommand(string[] args, bool expected)
    {
        TelemetryUploader.IsUploadInvocation(args).Should().Be(expected);
    }

    [Fact]
    public async Task RunAsync_LockHeldByAnotherUploader_ExitsWithoutUploading()
    {
        _storage.TryAcquireUploaderLock().Returns((IDisposable?)null);

        int exitCode = await CreateUploader().RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _factory.DidNotReceiveWithAnyArgs().CreateUploadSession(default!);
    }

    [Fact]
    public async Task RunAsync_NoPendingTelemetry_ReleasesLockWithoutUploading()
    {
        _storage.HasPendingTelemetry().Returns(false);

        int exitCode = await CreateUploader().RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _factory.DidNotReceiveWithAnyArgs().CreateUploadSession(default!);
        _lock.Received(1).Dispose();
    }

    [Fact]
    public async Task RunAsync_StorageDrains_StopsEarlyAndDisposesSessionAndLock()
    {
        _storage.HasPendingTelemetry().Returns(true, true, false);

        int exitCode = await CreateUploader(maxLifetime: TimeSpan.FromMinutes(1)).RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _session.Received(1).RequestUpload();
        _session.Received(1).Dispose();
        _lock.Received(1).Dispose();
    }

    [Fact]
    public async Task RunAsync_TelemetryAppearsWhileExiting_ReacquiresLockAndContinues()
    {
        IDisposable firstLock = Substitute.For<IDisposable>();
        IDisposable secondLock = Substitute.For<IDisposable>();
        bool firstLockDisposed = false;
        bool telemetryArrived = false;
        int pendingCheck = 0;
        firstLock.When(x => x.Dispose()).Do(_ => firstLockDisposed = true);
        _storage.TryAcquireUploaderLock().Returns(firstLock, secondLock);
        _storage.HasPendingTelemetry().Returns(_ =>
        {
            pendingCheck++;
            switch (pendingCheck)
            {
                case 1:
                    return true;
                case 2:
                    firstLockDisposed.Should().BeFalse();
                    telemetryArrived = true;
                    return false;
                case 3:
                    firstLockDisposed.Should().BeTrue();
                    return telemetryArrived;
                case 4:
                case 5:
                    return true;
                default:
                    return false;
            }
        });

        int exitCode = await CreateUploader(maxLifetime: TimeSpan.FromMinutes(1)).RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _storage.Received(2).TryAcquireUploaderLock();
        _factory.Received(2).CreateUploadSession(_settings);
        _session.Received(1).RequestUpload();
        firstLock.Received(1).Dispose();
        secondLock.Received(1).Dispose();
    }

    [Fact]
    public async Task RunAsync_TelemetryAppearsWhileExiting_SuccessorOwnsLockAndExits()
    {
        IDisposable firstLock = Substitute.For<IDisposable>();
        bool firstLockDisposed = false;
        int pendingCheck = 0;
        firstLock.When(x => x.Dispose()).Do(_ => firstLockDisposed = true);
        _storage.TryAcquireUploaderLock().Returns(firstLock, (IDisposable?)null);
        _storage.HasPendingTelemetry().Returns(_ =>
        {
            pendingCheck++;
            if (pendingCheck == 2)
            {
                firstLockDisposed.Should().BeFalse();
                return false;
            }

            if (pendingCheck == 3)
            {
                firstLockDisposed.Should().BeTrue();
            }

            return true;
        });

        int exitCode = await CreateUploader(maxLifetime: TimeSpan.FromMinutes(1)).RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _storage.Received(2).TryAcquireUploaderLock();
        _factory.Received(1).CreateUploadSession(_settings);
        firstLock.Received(1).Dispose();
    }

    [Fact]
    public async Task RunAsync_StorageNeverDrains_StopsAtMaxLifetime()
    {
        _storage.HasPendingTelemetry().Returns(true);

        int exitCode = await CreateUploader(maxLifetime: TimeSpan.FromMilliseconds(200)).RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        _session.ReceivedWithAnyArgs().RequestUpload();
        _session.Received(1).Dispose();
    }

    [Fact]
    public async Task RunAsync_Cancelled_ReturnsGracefully()
    {
        _storage.HasPendingTelemetry().Returns(true);
        using CancellationTokenSource cts = new(TimeSpan.FromMilliseconds(100));

        int exitCode = await CreateUploader(maxLifetime: TimeSpan.FromMinutes(1)).RunAsync(cts.Token);

        exitCode.Should().Be(0);
        _session.Received(1).Dispose();
    }

    private TelemetryUploader CreateUploader(TimeSpan? maxLifetime = null)
    {
        TelemetryUploaderOptions options = new()
        {
            MaxLifetime = maxLifetime ?? TimeSpan.FromMinutes(1),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };
        return new TelemetryUploader(_settings, _storage, _factory, TimeProvider.System, options);
    }
}
