// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Tests.Common;

public class DirectoryGuardTests : IDisposable
{
    private readonly string _tempDir;

    public DirectoryGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-dg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void HasNonGitContent_EmptyDirectory_ReturnsFalse()
    {
        bool result = DirectoryGuard.HasNonGitContent(new DirectoryInfo(_tempDir));

        result.Should().BeFalse();
    }

    [Fact]
    public void HasNonGitContent_OnlyGitDirectory_ReturnsFalse()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, ".git"));

        bool result = DirectoryGuard.HasNonGitContent(new DirectoryInfo(_tempDir));

        result.Should().BeFalse();
    }

    [Fact]
    public void HasNonGitContent_WithFile_ReturnsTrue()
    {
        File.WriteAllText(Path.Combine(_tempDir, "README.md"), "hello");

        bool result = DirectoryGuard.HasNonGitContent(new DirectoryInfo(_tempDir));

        result.Should().BeTrue();
    }

    [Fact]
    public void HasNonGitContent_WithNonGitDirectory_ReturnsTrue()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "src"));

        bool result = DirectoryGuard.HasNonGitContent(new DirectoryInfo(_tempDir));

        result.Should().BeTrue();
    }

    [Fact]
    public void HasNonGitContent_ThrowsOnNull()
    {
        FluentActions.Invoking(() => DirectoryGuard.HasNonGitContent(null!)).Should().ThrowExactly<ArgumentNullException>();
    }
}
