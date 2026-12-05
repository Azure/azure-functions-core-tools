// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Azure.Functions.Cli.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class ArchiveExtensionsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-archive-extensions-");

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

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(AllArchives))]
    public void ExtractToDirectory_ExtractsEntriesAndCreatesDestination(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("empty/", null), ("nested/content.txt", "archive contents"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_root.FullName, "output"));

        Extract(kind, archive, directory);

        directory.GetDirectory("empty").Exists.Should().BeTrue();
        File.ReadAllText(directory.GetFile("nested/content.txt").FullName).Should().Be("archive contents");
    }

    [Theory]
    [MemberData(nameof(AllArchives))]
    public void ExtractToDirectory_OverwriteIsOptIn(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("nested/content.txt", "archive contents"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_root.FullName, "output"));
        IFile existing = directory.GetFile("nested/content.txt").EnsureDirectory();
        File.WriteAllText(existing.FullName, "original");

        ((Action)(() => Extract(kind, archive, directory))).Should().Throw<IOException>();
        File.ReadAllText(existing.FullName).Should().Be("original");

        Extract(kind, archive, directory, overwriteFiles: true);

        File.ReadAllText(existing.FullName).Should().Be("archive contents");
    }

    [Theory]
    [MemberData(nameof(AllArchives))]
    public void ExtractToDirectory_EntryOutsideDestination_Throws(ArchiveKind kind, bool physical)
    {
        IFileSystem fileSystem = CreateFileSystem(physical);
        IFile archive = WriteArchive(fileSystem, kind, ("../escaped.txt", "escaped"));
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_root.FullName, "output"));

        ((Action)(() => Extract(kind, archive, directory))).Should().Throw<IOException>();

        File.Exists(Path.Combine(_root.FullName, "escaped.txt")).Should().BeFalse();
    }

    [Theory]
    [InlineData(ArchiveKind.Tar)]
    [InlineData(ArchiveKind.TarGz)]
    public void ExtractToDirectory_NonPhysicalTar_CopiesLinkTargets(ArchiveKind kind)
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
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_root.FullName, "output"));

        TarFile.ExtractToDirectory(archive, directory);

        File.ReadAllText(directory.GetFile("data/hard.txt").FullName).Should().Be("linked contents");
        File.ReadAllText(directory.GetFile("links/forward.txt").FullName).Should().Be("linked contents");
        File.ReadAllText(directory.GetFile("links/chained.txt").FullName).Should().Be("linked contents");
        File.ReadAllText(directory.GetFile("links/data/file.txt").FullName).Should().Be("linked contents");
        File.GetAttributes(directory.GetFile("links/forward.txt").FullName).Should().NotHaveFlag(FileAttributes.ReparsePoint);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("missing.txt")]
    [InlineData("loop.txt")]
    public void ExtractToDirectory_NonPhysicalTar_InvalidSymbolicLinkTarget_Throws(string target)
    {
        IFileSystem fileSystem = CreateFileSystem(physical: false);
        File.WriteAllText(Path.Combine(_root.FullName, "outside.txt"), "outside");
        IFile archive = WriteTar(
            fileSystem,
            ArchiveKind.Tar,
            new PaxTarEntry(TarEntryType.SymbolicLink, "link.txt") { LinkName = target },
            new PaxTarEntry(TarEntryType.SymbolicLink, "loop.txt") { LinkName = "link.txt" });
        IDirectory directory = fileSystem.GetDirectory(Path.Combine(_root.FullName, "output"));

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

        ((Action)(() => Extract(kind, null!, directory))).Should().Throw<ArgumentNullException>().WithParameterName("file");
        ((Action)(() => Extract(kind, file, null!))).Should().Throw<ArgumentNullException>().WithParameterName("directory");

        file.DidNotReceiveWithAnyArgs().Open(default!);
        directory.DidNotReceive().Create();
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.Tar)]
    public void ExtractToDirectory_SourceFailureDoesNotCreateDestination(ArchiveKind kind)
    {
        IFile file = Substitute.For<IFile>();
        file.Open(Arg.Any<FileStreamOptions>()).Returns<Stream>(_ => throw new FileNotFoundException("Archive is missing."));
        IDirectory directory = Substitute.For<IDirectory>();

        ((Action)(() => Extract(kind, file, directory))).Should().Throw<FileNotFoundException>();

        directory.DidNotReceive().Create();
    }

    private static IFileSystem CreateFileSystem(bool physical) => physical ? new SystemFileSystem() : new ForwardingFileSystem();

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

    private IFile WriteArchive(IFileSystem fileSystem, ArchiveKind kind, params (string Name, string? Contents)[] entries)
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

        IFile file = fileSystem.GetFile(Path.Combine(_root.FullName, "archive.zip"));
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
        IFile file = fileSystem.GetFile(Path.Combine(_root.FullName, kind == ArchiveKind.TarGz ? "archive.tar.gz" : "archive.tar"));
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
