// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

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
    public void AreSameDirectory_DifferentPathsToSameDirectory_ReturnsTrue()
    {
        string alias = Path.Combine(_tempDirectory, ".");

        _fileSystem.AreSameDirectory(_tempDirectory, alias).Should().BeTrue();
    }

    [Fact]
    public void AreSameDirectory_DifferentDirectories_ReturnsFalse()
    {
        string first = Path.Combine(_tempDirectory, "first");
        string second = Path.Combine(_tempDirectory, "second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);

        _fileSystem.AreSameDirectory(first, second).Should().BeFalse();
    }

    [Fact]
    public void AreSameDirectory_CaseAlias_UsesFilesystemSemantics()
    {
        string path = Path.Combine(_tempDirectory, "MixedCase");
        string alias = Path.Combine(_tempDirectory, "mixedcase");
        Directory.CreateDirectory(path);

        if (Directory.Exists(alias))
        {
            _fileSystem.AreSameDirectory(path, alias).Should().BeTrue();
        }
        else
        {
            Directory.CreateDirectory(alias);
            _fileSystem.AreSameDirectory(path, alias).Should().BeFalse();
        }
    }

    [Fact]
    public void AreSameDirectory_UnicodeNormalizationAlias_UsesFilesystemSemantics()
    {
        string path = Path.Combine(_tempDirectory, "caf\u00e9");
        string alias = Path.Combine(_tempDirectory, "cafe\u0301");
        Directory.CreateDirectory(path);

        if (Directory.Exists(alias))
        {
            _fileSystem.AreSameDirectory(path, alias).Should().BeTrue();
        }
        else
        {
            Directory.CreateDirectory(alias);
            _fileSystem.AreSameDirectory(path, alias).Should().BeFalse();
        }
    }

    [Fact]
    public void AreSameDirectory_DirectorySymbolicLink_ResolvesTarget()
    {
        string target = Path.Combine(_tempDirectory, "target");
        string link = Path.Combine(_tempDirectory, "link");
        Directory.CreateDirectory(target);
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
        }

        _fileSystem.AreSameDirectory(target, link).Should().BeTrue();
    }

    [Fact]
    public void AreSameDirectory_LongPath_ResolvesDirectory()
    {
        string path = _tempDirectory;
        for (int i = 0; i < 5; i++)
        {
            path = Path.Combine(path, new string((char)('a' + i), 50));
        }

        Directory.CreateDirectory(path);

        _fileSystem.AreSameDirectory(path, Path.Combine(path, ".")).Should().BeTrue();
    }

    [Fact]
    public void AreSameDirectory_MissingOrNonDirectoryPath_Throws()
    {
        string file = Path.Combine(_tempDirectory, "file");
        string missing = Path.Combine(_tempDirectory, "missing");
        File.WriteAllText(file, string.Empty);

        Action nonDirectory = () => _fileSystem.AreSameDirectory(_tempDirectory, file);
        Action nonexistent = () => _fileSystem.AreSameDirectory(_tempDirectory, missing);

        nonDirectory.Should().Throw<IOException>();
        nonexistent.Should().Throw<IOException>();
    }

    [Theory]
    [InlineData(null, "directory", "firstPath")]
    [InlineData("directory", null, "secondPath")]
    [InlineData("", "directory", "firstPath")]
    [InlineData("directory", " ", "secondPath")]
    public void AreSameDirectory_InvalidArgument_Throws(string? first, string? second, string parameter)
    {
        Action act = () => _fileSystem.AreSameDirectory(first!, second!);

        act.Should().Throw<ArgumentException>().WithParameterName(parameter);
    }

    [Fact]
    public void ResolveFinalLinkTarget_ChainedSymlinks_ReturnsFinalTarget()
    {
        // Arrange
        string targetPath = Path.Combine(_tempDirectory, "func.exe");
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
        string path = Path.Combine(_tempDirectory, "func.exe");
        File.WriteAllText(path, string.Empty);

        // Act
        string? resolved = _fileSystem.ResolveFinalLinkTarget(path);

        // Assert
        resolved.Should().BeNull();
    }
}
