// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Storage;

public class WorkloadInstallDirectoryTests
{
    [Fact]
    public void GeneratedNames_AddFewCharactersToPayloadPaths()
    {
        // Every generated character lengthens payload paths that Windows tools such as Python limit to 260 characters.
        const string version = "4.43.0-preview.3";

        string unique = WorkloadInstallDirectory.CreateUniqueName(version);
        string staging = WorkloadInstallDirectory.CreateStagingName();

        unique.Length.Should().Be(version.Length + 9);
        WorkloadInstallDirectory.IsValidFor(version, unique).Should().BeTrue();
        WorkloadInstallDirectory.IsUniqueInstallDirectoryName(unique).Should().BeTrue();
        staging.Length.Should().Be(WorkloadInstallDirectory.StagingPrefix.Length + 8);
    }
}
