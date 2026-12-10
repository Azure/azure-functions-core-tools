// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class UploaderProcessStarterTests
{
    private static readonly string _workingDirectory = Path.GetTempPath();

    [Fact]
    public void CreateStartInfo_AppHost_RunsHiddenCommandDetachedWithoutInheritedHandles()
    {
        string processPath = Path.Combine(_workingDirectory, "func.exe");

        ProcessStartInfo startInfo = UploaderProcessStarter.CreateStartInfo(processPath, processPath, _workingDirectory);

        startInfo.FileName.Should().Be(processPath);
        startInfo.ArgumentList.Should().Equal(TelemetryUploader.CommandName);
        startInfo.StartDetached.Should().BeTrue();
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.CreateNoWindow.Should().BeTrue();
        startInfo.InheritedHandles.Should().NotBeNull().And.BeEmpty();
        startInfo.RedirectStandardInput.Should().BeFalse();
        startInfo.RedirectStandardOutput.Should().BeFalse();
        startInfo.WorkingDirectory.Should().Be(_workingDirectory);
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("dotnet.exe")]
    public void CreateStartInfo_DotnetHost_PassesEntryAssemblyFirst(string host)
    {
        string processPath = Path.Combine(_workingDirectory, host);
        string entryPath = Path.Combine(_workingDirectory, "func.dll");

        ProcessStartInfo startInfo = UploaderProcessStarter.CreateStartInfo(processPath, entryPath, _workingDirectory);

        startInfo.ArgumentList.Should().Equal(entryPath, TelemetryUploader.CommandName);
    }
}
