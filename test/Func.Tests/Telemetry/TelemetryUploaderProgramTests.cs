// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderProgramTests(ITestOutputHelper output)
{
    private readonly CliProcessTestRunner _runner = new(output);

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Program_UploadInvocation_ExitsSilentlyWithoutParsing()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"func-upload-telemetry-{Guid.NewGuid():N}");
        string home = Path.Combine(directory, "home");
        string project = Path.Combine(directory, "project");
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(60));

        try
        {
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(project);

            // The parser would reject an unknown command with a non-zero exit and an error.
            CliProcessTestRunner.CliResult result = await _runner.RunAsync(
                directory, home, Path.Combine(directory, "workload-home"), project, [TelemetryUploader.CommandName], cancellation.Token);

            result.ExitCode.Should().Be(0);
            result.StandardOutput.Should().BeEmpty();
            result.StandardError.Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
