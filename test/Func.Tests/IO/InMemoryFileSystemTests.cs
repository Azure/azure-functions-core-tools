// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class InMemoryFileSystemTests
{
    [Fact]
    public async Task Entries_ReflectChangesThroughOtherHandles()
    {
        InMemoryFileSystem fileSystem = new();
        IDirectory directory = fileSystem.GetDirectory("data");
        IFile file = directory.GetFile("content.txt");
        directory.Exists.Should().BeFalse();
        file.Exists.Should().BeFalse();

        fileSystem.GetDirectory(directory.FullName).Create();
        await fileSystem.GetFile(file.FullName).WriteAllTextAsync("first", TestContext.Current.CancellationToken);

        directory.Exists.Should().BeTrue();
        file.Exists.Should().BeTrue();
        file.Length.Should().Be(5);
        await fileSystem.GetFile(file.FullName).WriteAllTextAsync(
            "updated contents", TestContext.Current.CancellationToken);
        file.Length.Should().Be(16);
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("updated contents");

        fileSystem.GetDirectory(directory.FullName).Delete(recursive: true);
        directory.Exists.Should().BeFalse();
        file.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task WriteAllTextAsync_WithoutOverwrite_PreservesExistingContent()
    {
        InMemoryFileSystem fileSystem = new();
        IFile file = fileSystem.GetFile(Path.Combine("data", "content.txt")).EnsureDirectory();

        await file.WriteAllTextAsync("first", overwrite: false, TestContext.Current.CancellationToken);

        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("first");
        await Assert.ThrowsAsync<IOException>(
            () => file.WriteAllTextAsync("second", overwrite: false, TestContext.Current.CancellationToken));
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("first");
        fileSystem.AllFiles.Should().Equal(file.FullName);
    }

    [Fact]
    public async Task Instances_IsolateFilesWithoutWritingToDisk()
    {
        string path = Path.Combine(Path.GetTempPath(), $"func-in-memory-{Guid.NewGuid():N}", "content.txt");
        InMemoryFileSystem first = new();
        InMemoryFileSystem second = new();
        IFile file = first.GetFile(path).EnsureDirectory();

        await file.WriteAllTextAsync("in memory", TestContext.Current.CancellationToken);

        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("in memory");
        second.GetFile(path).Exists.Should().BeFalse();
        File.Exists(path).Should().BeFalse();
        Directory.Exists(file.Directory!.FullName).Should().BeFalse();
    }

    [Fact]
    public void TempDirectory_ExistsAndSupportsFileCreation()
    {
        InMemoryFileSystem fileSystem = new();
        IDirectory tempDirectory = fileSystem.TempDirectory;
        IFile file = tempDirectory.GetFile("content.txt");

        tempDirectory.Exists.Should().BeTrue();
        Path.IsPathFullyQualified(tempDirectory.FullName).Should().BeTrue();
        using (Stream stream = file.Create())
        {
            stream.Write("contents"u8);
        }

        file.Exists.Should().BeTrue();
        file.Length.Should().Be(8);
        File.Exists(file.FullName).Should().BeFalse();
    }

    [Fact]
    public async Task CopyAndMove_ReturnNewHandlesAndKeepOriginalPathBindings()
    {
        InMemoryFileSystem fileSystem = new();
        IDirectory source = fileSystem.GetDirectory("source");
        IFile file = source.GetFile("content.txt").EnsureDirectory();
        await file.WriteAllTextAsync("contents", TestContext.Current.CancellationToken);

        IFile copy = file.CopyTo(source.GetFile("copy.txt").FullName);
        IFile moved = file.MoveTo(source.GetFile("moved.txt").FullName);
        IDirectory destination = source.MoveTo(fileSystem.GetDirectory("destination").FullName);

        file.Exists.Should().BeFalse();
        copy.Exists.Should().BeFalse();
        moved.Exists.Should().BeFalse();
        source.Exists.Should().BeFalse();
        (await destination.GetFile("copy.txt").ReadAllTextAsync(TestContext.Current.CancellationToken))
            .Should().Be("contents");
        (await destination.GetFile("moved.txt").ReadAllTextAsync(TestContext.Current.CancellationToken))
            .Should().Be("contents");
        destination.GetFile("moved.txt").FileSystem.Should().BeSameAs(fileSystem);
    }

    [Fact]
    public void ResolveFinalLinkTarget_RegularFile_ReturnsNull()
    {
        InMemoryFileSystem fileSystem = new();
        IFile file = fileSystem.AddEmptyFile("file.txt");

        file.ResolveFinalLinkTarget().Should().BeNull();
    }

    [Fact]
    public void ResolveFinalLinkTarget_MissingFile_Throws()
    {
        InMemoryFileSystem fileSystem = new();
        IFile file = fileSystem.GetFile("missing.txt");

        ((Action)(() => file.ResolveFinalLinkTarget())).Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void LastWriteTimeUtc_SetOnMissingFile_ThrowsWithoutCreatingFile()
    {
        InMemoryFileSystem fileSystem = new();
        IFile file = fileSystem.GetFile("missing.txt");

        ((Action)(() => file.LastWriteTimeUtc = DateTime.UtcNow)).Should().Throw<FileNotFoundException>();

        file.Exists.Should().BeFalse();
    }
}
