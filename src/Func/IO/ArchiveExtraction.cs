// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.IO;

/// <summary>
/// Shared entry handling for extracting archives through the file system abstraction.
/// </summary>
internal static class ArchiveExtraction
{
    /// <summary>
    /// Determines whether <paramref name="directory"/> is backed by the physical file system, so the
    /// .NET archive APIs can extract into it directly.
    /// </summary>
    public static bool IsPhysical(IDirectory directory) => directory.FileSystem is SystemFileSystem;

    /// <summary>
    /// Resolves an archive entry name to a file within <paramref name="root"/>.
    /// </summary>
    /// <exception cref="IOException">The entry resolves outside <paramref name="root"/>.</exception>
    public static IFile GetFile(IDirectory root, string entryName)
    {
        IFile file = root.GetFile(entryName);
        EnsureWithin(root, file, entryName);
        return file;
    }

    /// <summary>
    /// Resolves an archive entry name to a directory within <paramref name="root"/>.
    /// </summary>
    /// <exception cref="IOException">The entry resolves outside <paramref name="root"/>.</exception>
    public static IDirectory GetDirectory(IDirectory root, string entryName)
    {
        IDirectory directory = root.GetDirectory(entryName);
        EnsureWithin(root, directory, entryName);
        return directory;
    }

    /// <summary>
    /// Writes <paramref name="contents"/> to <paramref name="file"/>, creating its parent directory.
    /// </summary>
    /// <exception cref="IOException">
    /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
    /// </exception>
    public static void WriteFile(IFile file, Stream contents, bool overwrite)
    {
        file.EnsureDirectory();
        using Stream output = file.Create(overwrite);
        contents.CopyTo(output);
    }

    /// <summary>
    /// Applies the archived Unix permissions, mirroring the .NET extractors which ignore them on Windows.
    /// </summary>
    public static void SetUnixFileMode(IFileSystemEntry entry, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows() && mode != UnixFileMode.None)
        {
            entry.UnixFileMode = mode;
        }
    }

    private static void EnsureWithin(IDirectory root, IFileSystemEntry entry, string entryName)
    {
        // The .NET extractors reject entries that escape the destination; the managed path keeps that guarantee.
        if (!entry.IsWithin(root))
        {
            throw new IOException($"Archive entry '{entryName}' would extract outside '{root.FullName}'.");
        }
    }
}
