// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class FileSystemExtensionsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-filesystem-extensions-");
    private readonly IFileSystem _fileSystem = new SystemFileSystem();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void TemporaryDirectoryApis_AreNotPublic()
    {
        typeof(TempDirectory).IsNotPublic.Should().BeTrue();
        typeof(TempDirectoryExtensions).IsNotPublic.Should().BeTrue();
        typeof(FileSystemExtensions).GetMethod("GetTempDirectory").Should().BeNull();
        typeof(FileSystemExtensions).GetMethod("CreateTempDirectory").Should().BeNull();
        typeof(FileSystemExtensions).GetMethod("CreateTempSubDirectory").Should().BeNull();
    }

    [Theory]
    [InlineData(FileMode.Open, FileAccess.ReadWrite)]
    [InlineData(FileMode.Append, FileAccess.Write)]
    public void Open_ModeOnly_ForwardsDefaultAccessAndSharing(FileMode mode, FileAccess expectedAccess)
    {
        IFile file = Substitute.For<IFile>();
        using MemoryStream expected = new();
        file.Open(Arg.Any<FileStreamOptions>()).Returns(expected);

        Stream actual = file.Open(mode);

        actual.Should().BeSameAs(expected);
        file.Received(1).Open(Arg.Is<FileStreamOptions>(options =>
            options.Mode == mode && options.Access == expectedAccess && options.Share == FileShare.None));
    }

    [Theory]
    [InlineData(false, FileShare.None)]
    [InlineData(true, FileShare.ReadWrite)]
    public void Open_ExplicitAccess_ForwardsRequestedSharing(bool specifySharing, FileShare expectedShare)
    {
        IFile file = Substitute.For<IFile>();
        using MemoryStream expected = new();
        file.Open(Arg.Any<FileStreamOptions>()).Returns(expected);

        Stream actual = specifySharing
            ? file.Open(FileMode.Open, FileAccess.Read, expectedShare)
            : file.Open(FileMode.Open, FileAccess.Read);

        actual.Should().BeSameAs(expected);
        file.Received(1).Open(Arg.Is<FileStreamOptions>(options =>
            options.Mode == FileMode.Open && options.Access == FileAccess.Read && options.Share == expectedShare));
    }

    [Theory]
    [InlineData(true, FileMode.Open, FileAccess.Read, FileShare.Read)]
    [InlineData(false, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)]
    public void OpenReadAndOpenWrite_ForwardStandardOptions(bool read, FileMode expectedMode, FileAccess expectedAccess, FileShare expectedShare)
    {
        IFile file = Substitute.For<IFile>();
        using MemoryStream expected = new();
        file.Open(Arg.Any<FileStreamOptions>()).Returns(expected);

        Stream actual = read ? file.OpenRead() : file.OpenWrite();

        actual.Should().BeSameAs(expected);
        file.Received(1).Open(Arg.Is<FileStreamOptions>(options =>
            options.Mode == expectedMode && options.Access == expectedAccess && options.Share == expectedShare));
    }

    [Fact]
    public void OpenExtensions_NullFile_Throw()
    {
        IFile file = null!;

        ((Action)(() => file.Open(FileMode.Open))).Should().Throw<ArgumentNullException>();
        ((Action)(() => file.Open(FileMode.Open, FileAccess.Read))).Should().Throw<ArgumentNullException>();
        ((Action)(() => file.Open(FileMode.Open, FileAccess.Read, FileShare.Read))).Should().Throw<ArgumentNullException>();
        ((Action)(() => file.OpenRead())).Should().Throw<ArgumentNullException>();
        ((Action)(() => file.OpenWrite())).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void OpenReadIfExists_ReturnsNullForMissingFileOrDirectory()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "hello");

        using (Stream? stream = file.OpenReadIfExists())
        {
            stream.Should().NotBeNull();
            new StreamReader(stream!).ReadToEnd().Should().Be("hello");
        }

        _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt")).OpenReadIfExists().Should().BeNull();
        _fileSystem.GetFile(Path.Combine(_root.FullName, "missing", "a.txt")).OpenReadIfExists().Should().BeNull();
    }

    [Fact]
    public async Task ReadAllTextIfExistsAsync_ReturnsNullForMissingFileOrDirectory()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "hello");

        (await file.ReadAllTextIfExistsAsync(TestContext.Current.CancellationToken)).Should().Be("hello");
        (await _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"))
            .ReadAllTextIfExistsAsync(TestContext.Current.CancellationToken)).Should().BeNull();
        (await _fileSystem.GetFile(Path.Combine(_root.FullName, "missing", "a.txt"))
            .ReadAllTextIfExistsAsync(TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task WriteAsync_CopiesStreamAndRespectsOverwrite()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        using MemoryStream first = new(Encoding.UTF8.GetBytes("first"));
        await file.WriteAsync(first, overwrite: false, TestContext.Current.CancellationToken);

        using MemoryStream second = new(Encoding.UTF8.GetBytes("2"));
        Func<Task> act = () => file.WriteAsync(second, overwrite: false, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<IOException>();
        File.ReadAllText(file.FullName).Should().Be("first");

        second.Position = 0;
        await file.WriteAsync(second, TestContext.Current.CancellationToken);
        File.ReadAllText(file.FullName).Should().Be("2");
    }

    [Fact]
    public async Task EnsureDirectory_CreatesMissingParentsAndReturnsFile()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a", "b", "c.txt"));

        IFile result = file.EnsureDirectory();
        await result.WriteAllTextAsync("hello", TestContext.Current.CancellationToken);

        result.Should().BeSameAs(file);
        File.ReadAllText(file.FullName).Should().Be("hello");
        file.EnsureDirectory();
    }

    [Fact]
    public async Task GetHashAsync_DefaultsToSha256AndHonorsAlgorithm()
    {
        IFile file = _fileSystem.GetFile(Path.Combine(_root.FullName, "a.txt"));
        File.WriteAllText(file.FullName, "hello");
        byte[] bytes = Encoding.UTF8.GetBytes("hello");

        byte[] sha256 = await file.GetHashAsync(TestContext.Current.CancellationToken);
        byte[] sha512 = await file.GetHashAsync(HashAlgorithmName.SHA512, TestContext.Current.CancellationToken);

        sha256.Should().Equal(SHA256.HashData(bytes));
        sha512.Should().Equal(SHA512.HashData(bytes));
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt")).GetHashAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DirectoryCopyTo_CopiesRecursivelyAndRespectsOverwrite()
    {
        IDirectory source = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "source"));
        source.GetDirectory(Path.Combine("x", "y")).Create();
        File.WriteAllText(source.GetFile("a.txt").FullName, "a");
        File.WriteAllText(source.GetFile(Path.Combine("x", "y", "b.txt")).FullName, "b");
        string destinationPath = Path.Combine(_root.FullName, "destination");

        IDirectory copy = source.CopyTo(destinationPath);
        File.WriteAllText(source.GetFile("a.txt").FullName, "changed");

        File.ReadAllText(copy.GetFile("a.txt").FullName).Should().Be("a");
        File.ReadAllText(copy.GetFile(Path.Combine("x", "y", "b.txt")).FullName).Should().Be("b");
        source.Exists.Should().BeTrue();
        copy.FileSystem.Should().BeSameAs(_fileSystem);
        ((Action)(() => source.CopyTo(destinationPath))).Should().Throw<IOException>();
        source.CopyTo(destinationPath, overwrite: true);
        File.ReadAllText(copy.GetFile("a.txt").FullName).Should().Be("changed");
    }

    [Fact]
    public void DirectoryCopyTo_RejectsMissingSourceAndSelfNesting()
    {
        IDirectory source = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "source"));
        string missingDestination = Path.Combine(_root.FullName, "destination");

        ((Action)(() => source.CopyTo(missingDestination))).Should().Throw<DirectoryNotFoundException>();
        source.Create();
        ((Action)(() => source.CopyTo(source.FullName))).Should().Throw<IOException>();
        ((Action)(() => source.CopyTo(Path.Combine(source.FullName, "child")))).Should().Throw<IOException>();
        source.EnumerateDirectories().Should().BeEmpty();
        _fileSystem.GetDirectory(missingDestination).Exists.Should().BeFalse();
    }

    [Fact]
    public void IsEmpty_ReflectsFilesAndSubdirectories()
    {
        IDirectory directory = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "dir"));

        ((Func<bool>)(() => directory.IsEmpty())).Should().Throw<DirectoryNotFoundException>();
        directory.Create();
        directory.IsEmpty().Should().BeTrue();
        directory.GetDirectory("child").Create();
        directory.IsEmpty().Should().BeFalse();
        directory.GetDirectory("child").Delete();
        File.WriteAllText(directory.GetFile("a.txt").FullName, "a");
        directory.IsEmpty().Should().BeFalse();
    }

    [Theory]
    [InlineData(".", true)]
    [InlineData("a.txt", true)]
    [InlineData("sub/a.txt", true)]
    [InlineData("..foo", true)]
    [InlineData("sub/../a.txt", true)]
    [InlineData("..", false)]
    [InlineData("../a.txt", false)]
    [InlineData("sub/../../a.txt", false)]
    [InlineData("../root-sibling/a.txt", false)]
    public void IsWithin_ComparesNormalizedPaths(string relativePath, bool expected)
    {
        IDirectory root = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "root"));

        root.GetFile(relativePath).IsWithin(root).Should().Be(expected);
        root.GetDirectory(relativePath).IsWithin(root).Should().Be(expected);
    }

    [Fact]
    public void IsWithin_RejectsPrefixSiblingsAndOtherFileSystems()
    {
        IDirectory root = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "root"));
        IFile sibling = _fileSystem.GetFile(Path.Combine(_root.FullName, "root-other", "a.txt"));
        IFile otherFileSystemFile = new SystemFileSystem().GetFile(root.GetFile("a.txt").FullName);

        sibling.IsWithin(root).Should().BeFalse();
        otherFileSystemFile.IsWithin(root).Should().BeFalse();
    }

    [Fact]
    public void GetRelativePath_ReturnsPathFromDirectory()
    {
        IDirectory root = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "root"));

        root.GetRelativePath(root).Should().Be(".");
        root.GetRelativePath(root.GetFile(Path.Combine("sub", "a.txt"))).Should().Be(Path.Combine("sub", "a.txt"));
        root.GetRelativePath(root.Parent!.GetFile("a.txt")).Should().Be(Path.Combine("..", "a.txt"));
        ((Func<string>)(() => root.GetRelativePath(null!))).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void FindFileUpward_ReturnsNearestMatchOrNull()
    {
        IDirectory root = _fileSystem.GetDirectory(_root.FullName);
        IDirectory leaf = root.GetDirectory(Path.Combine("a", "b", "c"));
        leaf.Create();
        File.WriteAllText(root.GetFile("marker.txt").FullName, "root");
        root.GetDirectory(Path.Combine("a", ".func")).Create();
        File.WriteAllText(root.GetFile(Path.Combine("a", ".func", "config.json")).FullName, "{}");

        leaf.FindFileUpward("marker.txt")!.FullName.Should().Be(root.GetFile("marker.txt").FullName);
        leaf.FindFileUpward(Path.Combine(".func", "config.json"))!.Directory!.Parent!.Name.Should().Be("a");
        leaf.FindFileUpward($"missing-{Guid.NewGuid():N}.txt").Should().BeNull();

        File.WriteAllText(leaf.GetFile("marker.txt").FullName, "leaf");
        leaf.FindFileUpward("marker.txt")!.FullName.Should().Be(leaf.GetFile("marker.txt").FullName);
        ((Func<IFile?>)(() => leaf.FindFileUpward(root.GetFile("marker.txt").FullName))).Should().Throw<ArgumentException>();
        ((Func<IFile?>)(() => leaf.FindFileUpward(" "))).Should().Throw<ArgumentException>();
    }
}
