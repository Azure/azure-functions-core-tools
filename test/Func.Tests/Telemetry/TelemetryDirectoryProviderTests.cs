// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryDirectoryProviderTests
{
    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    public void TryCreateRoot_InvalidUserProfile_ReturnsFalse(string userProfile)
    {
        TestTelemetryDirectoryProvider provider = new(userProfile);

        bool result = provider.TryCreateRoot(out string? telemetryRoot);

        result.Should().BeFalse();
        telemetryRoot.Should().BeNull();
    }

    [Fact]
    public void TryCreateRoot_ValidUserProfile_CreatesTelemetryDirectory()
    {
        string userProfile = Path.Combine(Path.GetTempPath(), $"func-telemetry-home-{Guid.NewGuid():N}");
        TestTelemetryDirectoryProvider provider = new(userProfile);

        try
        {
            bool result = provider.TryCreateRoot(out string? telemetryRoot);

            result.Should().BeTrue();
            telemetryRoot.Should().Be(Path.Combine(userProfile, ".azure-functions", "telemetry"));
            Directory.Exists(telemetryRoot).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(userProfile, recursive: true);
        }
    }

    private sealed class TestTelemetryDirectoryProvider(string userProfile) : TelemetryDirectoryProvider
    {
        protected override string GetUserProfilePath() => userProfile;
    }
}
