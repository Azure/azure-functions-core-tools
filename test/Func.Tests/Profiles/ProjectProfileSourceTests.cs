// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Tests.IO;

namespace Azure.Functions.Cli.Tests.Profiles;

public sealed class ProjectProfileSourceTests
{
    [Fact]
    public async Task LoadAsync_UsesEachWorkingDirectoryFileSystem()
    {
        InMemoryFileSystem firstFileSystem = new();
        InMemoryFileSystem secondFileSystem = new();
        IDirectory projectDirectory = firstFileSystem.GetDirectory("project");
        string path = Path.Combine(projectDirectory.FullName, ".func", "profiles.json");
        firstFileSystem.AddFile(path, """{"first":{"host":{"version":"[4.0.0, 5.0.0)"}}}""");
        secondFileSystem.AddFile(path, """{"second":{"host":{"version":"[4.0.0, 5.0.0)"}}}""");
        ProjectProfileSource source = new(new ProfileDocumentParser());

        ProfileSourceSnapshot first = await source.LoadAsync(
            new ProfileSourceContext(projectDirectory), TestContext.Current.CancellationToken);
        ProfileSourceSnapshot second = await source.LoadAsync(
            new ProfileSourceContext(secondFileSystem.GetDirectory(projectDirectory.FullName)), TestContext.Current.CancellationToken);

        first.Source.Path.Should().Be(path);
        first.Profiles.Keys.Should().Equal("first");
        second.Profiles.Keys.Should().Equal("second");
    }
}
