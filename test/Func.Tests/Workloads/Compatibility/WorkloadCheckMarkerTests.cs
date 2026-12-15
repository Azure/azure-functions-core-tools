// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Compatibility;

public sealed class WorkloadCheckMarkerTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "func-cli-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    [Fact]
    public void Matches_OnlyTheFullVersionThatWasWritten()
    {
        Directory.CreateDirectory(_home);
        var marker = new WorkloadCheckMarker(new WorkloadPathsOptions(_home));

        marker.Matches("5.0.0+abc").Should().BeFalse();
        marker.Write("5.0.0+abc");

        marker.Matches("5.0.0+abc").Should().BeTrue();
        marker.Matches("5.0.0+def").Should().BeFalse("a build of the same version is a different CLI");
        marker.Matches("5.0.0").Should().BeFalse();
        File.ReadAllText(Path.Combine(_home, WorkloadCheckMarker.FileName)).Should().Be("5.0.0+abc");
        Directory.GetFiles(_home).Should().ContainSingle("the temporary file is renamed over the marker");
    }

    [Fact]
    public void Write_WithoutAWorkloadHome_CreatesNothing()
    {
        var marker = new WorkloadCheckMarker(new WorkloadPathsOptions(_home));

        marker.Write("5.0.0+abc");

        Directory.Exists(_home).Should().BeFalse();
        marker.Matches("5.0.0+abc").Should().BeFalse();
    }

    [Fact]
    public void Write_WhenTheMarkerCannotBeReplaced_IsIgnored()
    {
        Directory.CreateDirectory(Path.Combine(_home, WorkloadCheckMarker.FileName));
        var marker = new WorkloadCheckMarker(new WorkloadPathsOptions(_home));

        marker.Invoking(m => m.Write("5.0.0+abc")).Should().NotThrow();
        marker.Matches("5.0.0+abc").Should().BeFalse();
        Directory.GetFiles(_home).Should().BeEmpty("the temporary file is removed");
    }

    [Fact]
    public void Clear_RemovesTheMarker()
    {
        Directory.CreateDirectory(_home);
        var marker = new WorkloadCheckMarker(new WorkloadPathsOptions(_home));
        marker.Write("5.0.0+abc");

        marker.Clear();
        marker.Clear();

        marker.Matches("5.0.0+abc").Should().BeFalse();
    }
}
