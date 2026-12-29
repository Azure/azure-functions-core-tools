// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.FileProviders;

namespace Azure.Functions.Cli.Tests.Common;

public sealed class PhysicalFileSystemTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly PhysicalFileSystem _fileSystem = new();

    public PhysicalFileSystemTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        Directory.Delete(_tempDirectory, recursive: true);
    }

    [Fact]
    public async Task OpenReadIfExists_ExistingFile_ReturnsReadableStream()
    {
        // Arrange
        string path = Path.Combine(_tempDirectory, "metadata.json");
        byte[] expected = [1, 2, 3];
        await File.WriteAllBytesAsync(path, expected, CancellationToken.None);

        // Act
        await using Stream? stream = _fileSystem.OpenReadIfExists(path);

        // Assert
        stream.Should().NotBeNull();
        using MemoryStream actual = new();
        await stream!.CopyToAsync(actual, CancellationToken.None);
        actual.ToArray().Should().Equal(expected);
    }

    [Fact]
    public void OpenReadIfExists_MissingFile_ReturnsNull()
    {
        // Arrange
        string path = Path.Combine(_tempDirectory, "missing.json");

        // Act
        Stream? stream = _fileSystem.OpenReadIfExists(path);

        // Assert
        stream.Should().BeNull();
    }

    [Fact]
    public void GetFileInfo_ExistingFile_ReturnsPhysicalPathAndFreshMetadata()
    {
        // Arrange
        string path = Path.Combine(_tempDirectory, "package.nupkg");
        File.WriteAllText(path, string.Empty);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-10));

        // Act
        IFileInfo first = _fileSystem.GetFileInfo(path);
        DateTime firstLastModified = first.LastModified.UtcDateTime;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        IFileInfo second = _fileSystem.GetFileInfo(path);

        // Assert
        first.PhysicalPath.Should().Be(Path.GetFullPath(path));
        firstLastModified.Should().BeBefore(second.LastModified.UtcDateTime);
        second.LastModified.UtcDateTime.Should().Be(File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ResolveFinalLinkTarget_ChainedSymlinks_ReturnsFinalTarget()
    {
        // Arrange
        string targetPath = Path.Combine(_tempDirectory, "azfunc.exe");
        File.WriteAllText(targetPath, string.Empty);
        string intermediatePath = Path.Combine(_tempDirectory, "intermediate.exe");
        string linkPath = Path.Combine(_tempDirectory, "link.exe");
        try
        {
            File.CreateSymbolicLink(intermediatePath, targetPath);
            File.CreateSymbolicLink(linkPath, intermediatePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
        }

        // Act
        string? resolved = _fileSystem.ResolveFinalLinkTarget(linkPath);

        // Assert
        // Windows returns the on-disk casing, which can differ from TEMP's casing.
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string.Equals(resolved, targetPath, comparison).Should().BeTrue($"'{resolved}' should resolve to '{targetPath}'");
    }

    [Fact]
    public void ResolveFinalLinkTarget_RegularFile_ReturnsNull()
    {
        // Arrange
        string path = Path.Combine(_tempDirectory, "azfunc.exe");
        File.WriteAllText(path, string.Empty);

        // Act
        string? resolved = _fileSystem.ResolveFinalLinkTarget(path);

        // Assert
        resolved.Should().BeNull();
    }
}
