// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;

namespace Azure.Functions.Cli.Tests.Commands;

public class VersionCheckerTests
{
    [Fact]
    public async Task CheckForUpdateAsync_ReturnsNullOnCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        string userHome = Path.Combine(Path.GetTempPath(), "func-cli-tests", Guid.NewGuid().ToString("N"));
        var paths = new CliConfigurationPathsOptions(userHome);

        string? result = await VersionChecker.CheckForUpdateAsync(paths, cts.Token);

        result.Should().BeNull();
    }

    [Theory]
    [InlineData("9999.0.0", "9999.0.0")]
    [InlineData("0.0.0", null)]
    public async Task CheckForUpdateAsync_UsesUserConfigurationPathsForCache(string cachedVersion, string? expectedVersion)
    {
        string userHome = Path.Combine(Path.GetTempPath(), "func-cli-tests", Guid.NewGuid().ToString("N"));
        var paths = new CliConfigurationPathsOptions(userHome);

        try
        {
            Directory.CreateDirectory(paths.Home);
            File.WriteAllText(paths.VersionCachePath, cachedVersion);

            string? result = await VersionChecker.CheckForUpdateAsync(paths, TestContext.Current.CancellationToken);

            result.Should().Be(expectedVersion);
        }
        finally
        {
            if (Directory.Exists(userHome))
            {
                Directory.Delete(userHome, recursive: true);
            }
        }
    }
}
