// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.IO;

/// <summary>
/// A directory in an <see cref="IFileSystem"/>.
/// </summary>
public interface IDirectory : IFileSystemEntry
{
    /// <summary>
    /// Gets the parent directory, or <see langword="null"/> for a root path.
    /// </summary>
    public IDirectory? Parent { get; }

    /// <summary>
    /// Gets the file at <paramref name="relativePath"/> resolved from this directory. The file does not need to exist.
    /// Parent segments can resolve outside this directory, and rooted paths are resolved independently of it.
    /// </summary>
    /// <param name="relativePath">A path to combine with this directory.</param>
    /// <returns>The file at the resolved path.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="relativePath"/> is <see langword="null"/>, empty, or whitespace.
    /// </exception>
    public IFile GetFile(string relativePath);

    /// <summary>
    /// Gets the directory at <paramref name="relativePath"/> resolved from this directory.
    /// The directory does not need to exist.
    /// Parent segments can resolve outside this directory, and rooted paths are resolved independently of it.
    /// </summary>
    /// <param name="relativePath">A path to combine with this directory.</param>
    /// <returns>The directory at the resolved path.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="relativePath"/> is <see langword="null"/>, empty, or whitespace.
    /// </exception>
    public IDirectory GetDirectory(string relativePath);

    /// <summary>
    /// Creates the directory and any missing parents. Does nothing if it already exists.
    /// </summary>
    public void Create();

    /// <summary>
    /// Creates the directory with <paramref name="unixCreateMode"/>, and any missing parents with the default mode.
    /// Does nothing if it already exists.
    /// </summary>
    /// <remarks>
    /// The mode is applied at creation, so the directory is never visible with broader permissions.
    /// An existing directory keeps its current mode.
    /// </remarks>
    /// <param name="unixCreateMode">The directory's permissions, filtered by the process umask.</param>
    [UnsupportedOSPlatform("windows")]
    public void Create(UnixFileMode unixCreateMode);

    /// <summary>
    /// Follows the chain of symbolic links from this directory to the final target.
    /// </summary>
    /// <returns>The final target directory, or <see langword="null"/> if this directory is not a link.</returns>
    /// <exception cref="IOException">The link chain could not be resolved.</exception>
    public IDirectory? ResolveFinalLinkTarget();

    /// <summary>
    /// Atomically moves the directory and its contents to <paramref name="destinationPath"/>.
    /// This instance keeps its original path.
    /// </summary>
    /// <remarks>
    /// The move is a single rename, so it requires the destination to be on the same volume and its parent to exist.
    /// </remarks>
    /// <param name="destinationPath">The new path of the directory.</param>
    /// <returns>The directory at <paramref name="destinationPath"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="destinationPath"/> is <see langword="null"/>, empty, or whitespace.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The directory or the destination's parent does not exist.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination already exists, is this directory or inside it, or is on a different volume.
    /// </exception>
    public IDirectory MoveTo(string destinationPath);

    /// <summary>
    /// Deletes the directory. Does nothing if it does not exist.
    /// </summary>
    /// <param name="recursive">
    /// Whether to delete the directory's contents; when <see langword="false"/>, the directory must be empty.
    /// </param>
    /// <exception cref="IOException">
    /// <paramref name="recursive"/> is <see langword="false"/> and the directory is not empty.
    /// </exception>
    public void Delete(bool recursive = false);

    /// <summary>
    /// Enumerates the files in the directory.
    /// </summary>
    /// <remarks>
    /// Uses .NET search patterns, with platform-dependent case sensitivity. Unlike glob patterns,
    /// <c>**</c> does not enable recursive matching.
    /// </remarks>
    /// <param name="searchPattern">A search pattern using <c>*</c> and <c>?</c> to match file names.</param>
    /// <param name="searchOption">Whether to include subdirectories.</param>
    /// <returns>The matching files.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public IEnumerable<IFile> EnumerateFiles(
        string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly);

    /// <summary>
    /// Enumerates the subdirectories of the directory.
    /// </summary>
    /// <remarks>
    /// Uses .NET search patterns, with platform-dependent case sensitivity. Unlike glob patterns,
    /// <c>**</c> does not enable recursive matching.
    /// </remarks>
    /// <param name="searchPattern">A search pattern using <c>*</c> and <c>?</c> to match directory names.</param>
    /// <param name="searchOption">Whether to include nested subdirectories.</param>
    /// <returns>The matching directories.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public IEnumerable<IDirectory> EnumerateDirectories(
        string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly);
}
