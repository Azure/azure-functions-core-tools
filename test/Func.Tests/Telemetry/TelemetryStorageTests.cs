// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public sealed class TelemetryStorageTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"func-telemetry-{Guid.NewGuid():N}");
    private readonly TelemetryExportSettings _settings;
    private readonly TelemetryStorage _storage;

    public TelemetryStorageTests()
    {
        _settings = TelemetryExportSettings.Create(
            "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/",
            null,
            null,
            _home)!;
        _storage = new TelemetryStorage(_settings);
    }

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    [Fact]
    public void HasPendingTelemetry_MissingDirectory_ReturnsFalse()
    {
        _storage.HasPendingTelemetry().Should().BeFalse();
    }

    [Theory]
    [InlineData("20260101T000000.0000000Z.blob", true)]
    [InlineData("20260101T000000.0000000Z.blob@20260101T000300.0000000Z.lock", true)]
    [InlineData("20260101T000000.0000000Z.blob-1234.tmp", false)]
    public void HasPendingTelemetry_DetectsReadyAndLeasedBlobsOnly(string fileName, bool expected)
    {
        string partition = Path.Combine(_settings.StorageDirectory, "abc123");
        Directory.CreateDirectory(partition);
        File.WriteAllText(Path.Combine(partition, fileName), "x");

        _storage.HasPendingTelemetry().Should().Be(expected);
    }

    [Fact]
    public void HasPendingTelemetry_IgnoresUploaderLock()
    {
        using IDisposable? uploaderLock = _storage.TryAcquireUploaderLock();

        _storage.HasPendingTelemetry().Should().BeFalse();
    }

    [Fact]
    public void TryAcquireUploaderLock_HeldElsewhere_ReturnsNullUntilReleased()
    {
        IDisposable? first = _storage.TryAcquireUploaderLock();
        first.Should().NotBeNull();

        new TelemetryStorage(_settings).TryAcquireUploaderLock().Should().BeNull();

        first!.Dispose();
        using IDisposable? second = _storage.TryAcquireUploaderLock();
        second.Should().NotBeNull();
    }
}
