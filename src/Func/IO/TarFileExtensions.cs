// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Formats.Tar;
using System.IO.Compression;

namespace Azure.Functions.Cli.IO;

internal static class TarFileExtensions
{
    extension(TarFile)
    {
        /// <summary>
        /// Extracts a TAR file, optionally gzip-compressed, into a directory, creating the directory if needed.
        /// </summary>
        /// <remarks>
        /// Physical destinations use <see cref="TarFile.ExtractToDirectory(Stream, string, bool)"/>, which preserves
        /// links. Other file systems extract entry by entry and copy link targets instead of creating links.
        /// </remarks>
        /// <param name="file">The TAR or tar.gz file to read.</param>
        /// <param name="directory">The extraction directory.</param>
        /// <param name="overwriteFiles">Whether to replace existing files.</param>
        /// <exception cref="IOException">
        /// An entry or link target would extract outside <paramref name="directory"/>, a link target is missing, or
        /// a file exists and <paramref name="overwriteFiles"/> is <see langword="false"/>.
        /// </exception>
        /// <exception cref="InvalidDataException">The file is not a valid TAR or gzip archive.</exception>
        /// <exception cref="NotSupportedException">
        /// The archive contains device or FIFO entries and the destination is not physical.
        /// </exception>
        internal static void ExtractToDirectory(IFile file, IDirectory directory, bool overwriteFiles = false)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(directory);

            using Stream input = file.OpenRead();
            using Stream archive = IsGZip(file, input) ? new GZipStream(input, CompressionMode.Decompress) : input;
            directory.Create();
            if (ArchiveExtraction.IsPhysical(directory))
            {
                TarFile.ExtractToDirectory(archive, directory.FullName, overwriteFiles);
                return;
            }

            ExtractEntries(archive, directory, overwriteFiles);
        }
    }

    private static bool IsGZip(IFile file, Stream input)
    {
        if (!input.CanSeek)
        {
            return file.Name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
                || file.Name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
        }

        long start = input.Position;
        Span<byte> header = stackalloc byte[2];
        int read = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        input.Position = start;
        return read == header.Length && header[0] == 0x1F && header[1] == 0x8B;
    }

    private static void ExtractEntries(Stream archive, IDirectory root, bool overwrite)
    {
        List<(IDirectory Directory, UnixFileMode Mode)> directoryModes = [];
        List<SymbolicLink> links = [];
        using TarReader reader = new(archive);
        while (reader.GetNextEntry() is TarEntry entry)
        {
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    IDirectory directory = ArchiveExtraction.GetDirectory(root, entry.Name);
                    directory.Create();
                    directoryModes.Add((directory, entry.Mode));
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    IFile file = ArchiveExtraction.GetFile(root, entry.Name);
                    ArchiveExtraction.WriteFile(file, entry.DataStream ?? Stream.Null, overwrite);
                    ArchiveExtraction.SetUnixFileMode(file, entry.Mode);
                    break;
                case TarEntryType.HardLink:
                    // Hard link targets are archive-relative and always precede the link.
                    IFile link = ArchiveExtraction.GetFile(root, entry.Name);
                    link.EnsureDirectory();
                    ArchiveExtraction.GetFile(root, entry.LinkName).CopyTo(link.FullName, overwrite);
                    break;
                case TarEntryType.SymbolicLink:
                    links.Add(new(entry.Name, entry.LinkName));
                    break;
                case TarEntryType.GlobalExtendedAttributes:
                    break;
                default:
                    throw new NotSupportedException(
                        $"TAR entry '{entry.Name}' has unsupported type '{entry.EntryType}'.");
            }
        }

        CopySymbolicLinkTargets(root, links, overwrite);

        // Applied last so read-only directories don't block extracting their contents.
        foreach ((IDirectory directory, UnixFileMode mode) in directoryModes)
        {
            ArchiveExtraction.SetUnixFileMode(directory, mode);
        }
    }

    // Symbolic links can point at entries later in the archive, or at other links, so copy them once their
    // targets are complete. A pass without progress means a missing target or a cycle.
    private static void CopySymbolicLinkTargets(IDirectory root, List<SymbolicLink> links, bool overwrite)
    {
        List<SymbolicLink> pending = links;
        while (pending.Count > 0)
        {
            List<SymbolicLink> remaining = [.. pending.Where(link => !TryCopyTarget(root, link, pending, overwrite))];
            if (remaining.Count == pending.Count)
            {
                SymbolicLink link = remaining[0];
                throw new IOException(
                    $"Symbolic link '{link.Name}' target '{link.Target}' does not exist or forms a cycle.");
            }

            pending = remaining;
        }
    }

    private static bool TryCopyTarget(IDirectory root, SymbolicLink link, List<SymbolicLink> pending, bool overwrite)
    {
        IFile linkFile = ArchiveExtraction.GetFile(root, link.Name);

        // Symbolic link targets are relative to the link's directory.
        string targetName = Path.Combine(root.GetRelativePath(linkFile.Directory!), link.Target);
        IFile targetFile = ArchiveExtraction.GetFile(root, targetName);
        IDirectory targetDirectory = ArchiveExtraction.GetDirectory(root, targetName);
        if (pending.Any(other => !ReferenceEquals(other, link) && root.GetFile(other.Name).IsWithin(targetDirectory)))
        {
            return false;
        }

        if (targetFile.Exists)
        {
            linkFile.EnsureDirectory();
            targetFile.CopyTo(linkFile.FullName, overwrite);
            return true;
        }

        if (targetDirectory.Exists)
        {
            targetDirectory.CopyTo(linkFile.FullName, overwrite);
            return true;
        }

        return false;
    }

    private sealed record SymbolicLink(string Name, string Target);
}
