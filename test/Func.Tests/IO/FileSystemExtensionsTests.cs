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
        typeof(TemporaryDirectoryExtensions).IsNotPublic.Should().BeTrue();
        typeof(FileSystemExtensions).GetMethod("GetTempDirectory").Should().BeNull();
        typeof(FileSystemExtensions).GetMethod("CreateTempDirectory").Should().BeNull();
        typeof(FileSystemExtensions).GetMethod("CreateTempSubDirectory").Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\0")]
    public void FileExists_InvalidPath_ReturnsFalse(string? path) =>
        _fileSystem.FileExists(path).Should().BeFalse();

    [Fact]
    public void FileExists_ValidPath_ReflectsFileExistence()
    {
        string path = Path.Combine(_root.FullName, "a.txt");

        _fileSystem.FileExists(path).Should().BeFalse();
        File.WriteAllText(path, "content");
        _fileSystem.FileExists(path).Should().BeTrue();
    }

    [Fact]
    public void FileExists_NullFileSystem_Throws()
    {
        IFileSystem fileSystem = null!;

        ((Func<bool>)(() => fileSystem.FileExists("a.txt"))).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("dir\0name")]
    public void DirectoryExists_InvalidPath_ReturnsFalse(string? path) =>
        _fileSystem.DirectoryExists(path).Should().BeFalse();

    [Fact]
    public void DirectoryExists_ValidPath_ReflectsDirectoryExistence()
    {
        string path = Path.Combine(_root.FullName, "directory");
        string filePath = Path.Combine(_root.FullName, "file.txt");
        File.WriteAllText(filePath, "content");

        _fileSystem.DirectoryExists(path).Should().BeFalse();
        _fileSystem.DirectoryExists(filePath).Should().BeFalse();
        Directory.CreateDirectory(path);
        _fileSystem.DirectoryExists(path).Should().BeTrue();
    }

    [Fact]
    public void DirectoryExists_NullFileSystem_Throws()
    {
        IFileSystem fileSystem = null!;

        ((Func<bool>)(() => fileSystem.DirectoryExists(null))).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void DirectoryExists_UsesProvidedFileSystem()
    {
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        IDirectory directory = Substitute.For<IDirectory>();
        fileSystem.GetDirectory("candidate").Returns(directory);
        directory.Exists.Returns(true);

        bool exists = fileSystem.DirectoryExists("candidate");

        exists.Should().BeTrue();
        fileSystem.Received(1).GetDirectory("candidate");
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
    public void OpenReadAndOpenWrite_ForwardStandardOptions(
        bool read, FileMode expectedMode, FileAccess expectedAccess, FileShare expectedShare)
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
        ((Action)(() => file.Open(FileMode.Open, FileAccess.Read, FileShare.Read)))
            .Should().Throw<ArgumentNullException>();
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
        IFile missingFile = _fileSystem.GetFile(Path.Combine(_root.FullName, "missing.txt"));
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => missingFile.GetHashAsync(TestContext.Current.CancellationToken));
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
        ((Func<IFile?>)(() => leaf.FindFileUpward(root.GetFile("marker.txt").FullName)))
            .Should().Throw<ArgumentException>();
        ((Func<IFile?>)(() => leaf.FindFileUpward(" "))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Glob_ReturnsFilesMatchingIncludesAndNotExcludes()
    {
        IDirectory root = _fileSystem.GetDirectory(_root.FullName);
        root.GetDirectory(Path.Combine("src", "bin")).Create();
        File.WriteAllText(root.GetFile("host.json").FullName, "{}");
        File.WriteAllText(root.GetFile("readme.md").FullName, "x");
        File.WriteAllText(root.GetFile(Path.Combine("src", "app.json")).FullName, "{}");
        File.WriteAllText(root.GetFile(Path.Combine("src", "bin", "out.json")).FullName, "{}");

        root.Glob("*.json").Select(f => f.FullName).Should().Equal(root.GetFile("host.json").FullName);
        root.Glob(["**/*.json"], ["**/bin/**"]).Select(root.GetRelativePath).Should()
            .BeEquivalentTo("host.json", Path.Combine("src", "app.json"));
        root.Glob("**/*.json").Should().OnlyContain(f => ReferenceEquals(f.FileSystem, _fileSystem));
        ((Func<IEnumerable<IFile>>)(() => root.Glob(" "))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Glob_TopLevelPattern_DoesNotEnumerateDescendants()
    {
        IDirectory root = Substitute.For<IDirectory>();
        IDirectory child = Substitute.For<IDirectory>();
        IFile file = Substitute.For<IFile>();
        root.FullName.Returns(_root.FullName);
        root.Name.Returns(_root.Name);
        child.Name.Returns("child");
        file.Name.Returns("host.json");
        file.FullName.Returns(Path.Combine(_root.FullName, "host.json"));
        root.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Returns([file]);
        root.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Returns([child]);
        root.GetFile("host.json").Returns(file);

        IEnumerable<IFile> matches = root.Glob("*.json");

        matches.Should().Equal(file);
        root.Received(1).EnumerateFiles("*", SearchOption.TopDirectoryOnly);
        root.Received(1).EnumerateDirectories("*", SearchOption.TopDirectoryOnly);
        root.DidNotReceive().EnumerateFiles("*", SearchOption.AllDirectories);
        child.DidNotReceiveWithAnyArgs().EnumerateFiles(default!, default);
        child.DidNotReceiveWithAnyArgs().EnumerateDirectories(default!, default);
    }

    [Fact]
    public void Glob_RecursivePattern_SkipsUnrelatedAndExcludedDirectories()
    {
        IDirectory root = Substitute.For<IDirectory>();
        IDirectory source = Substitute.For<IDirectory>();
        IDirectory nested = Substitute.For<IDirectory>();
        IDirectory excluded = Substitute.For<IDirectory>();
        IDirectory unrelated = Substitute.For<IDirectory>();
        IFile directFile = Substitute.For<IFile>();
        IFile nestedFile = Substitute.For<IFile>();
        root.FullName.Returns(_root.FullName);
        root.Name.Returns(_root.Name);
        source.Name.Returns("src");
        source.Parent.Returns(root);
        nested.Name.Returns("nested");
        nested.Parent.Returns(source);
        excluded.Name.Returns("bin");
        excluded.Parent.Returns(source);
        unrelated.Name.Returns("other");
        unrelated.Parent.Returns(root);
        directFile.Name.Returns("app.json");
        nestedFile.Name.Returns("nested.json");
        root.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Returns([source, unrelated]);
        source.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Returns([directFile]);
        source.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Returns([nested, excluded]);
        nested.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Returns([nestedFile]);
        root.GetFile("src/app.json").Returns(directFile);
        root.GetFile("src/nested/nested.json").Returns(nestedFile);

        IEnumerable<IFile> matches = root.Glob(["src/**/*.json"], ["**/bin/**"]);

        matches.Select(f => f.Name).Should().BeEquivalentTo("app.json", "nested.json");
        source.Received(1).EnumerateFiles("*", SearchOption.TopDirectoryOnly);
        nested.Received(1).EnumerateFiles("*", SearchOption.TopDirectoryOnly);
        root.DidNotReceive().EnumerateFiles("*", SearchOption.AllDirectories);
        unrelated.DidNotReceiveWithAnyArgs().EnumerateFiles(default!, default);
        unrelated.DidNotReceiveWithAnyArgs().EnumerateDirectories(default!, default);
        excluded.DidNotReceiveWithAnyArgs().EnumerateFiles(default!, default);
        excluded.DidNotReceiveWithAnyArgs().EnumerateDirectories(default!, default);
    }

    [Fact]
    public void Glob_RecursivePatterns_MatchNestedSegmentsWithMultipleIncludesAndExcludes()
    {
        IDirectory root = _fileSystem.GetDirectory(_root.FullName);
        IDirectory templates = root.GetDirectory(Path.Combine("src", "templates", "worker"));
        IDirectory excluded = root.GetDirectory(Path.Combine("src", "bin", "templates", "worker"));
        IDirectory docs = root.GetDirectory("docs");
        templates.Create();
        excluded.Create();
        docs.Create();
        IFile function = templates.GetFile("function.json");
        IFile excludedFunction = excluded.GetFile("function.json");
        IFile readme = docs.GetFile("readme.md");
        File.WriteAllText(function.FullName, "{}");
        File.WriteAllText(excludedFunction.FullName, "{}");
        File.WriteAllText(readme.FullName, "x");

        IEnumerable<IFile> matches = root.Glob(["**/templates/worker/*.json", "docs/*.md"], ["**/bin/**"]);

        matches.Select(f => f.FullName).Should().BeEquivalentTo(function.FullName, readme.FullName);
    }

    [Fact]
    public void Glob_ParentPatterns_MatchFilesOutsideTheRoot()
    {
        IDirectory parent = _fileSystem.GetDirectory(_root.FullName);
        IDirectory root = parent.GetDirectory("scope");
        IDirectory sibling = parent.GetDirectory("sibling");
        root.Create();
        sibling.Create();
        IFile inside = root.GetFile("inside.json");
        IFile outside = sibling.GetFile("outside.json");
        File.WriteAllText(inside.FullName, "{}");
        File.WriteAllText(outside.FullName, "{}");

        root.Glob("../scope/*.json").Select(f => f.FullName).Should().Equal(inside.FullName);
        root.Glob($"../../{_root.Name}/scope/*.json").Select(f => f.FullName).Should().Equal(inside.FullName);
        root.Glob("../sibling/*.json").Select(f => f.FullName).Should().Equal(outside.FullName);
        root.Glob("../**/*.json").Select(f => f.FullName).Should().BeEquivalentTo(inside.FullName, outside.FullName);
    }

    [Theory]
    [InlineData("../*.json")]
    [InlineData("../../*.json")]
    [InlineData("../../**/*.json")]
    public void Glob_ParentPatternsAtFileSystemRoot_MatchFilesInRoot(string pattern)
    {
        IDirectory root = Substitute.For<IDirectory>();
        IFile file = Substitute.For<IFile>();
        root.FullName.Returns(Path.GetPathRoot(_root.FullName)!);
        root.Name.Returns(new DirectoryInfo(root.FullName).Name);
        root.Parent.Returns((IDirectory?)null);
        file.Name.Returns("inside.json");
        root.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Returns([file]);
        root.GetFile(Arg.Any<string>()).Returns(file);

        IEnumerable<IFile> matches = root.Glob(pattern);

        matches.Should().Equal(file);
    }

    [Fact]
    public void Glob_MatchesPathAndFileNamesCaseInsensitively()
    {
        IDirectory root = _fileSystem.GetDirectory(_root.FullName);
        IDirectory source = root.GetDirectory("SRC");
        source.Create();
        IFile file = source.GetFile("app.JSON");
        File.WriteAllText(file.FullName, "{}");

        root.Glob("src/*.json").Select(f => f.FullName).Should().Equal(file.FullName);
    }

    [Fact]
    public void Glob_MissingDirectory_Throws()
    {
        IDirectory missing = _fileSystem.GetDirectory(Path.Combine(_root.FullName, "missing"));

        ((Action)(() => missing.Glob("*.json").Count())).Should().Throw<DirectoryNotFoundException>();
    }
}
