// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

[Collection(TelemetryPipelineAppContextCollection.Name)]
public class TelemetryExportSettingsTests
{
    private const string ConnectionString =
        "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/";
    private static readonly string _home = Path.Combine(Path.GetTempPath(), "func-home");

    [Fact]
    public void Create_Configured_UsesTelemetryDirectoryUnderHome()
    {
        var settings = TelemetryExportSettings.Create(ConnectionString, null, null, _home);

        settings.Should().NotBeNull();
        settings!.ConnectionString.Should().Be(ConnectionString);
        settings.StorageDirectory.Should().Be(Path.Combine(_home, "telemetry"));
        Path.GetDirectoryName(settings.UploaderLockPath).Should().Be(settings.StorageDirectory);
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData(null, "true")]
    public void Create_OptedOut_ReturnsNull(string? optOut, string? legacyOptOut)
    {
        TelemetryExportSettings.Create(ConnectionString, optOut, legacyOptOut, _home).Should().BeNull();
    }

    [Fact]
    public void PipelineFactory_Constructed_DisablesShutdownDrainAndSharesStorage()
    {
        _ = new TelemetryPipelineFactory();

        AppContext.GetData(TelemetryPipelineFactory.ShutdownDrainBudgetSwitch).Should().Be(0);
        AppContext.GetData(TelemetryPipelineFactory.StorageSubDirectorySwitch).Should().Be(TelemetryPipelineFactory.StorageSubDirectoryName);
    }
}
