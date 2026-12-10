// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Telemetry;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderLauncherTests
{
    private readonly ITelemetryStorage _storage = Substitute.For<ITelemetryStorage>();
    private readonly IUploaderProcessStarter _starter = Substitute.For<IUploaderProcessStarter>();
    private readonly IDisposable _lock = Substitute.For<IDisposable>();

    public TelemetryUploaderLauncherTests()
    {
        _storage.HasPendingTelemetry().Returns(true);
        _storage.TryAcquireUploaderLock().Returns(_lock);
    }

    [Fact]
    public void TryLaunch_PendingTelemetryAndNoUploader_ReleasesProbeLockThenStarts()
    {
        bool lockReleasedBeforeStart = false;
        _starter.When(s => s.Start()).Do(_ => lockReleasedBeforeStart = _lock.ReceivedCalls().Any());

        bool launched = CreateLauncher().TryLaunch("start");

        launched.Should().BeTrue();
        _starter.Received(1).Start();
        lockReleasedBeforeStart.Should().BeTrue();
    }

    [Theory]
    [InlineData("update")]
    [InlineData("Update")]
    public void TryLaunch_UpdateCommand_DoesNotStart(string commandName)
    {
        CreateLauncher().TryLaunch(commandName).Should().BeFalse();

        _starter.DidNotReceive().Start();
    }

    [Fact]
    public void TryLaunch_NoPendingTelemetry_DoesNotStart()
    {
        _storage.HasPendingTelemetry().Returns(false);

        CreateLauncher().TryLaunch("start").Should().BeFalse();

        _starter.DidNotReceive().Start();
    }

    [Fact]
    public void TryLaunch_UploaderAlreadyRunning_DoesNotStart()
    {
        _storage.TryAcquireUploaderLock().Returns((IDisposable?)null);

        CreateLauncher().TryLaunch("start").Should().BeFalse();

        _starter.DidNotReceive().Start();
    }

    [Fact]
    public void TryLaunch_StorageUnreadable_ReturnsFalse()
    {
        _storage.HasPendingTelemetry().Returns(_ => throw new UnauthorizedAccessException());

        CreateLauncher().TryLaunch("start").Should().BeFalse();

        _starter.DidNotReceive().Start();
    }

    [Fact]
    public void TryLaunch_ProcessFailsToStart_ReturnsFalse()
    {
        _starter.When(s => s.Start()).Do(_ => throw new Win32Exception());

        CreateLauncher().TryLaunch("start").Should().BeFalse();
    }

    private TelemetryUploaderLauncher CreateLauncher() => new(_storage, _starter);
}
