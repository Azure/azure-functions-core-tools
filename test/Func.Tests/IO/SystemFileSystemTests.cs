// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class SystemFileSystemTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-system-filesystem-");
    private readonly SystemFileSystem _fileSystem = new();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task FileOperations_ReflectExternalChangesAndPreserveOwnership()
    {
        IFile file = _fileSystem.GetDirectory(_root.FullName).GetFile("a.txt");
        file.Exists.Should().BeFalse();

        await file.WriteAllTextAsync("hello", TestContext.Current.CancellationToken);

        file.Exists.Should().BeTrue();
        file.Length.Should().Be(5);
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("hello");
        File.WriteAllText(file.FullName, "updated");
        file.Length.Should().Be(7);
        DateTime timestamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file.FullName, timestamp);
        file.LastWriteTimeUtc.Should().Be(timestamp);
        file.FileSystem.Should().BeSameAs(_fileSystem);
        file.Directory!.FileSystem.Should().BeSameAs(_fileSystem);
        file.Delete();
        file.Exists.Should().BeFalse();
    }

    [Fact]
    public void LastWriteTimeUtc_Set_UpdatesExistingFile()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "x");
        DateTime timestamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        file.LastWriteTimeUtc = timestamp;

        File.GetLastWriteTimeUtc(file.FullName).Should().Be(timestamp);
    }

    [Fact]
    public void LastWriteTimeUtc_SetOnMissingFile_ThrowsWithoutCreatingFile()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"));

        ((Action)(() => file.LastWriteTimeUtc = DateTime.UtcNow)).Should().Throw<FileNotFoundException>();

        File.Exists(file.FullName).Should().BeFalse();
    }

    [Fact]
    public void LastWriteTimeUtc_SetWithMissingParent_ThrowsDirectoryNotFound()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing", "a.txt"));

        ((Action)(() => file.LastWriteTimeUtc = DateTime.UtcNow)).Should().Throw<DirectoryNotFoundException>();
    }

    [Fact]
    public void Create_TruncatesExistingFileAndAllowsReadingAndWriting()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.bin"));
        File.WriteAllBytes(file.FullName, [1, 2, 3, 4]);

        ((Action)(() => file.Create(overwrite: false))).Should().Throw<IOException>();
        File.ReadAllBytes(file.FullName).Should().Equal(1, 2, 3, 4);

        using (Stream output = file.Create())
        {
            output.Write([5, 6]);
            output.Position = 0;
            output.ReadByte().Should().Be(5);
        }

        using Stream input = file.OpenRead();
        using MemoryStream contents = new();
        input.CopyTo(contents);
        contents.ToArray().Should().Equal(5, 6);
    }

    [Fact]
    public void CopyAndMove_RespectOverwriteAndKeepOriginalPath()
    {
        IFile source = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        string destination = Path.Combine(_root.FullName, "b.txt");
        File.WriteAllText(source.FullName, "new");
        File.WriteAllText(destination, "old");

        ((Action)(() => source.CopyTo(destination))).Should().Throw<IOException>();
        IFile copy = source.CopyTo(destination, overwrite: true);
        copy.FileSystem.Should().BeSameAs(_fileSystem);
        File.ReadAllText(copy.FullName).Should().Be("new");
        ((Action)(() => source.MoveTo(destination))).Should().Throw<IOException>();

        IFile moved = source.MoveTo(destination, overwrite: true);

        moved.FullName.Should().Be(destination);
        moved.Exists.Should().BeTrue();
        moved.FileSystem.Should().BeSameAs(_fileSystem);
        source.FullName.Should().Be(Path.Combine(_root.FullName, "a.txt"));
        source.Exists.Should().BeFalse();
    }

    [Fact]
    public void DirectoryOperations_NavigateEnumerateAndDelete()
    {
        IDirectory root = _fileSystem.GetDirectory(_root.FullName + Path.DirectorySeparatorChar);
        IDirectory sub = root.GetDirectory("sub");
        sub.Exists.Should().BeFalse();
        sub.Create();
        File.WriteAllText(sub.GetFile("a.json").FullName, "{}");
        File.WriteAllText(sub.GetFile("b.txt").FullName, "x");

        root.FullName.Should().Be(_root.FullName);
        sub.Exists.Should().BeTrue();
        sub.Name.Should().Be("sub");
        sub.Parent!.FullName.Should().Be(root.FullName);
        sub.Parent.FileSystem.Should().BeSameAs(_fileSystem);
        sub.EnumerateFiles().Select(f => f.Name).Should().BeEquivalentTo("a.json", "b.txt");
        sub.EnumerateFiles("*.json").Select(f => f.Name).Should().Equal("a.json");
        root.EnumerateFiles("*", SearchOption.AllDirectories).Should().HaveCount(2)
            .And.OnlyContain(f => ReferenceEquals(f.FileSystem, _fileSystem));
        root.EnumerateDirectories().Should().ContainSingle()
            .Which.FileSystem.Should().BeSameAs(_fileSystem);
        sub.LastWriteTimeUtc.Should().Be(Directory.GetLastWriteTimeUtc(sub.FullName));
        ((Action)(() => sub.Delete())).Should().Throw<IOException>();

        sub.Delete(recursive: true);

        sub.Exists.Should().BeFalse();
        sub.Delete();
    }

    [Fact]
    public void EnumerateFilesAndDirectories_FilterNamesWithOptionalRecursion()
    {
        IDirectory parent = _fileSystem.GetDirectory(_root.FullName);
        IDirectory root = parent.GetDirectory("enumerate");
        root.Create();
        IDirectory directMatch = root.GetDirectory("a-cache");
        IDirectory nestedMatch = root.GetDirectory(Path.Combine("other", "b-cache"));
        directMatch.Create();
        nestedMatch.Create();
        IFile directFile = root.GetFile("first.json");
        IFile nestedFile = nestedMatch.GetFile("nested.json");
        File.WriteAllText(directFile.FullName, "{}");
        File.WriteAllText(root.GetFile("notes.txt").FullName, "x");
        File.WriteAllText(nestedFile.FullName, "{}");

        root.EnumerateFiles("*.json").Select(f => f.FullName).Should().Equal(directFile.FullName);
        root.EnumerateFiles("*.json", SearchOption.AllDirectories).Select(f => f.FullName).Should()
            .BeEquivalentTo(directFile.FullName, nestedFile.FullName);
        root.EnumerateDirectories("*-cache").Select(d => d.FullName).Should().Equal(directMatch.FullName);
        root.EnumerateDirectories("*-cache", SearchOption.AllDirectories).Select(d => d.FullName).Should()
            .BeEquivalentTo(directMatch.FullName, nestedMatch.FullName);
    }

    [Fact]
    public void RootDirectory_HasNoParentAndRetainsRootName()
    {
        string path = Path.GetPathRoot(_root.FullName)!;

        IDirectory root = _fileSystem.GetDirectory(path);

        root.Parent.Should().BeNull();
        root.FullName.Should().Be(path);
        root.Name.Should().Be(path);
    }

    [Fact]
    public void MissingEntries_DeleteIsNoOpAndReadsFail()
    {
        IDirectory directory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "missing"));
        IFile file = directory.GetFile("a.txt");

        directory.Delete();
        file.Delete();

        ((Action)(() => file.OpenRead())).Should().Throw<DirectoryNotFoundException>();
        ((Action)(() => directory.EnumerateFiles().Count())).Should().Throw<DirectoryNotFoundException>();
        IFile missingFile = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"));
        ((Action)(() => missingFile.OpenRead())).Should().Throw<FileNotFoundException>();
        ((Action)(() => _ = missingFile.Length)).Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public async Task AsyncOperations_PropagateCancellation()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "hello");
        using CancellationTokenSource source = new();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.ReadAllTextAsync(source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.WriteAllTextAsync("new", source.Token));
        File.ReadAllText(file.FullName).Should().Be("hello");
        Directory.GetFiles(_root.FullName).Should().Equal(file.FullName);
    }

    [Fact]
    public async Task WriteAllTextAsync_ReplacesExistingFileWithoutLeavingTempFiles()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "a much longer original value");

        await file.WriteAllTextAsync("new", TestContext.Current.CancellationToken);

        File.ReadAllText(file.FullName).Should().Be("new");
        Directory.GetFiles(_root.FullName).Should().Equal(file.FullName);
    }

    [Fact]
    public async Task WriteAllTextAsync_LongValidFileName_DoesNotExceedTemporaryNameLimit()
    {
        IFile file = _fileSystem.GetDirectory(_root.FullName).GetFile(new string('a', 240));

        await file.WriteAllTextAsync("content", TestContext.Current.CancellationToken);

        File.ReadAllText(file.FullName).Should().Be("content");
        Directory.GetFiles(_root.FullName).Should().Equal(file.FullName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public async Task WriteAllTextAsync_UsesDefaultUnixMode(bool overwrite)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        string expectedPath = Path.Combine(_root.FullName, "expected.txt");
        File.WriteAllText(expectedPath, string.Empty);
        UnixFileMode expectedMode = File.GetUnixFileMode(expectedPath);
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "actual.txt"));
        if (overwrite)
        {
            File.WriteAllText(file.FullName, "old");
            File.SetUnixFileMode(file.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await file.WriteAllTextAsync("content", overwrite, TestContext.Current.CancellationToken);

        File.GetUnixFileMode(file.FullName).Should().Be(expectedMode);
    }

    [Fact]
    public async Task WriteAllTextAsync_WithoutOverwrite_CreatesFileAndPreservesExistingContent()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));

        await file.WriteAllTextAsync("first", overwrite: false, TestContext.Current.CancellationToken);

        File.ReadAllText(file.FullName).Should().Be("first");
        await Assert.ThrowsAsync<IOException>(
            () => file.WriteAllTextAsync("second", overwrite: false, TestContext.Current.CancellationToken));
        File.ReadAllText(file.FullName).Should().Be("first");
        Directory.GetFiles(_root.FullName).Should().Equal(file.FullName);
    }

    [Fact]
    public async Task WriteAllTextAsync_MissingDirectory_ThrowsWithoutCreatingIt()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing", "a.txt"));

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => file.WriteAllTextAsync("new", TestContext.Current.CancellationToken));

        file.Directory!.Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void InvalidPaths_Throw(string? path)
    {
        IDirectory directory = _fileSystem.GetDirectory(_root.FullName);
        IFile file = directory.GetFile("a.txt");

        ((Action)(() => _fileSystem.GetFile(path!))).Should().Throw<ArgumentException>();
        ((Action)(() => _fileSystem.GetDirectory(path!))).Should().Throw<ArgumentException>();
        ((Action)(() => directory.GetFile(path!))).Should().Throw<ArgumentException>();
        ((Action)(() => directory.GetDirectory(path!))).Should().Throw<ArgumentException>();
        ((Action)(() => file.CopyTo(path!))).Should().Throw<ArgumentException>();
        ((Action)(() => file.MoveTo(path!))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Open_HonorsModeAndAccess()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));

        using (Stream stream = file.Open(FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("hi"u8);
            stream.CanRead.Should().BeFalse();
        }

        using (Stream stream = file.Open(FileMode.Append))
        {
            stream.Write("!"u8);
        }

        File.ReadAllText(file.FullName).Should().Be("hi!");
        ((Action)(() => file.Open(FileMode.CreateNew, FileAccess.Write).Dispose())).Should().Throw<IOException>();
        ((Action)(() => _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"))
            .Open(FileMode.Open, FileAccess.Read)))
            .Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void Open_Options_HonorsAccessAndDeleteOnClose()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.DeleteOnClose,
        };

        using (Stream stream = file.Open(options))
        {
            stream.CanRead.Should().BeFalse();
            stream.CanWrite.Should().BeTrue();
            stream.Write("hello"u8);
        }

        file.Exists.Should().BeFalse();
    }

    [Fact]
    public void Open_NullOptions_Throws()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));

        ((Action)(() => file.Open((FileStreamOptions)null!))).Should().Throw<ArgumentNullException>();

        file.Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, "xy")]
    [InlineData(true, "xycd")]
    public void OpenWrite_CreatesOrOverwritesWithoutTruncating(bool exists, string expectedContents)
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        if (exists)
        {
            File.WriteAllText(file.FullName, "abcd");
        }

        using (Stream stream = file.OpenWrite())
        {
            stream.CanRead.Should().BeFalse();
            stream.Write("xy"u8);
        }

        File.ReadAllText(file.FullName).Should().Be(expectedContents);
    }

    [Fact]
    public void DirectoryMoveTo_MovesAtomicallyAndRejectsInvalidTargets()
    {
        IDirectory source = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "source"));
        source.GetDirectory("nested").Create();
        File.WriteAllText(source.GetDirectory("nested").GetFile("a.txt").FullName, "hello");
        IDirectory existing = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "existing"));
        existing.Create();
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "file.txt"));
        File.WriteAllText(file.FullName, "x");

        ((Action)(() => source.MoveTo(existing.FullName))).Should().Throw<IOException>();
        ((Action)(() => source.MoveTo(source.GetDirectory("inner").FullName))).Should().Throw<IOException>();
        ((Action)(() => source.MoveTo(Path.Combine(_root.FullName, "missing", "dest"))))
            .Should().Throw<DirectoryNotFoundException>();
        ((Action)(() => _fileSystem.GetDirectory(file.FullName).MoveTo(Path.Combine(_root.FullName, "moved-file"))))
            .Should().Throw<DirectoryNotFoundException>();

        IDirectory moved = source.MoveTo(Path.Combine(_root.FullName, "moved"));

        source.Exists.Should().BeFalse();
        moved.FileSystem.Should().BeSameAs(_fileSystem);
        File.ReadAllText(moved.GetDirectory("nested").GetFile("a.txt").FullName).Should().Be("hello");
        file.Exists.Should().BeTrue();
    }

    [Fact]
    public void Attributes_GetAndSetOnFilesAndDirectories()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "file.txt"));
        File.WriteAllText(file.FullName, "x");
        IDirectory directory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "dir"));
        directory.Create();

        file.Attributes |= FileAttributes.ReadOnly;

        file.Attributes.Should().HaveFlag(FileAttributes.ReadOnly);
        new FileInfo(file.FullName).IsReadOnly.Should().BeTrue();
        directory.Attributes.Should().HaveFlag(FileAttributes.Directory);

        file.Attributes &= ~FileAttributes.ReadOnly;

        new FileInfo(file.FullName).IsReadOnly.Should().BeFalse();
        IFile missingFile = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"));
        IDirectory missingDirectory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "missing"));
        ((Func<FileAttributes>)(() => missingFile.Attributes)).Should().Throw<FileNotFoundException>();
        ((Func<FileAttributes>)(() => missingDirectory.Attributes)).Should().Throw<DirectoryNotFoundException>();
        ((Action)(() => missingDirectory.Attributes = FileAttributes.Normal))
            .Should().Throw<DirectoryNotFoundException>();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void UnixFileMode_GetAndSetOnFilesAndDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "script.sh"));
        File.WriteAllText(file.FullName, "x");
        IDirectory directory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "dir"));
        directory.Create();

        file.UnixFileMode |= UnixFileMode.UserExecute;
        directory.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        File.GetUnixFileMode(file.FullName).Should().HaveFlag(UnixFileMode.UserExecute);
        file.UnixFileMode.Should().HaveFlag(UnixFileMode.UserExecute);
        directory.UnixFileMode.Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        IFile missingFile = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.sh"));
        IDirectory missingDirectory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "missing"));
        ((Func<UnixFileMode>)(() => missingFile.UnixFileMode)).Should().Throw<FileNotFoundException>();
        ((Func<UnixFileMode>)(() => missingDirectory.UnixFileMode)).Should().Throw<DirectoryNotFoundException>();
        ((Action)(() => missingDirectory.UnixFileMode = UnixFileMode.UserRead))
            .Should().Throw<DirectoryNotFoundException>();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void CreateWithUnixFileMode_AppliesModeToNewDirectoryOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        IDirectory existing = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "existing"));
        existing.Create();
        UnixFileMode existingMode = existing.UnixFileMode;
        IDirectory directory = existing.GetDirectory(Path.Combine("parent", "child"));

        directory.Create(Private);
        existing.Create(Private);

        directory.UnixFileMode.Should().Be(Private);
        existing.UnixFileMode.Should().Be(existingMode);
    }

    [Fact]
    public void CurrentDirectory_ReturnsProcessWorkingDirectory()
    {
        IDirectory current = _fileSystem.CurrentDirectory;

        current.FullName.Should().Be(Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory));
        current.FileSystem.Should().BeSameAs(_fileSystem);
    }

    [Fact]
    public void TempDirectory_ReturnsSystemTempPath()
    {
        IDirectory temp = _fileSystem.TempDirectory;

        temp.FullName.Should().Be(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
        temp.FileSystem.Should().BeSameAs(_fileSystem);
    }

    [Fact]
    public void ResolveFinalLinkTarget_FollowsChainedLinksOrReturnsNull()
    {
        string targetFile = Path.Combine(_root.FullName, "target.txt");
        File.WriteAllText(targetFile, string.Empty);
        string targetDirectory = Directory.CreateDirectory(Path.Combine(_root.FullName, "target")).FullName;
        string fileLink = Path.Combine(_root.FullName, "file-link");
        string directoryLink = Path.Combine(_root.FullName, "directory-link");
        try
        {
            File.CreateSymbolicLink(Path.Combine(_root.FullName, "intermediate.txt"), targetFile);
            File.CreateSymbolicLink(fileLink, Path.Combine(_root.FullName, "intermediate.txt"));
            Directory.CreateSymbolicLink(directoryLink, targetDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
        }

        // Windows returns the on-disk casing, which can differ from TEMP's casing.
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string.Equals(
            _fileSystem.GetFile(fileLink).ResolveFinalLinkTarget()?.FullName, targetFile, comparison).Should().BeTrue();
        string.Equals(
                _fileSystem.GetDirectory(directoryLink).ResolveFinalLinkTarget()?.FullName, targetDirectory, comparison)
            .Should().BeTrue();
        _fileSystem.GetFile(targetFile).ResolveFinalLinkTarget().Should().BeNull();
        _fileSystem.GetDirectory(targetDirectory).ResolveFinalLinkTarget().Should().BeNull();
    }
}
