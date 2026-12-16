// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryStoragePathTests
{
    [Fact]
    public void CreatePaths_SameKey_UsesMatchingPartition()
    {
        string firstStorage = TelemetryStoragePath.CreatePartition("root", "key");
        string secondStorage = TelemetryStoragePath.CreatePartition("root", "key");
        string lockPath = TelemetryStoragePath.CreateLockPath("root", "key", "drain");

        firstStorage.Should().Be(secondStorage);
        Path.GetFileNameWithoutExtension(lockPath).Should().Be($"{Path.GetFileName(firstStorage)}.drain");
        Path.GetDirectoryName(lockPath).Should().Be(Path.Combine("root", "locks"));
    }

    [Fact]
    public void CreatePartition_DifferentKeys_UsesDifferentPartition()
    {
        string first = TelemetryStoragePath.CreatePartition("root", "first");
        string second = TelemetryStoragePath.CreatePartition("root", "second");

        first.Should().NotBe(second);
    }

    [Fact]
    public void CreatePartition_DifferentIngestionEndpoints_UsesDifferentPartition()
    {
        string first = TelemetryStoragePath.CreatePartition("root", "InstrumentationKey=key;IngestionEndpoint=https://west.example");
        string second = TelemetryStoragePath.CreatePartition("root", "InstrumentationKey=key;IngestionEndpoint=https://east.example");

        first.Should().NotBe(second);
    }
}
