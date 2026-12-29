// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class TemplateEngineFileSystemTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-template-engine-filesystem-");
    private readonly SystemFileSystem _fileSystem = new();
    private readonly TemplateEngineFileSystem _engineFileSystem;

    public TemplateEngineFileSystemTests() => _engineFileSystem = new(_fileSystem);

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void CreateFile_CreatesReadableAndWritableStream()
    {
        string path = Path.Combine(_root.FullName, "template.txt");
        using Stream stream = _engineFileSystem.CreateFile(path);
        stream.CanRead.Should().BeTrue();
        stream.CanWrite.Should().BeTrue();

        stream.WriteByte(42);
        stream.Position = 0;
        stream.ReadByte().Should().Be(42);
    }

    [Fact]
    public void GetFileAttributes_AndSetLastWriteTimeUtc_SupportFilesAndDirectories()
    {
        string directoryPath = Path.Combine(_root.FullName, "folder");
        _engineFileSystem.CreateDirectory(directoryPath);
        string filePath = Path.Combine(directoryPath, "file.txt");
        _engineFileSystem.WriteAllText(filePath, "content");

        _engineFileSystem.GetFileAttributes(filePath).Should().Be(File.GetAttributes(filePath));
        _engineFileSystem.GetFileAttributes(directoryPath).Should().Be(File.GetAttributes(directoryPath));

        DateTime fileTimestamp = new(2022, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        DateTime directoryTimestamp = new(2021, 4, 5, 6, 7, 8, DateTimeKind.Utc);
        _engineFileSystem.SetLastWriteTimeUtc(filePath, fileTimestamp);
        _engineFileSystem.SetLastWriteTimeUtc(directoryPath, directoryTimestamp);

        _engineFileSystem.GetLastWriteTimeUtc(filePath).Should().Be(fileTimestamp);
        _engineFileSystem.GetLastWriteTimeUtc(directoryPath).Should().Be(directoryTimestamp);
    }

    [Fact]
    public void FileCopy_WhenTargetExistsAndOverwriteIsFalse_ThrowsWithoutReplacingTarget()
    {
        string sourcePath = Path.Combine(_root.FullName, "source.txt");
        string targetPath = Path.Combine(_root.FullName, "target.txt");
        _engineFileSystem.WriteAllText(sourcePath, "source");
        _engineFileSystem.WriteAllText(targetPath, "target");

        ((Action)(() => _engineFileSystem.FileCopy(sourcePath, targetPath, overwrite: false)))
            .Should().Throw<IOException>();

        _engineFileSystem.ReadAllText(targetPath).Should().Be("target");
    }

    [Fact]
    public void EnumerateFileSystemEntries_ReturnsFilesAndDirectories()
    {
        string directoryPath = Path.Combine(_root.FullName, "folder");
        string filePath = Path.Combine(_root.FullName, "file.txt");
        _engineFileSystem.CreateDirectory(directoryPath);
        _engineFileSystem.WriteAllText(filePath, "content");

        _engineFileSystem.EnumerateFileSystemEntries(_root.FullName, "*", SearchOption.TopDirectoryOnly)
            .Should().BeEquivalentTo(directoryPath, filePath);
    }

    [Fact]
    public void WriteAllText_AndReadAllText_RoundTripUtf8WithoutBom()
    {
        string path = Path.Combine(_root.FullName, "unicode.txt");
        const string text = "café — 東京 🌟";

        _engineFileSystem.WriteAllText(path, text);

        byte[] bytes = File.ReadAllBytes(path);
        bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()).Should().BeFalse();
        bytes.Should().Equal(Encoding.UTF8.GetBytes(text));
        _engineFileSystem.ReadAllText(path).Should().Be(text);
    }
}
