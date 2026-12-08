// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;

namespace Azure.Functions.Cli.IO;

internal static class ZipFileExtensions
{
    private const int UnixPermissionMask = 0xFFF;

    extension(ZipFile)
    {
        /// <summary>
        /// Extracts a ZIP file into a directory, creating the directory if needed.
        /// </summary>
        /// <remarks>
        /// Physical destinations use <see cref="ZipFile.ExtractToDirectory(Stream, string, bool)"/>; other file systems
        /// extract entry by entry with the same rules, including rejecting entries outside
        /// <paramref name="directory"/>.
        /// </remarks>
        /// <param name="file">The ZIP file to read.</param>
        /// <param name="directory">The extraction directory.</param>
        /// <param name="overwriteFiles">Whether to replace existing files.</param>
        /// <exception cref="IOException">
        /// An entry would extract outside <paramref name="directory"/>, or a file exists and
        /// <paramref name="overwriteFiles"/> is <see langword="false"/>.
        /// </exception>
        /// <exception cref="InvalidDataException">The file is not a valid ZIP archive.</exception>
        internal static void ExtractToDirectory(IFile file, IDirectory directory, bool overwriteFiles = false)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(directory);

            using Stream input = file.OpenRead();
            directory.Create();
            if (ArchiveExtraction.IsPhysical(directory))
            {
                ZipFile.ExtractToDirectory(input, directory.FullName, overwriteFiles);
                return;
            }

            using ZipArchive archive = new(input, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                ExtractEntry(entry, directory, overwriteFiles);
            }
        }
    }

    private static void ExtractEntry(ZipArchiveEntry entry, IDirectory root, bool overwrite)
    {
        if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
        {
            ArchiveExtraction.GetDirectory(root, entry.FullName).Create();
            return;
        }

        IFile file = ArchiveExtraction.GetFile(root, entry.FullName);
        using (Stream contents = entry.Open())
        {
            ArchiveExtraction.WriteFile(file, contents, overwrite);
        }

        ArchiveExtraction.SetUnixFileMode(file, (UnixFileMode)((entry.ExternalAttributes >> 16) & UnixPermissionMask));
    }
}
