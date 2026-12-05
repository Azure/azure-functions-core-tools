// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    /// Gets the file at <paramref name="relativePath"/> under this directory. The file does not need to exist.
    /// </summary>
    /// <param name="relativePath">A path relative to this directory.</param>
    /// <returns>The file at the combined path.</returns>
    /// <exception cref="ArgumentException"><paramref name="relativePath"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public IFile GetFile(string relativePath);

    /// <summary>
    /// Gets the directory at <paramref name="relativePath"/> under this directory. The directory does not need to exist.
    /// </summary>
    /// <param name="relativePath">A path relative to this directory.</param>
    /// <returns>The directory at the combined path.</returns>
    /// <exception cref="ArgumentException"><paramref name="relativePath"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public IDirectory GetDirectory(string relativePath);

    /// <summary>
    /// Creates the directory and any missing parents. Does nothing if it already exists.
    /// </summary>
    public void Create();

    /// <summary>
    /// Follows the chain of symbolic links from this directory to the final target.
    /// </summary>
    /// <returns>The final target directory, or <see langword="null"/> if this directory is not a link.</returns>
    /// <exception cref="IOException">The link chain could not be resolved.</exception>
    public IDirectory? ResolveFinalLinkTarget();

    /// <summary>
    /// Deletes the directory. Does nothing if it does not exist.
    /// </summary>
    /// <param name="recursive">Whether to delete the directory's contents; when <see langword="false"/>, the directory must be empty.</param>
    /// <exception cref="IOException"><paramref name="recursive"/> is <see langword="false"/> and the directory is not empty.</exception>
    public void Delete(bool recursive = false);

    /// <summary>
    /// Enumerates the files in the directory.
    /// </summary>
    /// <param name="searchPattern">A wildcard pattern to match file names against.</param>
    /// <param name="searchOption">Whether to include subdirectories.</param>
    /// <returns>The matching files.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public IEnumerable<IFile> EnumerateFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly);

    /// <summary>
    /// Enumerates the subdirectories of the directory.
    /// </summary>
    /// <param name="searchPattern">A wildcard pattern to match directory names against.</param>
    /// <param name="searchOption">Whether to include nested subdirectories.</param>
    /// <returns>The matching directories.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public IEnumerable<IDirectory> EnumerateDirectories(
        string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly);
}
