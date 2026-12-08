// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class ArchiveExtensionsTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), $"func-archive-extensions-{Guid.NewGuid():N}");
    private IDirectory? _physicalRoot;

    public enum ArchiveKind
    {
        Zip,
        Tar,
        TarGz,
    }

    public static TheoryData<ArchiveKind, bool> AllArchives { get; } = new()
    {
        { ArchiveKind.Zip, true },
        { ArchiveKind.Zip, false },
        { ArchiveKind.Tar, true },
        { ArchiveKind.Tar, false },
        { ArchiveKind.TarGz, true },
        { ArchiveKind.TarGz, false },
    };

    public void Dispose() => _physicalRoot?.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(AllArchives))]
    public async Task ExtractToDirectory_ExtractsEntriesAndCreatesDestination(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("empty/", null), ("nested/content.txt", "archive contents"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_rootPath, "output"));

        Extract(kind, archive, directory);

        directory.GetDirectory("empty").Exists.Should().BeTrue();
        (await directory.GetFile("nested/content.txt")
            .ReadAllTextAsync(TestContext.Current.CancellationToken))
            .Should().Be("archive contents");
    }

    [Theory]
    [MemberData(nameof(AllArchives))]
    public async Task ExtractToDirectory_OverwriteIsOptIn(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("nested/content.txt", "archive contents"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_rootPath, "output"));
        IFile existing = directory.GetFile("nested/content.txt").EnsureDirectory();
        await existing.WriteAllTextAsync("original", TestContext.Current.CancellationToken);

        ((Action)(() => Extract(kind, archive, directory))).Should().Throw<IOException>();
        (await existing.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("original");

        Extract(kind, archive, directory, overwriteFiles: true);

        (await existing.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("archive contents");
    }

    [Theory]
    [MemberData(nameof(AllArchives))]
    public void ExtractToDirectory_EntryOutsideDestination_Throws(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("../escaped.txt", "escaped"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_rootPath, "output"));

        ((Action)(() => Extract(kind, archive, directory))).Should().Throw<IOException>();

        fileSystem.GetFile(Path.Combine(_rootPath, "escaped.txt")).Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData(ArchiveKind.Tar)]
    [InlineData(ArchiveKind.TarGz)]
    public async Task ExtractToDirectory_NonPhysicalTar_CopiesLinkTargets(ArchiveKind kind)
    {
        IFileSystem fileSystem = CreateFileSystem(physical: false);
        IFile archive = WriteTar(
            fileSystem,
            kind,
            new PaxTarEntry(TarEntryType.SymbolicLink, "links/forward.txt") { LinkName = "../data/file.txt" },
            new PaxTarEntry(TarEntryType.SymbolicLink, "links/chained.txt") { LinkName = "forward.txt" },
            new PaxTarEntry(TarEntryType.SymbolicLink, "links/data") { LinkName = "../data" },
            CreateFileEntry("data/file.txt", "linked contents"),
            new PaxTarEntry(TarEntryType.HardLink, "data/hard.txt") { LinkName = "data/file.txt" });
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_rootPath, "output"));

        TarFile.ExtractToDirectory(archive, directory);

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (await directory.GetFile("data/hard.txt").ReadAllTextAsync(cancellationToken)).Should().Be("linked contents");
        (await directory.GetFile("links/forward.txt").ReadAllTextAsync(cancellationToken))
            .Should().Be("linked contents");
        (await directory.GetFile("links/chained.txt").ReadAllTextAsync(cancellationToken))
            .Should().Be("linked contents");
        (await directory.GetFile("links/data/file.txt").ReadAllTextAsync(cancellationToken))
            .Should().Be("linked contents");
        directory.GetFile("links/forward.txt").Attributes.Should().NotHaveFlag(FileAttributes.ReparsePoint);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("missing.txt")]
    [InlineData("loop.txt")]
    public async Task ExtractToDirectory_NonPhysicalTar_InvalidSymbolicLinkTarget_Throws(string target)
    {
        IFileSystem fileSystem = CreateFileSystem(physical: false);
        await fileSystem.GetFile(Path.Combine(_rootPath, "outside.txt"))
            .WriteAllTextAsync("outside", TestContext.Current.CancellationToken);
        IFile archive = WriteTar(
            fileSystem,
            ArchiveKind.Tar,
            new PaxTarEntry(TarEntryType.SymbolicLink, "link.txt") { LinkName = target },
            new PaxTarEntry(TarEntryType.SymbolicLink, "loop.txt") { LinkName = "link.txt" });
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_rootPath, "output"));

        ((Action)(() => TarFile.ExtractToDirectory(archive, directory))).Should().Throw<IOException>();

        directory.GetFile("link.txt").Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.Tar)]
    public void ExtractToDirectory_InvalidArgumentsDoNotAccessFileSystem(ArchiveKind kind)
    {
        IFile file = Substitute.For<IFile>();
        IDirectory directory = Substitute.For<IDirectory>();

        ((Action)(() => Extract(kind, null!, directory)))
            .Should().Throw<ArgumentNullException>().WithParameterName("file");
        ((Action)(() => Extract(kind, file, null!)))
            .Should().Throw<ArgumentNullException>().WithParameterName("directory");

        file.DidNotReceiveWithAnyArgs().Open(default!);
        directory.DidNotReceive().Create();
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.Tar)]
    public void ExtractToDirectory_SourceFailureDoesNotCreateDestination(ArchiveKind kind)
    {
        IFile file = Substitute.For<IFile>();
        file.Open(Arg.Any<FileStreamOptions>()).Returns<Stream>(
            _ => throw new FileNotFoundException("Archive is missing."));
        IDirectory directory = Substitute.For<IDirectory>();

        ((Action)(() => Extract(kind, file, directory))).Should().Throw<FileNotFoundException>();

        directory.DidNotReceive().Create();
    }

    private IFileSystem CreateFileSystem(bool physical)
    {
        IFileSystem fileSystem = physical ? new SystemFileSystem() : new InMemoryFileSystem();
        IDirectory root = fileSystem.GetDirectory(_rootPath);
        root.Create();
        if (physical)
        {
            _physicalRoot = root;
        }

        return fileSystem;
    }

    private static void Extract(ArchiveKind kind, IFile file, IDirectory directory, bool overwriteFiles = false)
    {
        if (kind == ArchiveKind.Zip)
        {
            ZipFile.ExtractToDirectory(file, directory, overwriteFiles);
        }
        else
        {
            TarFile.ExtractToDirectory(file, directory, overwriteFiles);
        }
    }

    private static PaxTarEntry CreateFileEntry(string name, string contents) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(contents)) };

    private IFile WriteArchive(
        IFileSystem fileSystem, ArchiveKind kind, params (string Name, string? Contents)[] entries)
    {
        if (kind != ArchiveKind.Zip)
        {
            return WriteTar(
                fileSystem,
                kind,
                [.. entries.Select(entry => entry.Contents is null
                    ? new PaxTarEntry(TarEntryType.Directory, entry.Name)
                    : CreateFileEntry(entry.Name, entry.Contents))]);
        }

        IFile file = fileSystem.GetFile(Path.Combine(_rootPath, "archive.zip"));
        using Stream output = file.Create();
        using ZipArchive archive = new(output, ZipArchiveMode.Create);
        foreach ((string name, string? contents) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name);
            if (contents is not null)
            {
                using StreamWriter writer = new(entry.Open());
                writer.Write(contents);
            }
        }

        return file;
    }

    private IFile WriteTar(IFileSystem fileSystem, ArchiveKind kind, params TarEntry[] entries)
    {
        IFile file = fileSystem.GetFile(Path.Combine(
            _rootPath, kind == ArchiveKind.TarGz ? "archive.tar.gz" : "archive.tar"));
        using Stream output = file.Create();
        using Stream compressed = kind == ArchiveKind.TarGz ? new GZipStream(output, CompressionLevel.Fastest) : output;
        using TarWriter writer = new(compressed);
        foreach (TarEntry entry in entries)
        {
            writer.WriteEntry(entry);
        }

        return file;
    }
}
