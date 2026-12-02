// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;

namespace Azure.Functions.Cli.EndToEnd.Tests;

[Trait("Category", "E2E")]
public sealed class VersionSmokeTests
{
    [Fact(Explicit = true)]
    public async Task Version_FromReferencedCliBuild_PrintsExpectedVersion()
    {
        using CliTestSession cli = new();
        string expectedVersion = FileVersionInfo.GetVersionInfo(cli.AssemblyPath).ProductVersion?.Split('+')[0]
            ?? throw new InvalidOperationException("The CLI build has no product version.");

        CliTestSession.CliResult result = await cli.InvokeAsync(cli.RootPath, ["version"], TestContext.Current.CancellationToken);

        result.ExitCode.Should().Be(0, "stdout: {0}; stderr: {1}", result.StandardOutput, result.StandardError);
        result.StandardError.Should().BeEmpty();
        result.StandardOutput.TrimEnd('\r', '\n').Should().Be(expectedVersion);
    }
}
