// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.IO;

/// <summary>
/// A file in an <see cref="IFileSystem"/>.
/// </summary>
public interface IFile : IFileSystemEntry
{
    /// <summary>
    /// Gets the size of the file, in bytes.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    public long Length { get; }

    /// <summary>
    /// Gets the directory containing the file, or <see langword="null"/> for a root path.
    /// </summary>
    public IDirectory? Directory { get; }

    /// <summary>
    /// Creates the file, or truncates it when <paramref name="overwrite"/> is <see langword="true"/>,
    /// and opens it for reading and writing without sharing.
    /// </summary>
    /// <param name="overwrite">Whether to replace an existing file.</param>
    /// <returns>A readable, writable stream.</returns>
    /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
    /// <exception cref="IOException">
    /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
    /// </exception>
    public Stream Create(bool overwrite = true);

    /// <summary>
    /// Opens the file with the specified stream options.
    /// </summary>
    /// <param name="options">The mode, access, sharing, buffering, and other options for the stream.</param>
    /// <returns>A stream over the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">
    /// The options require an existing file and the file does not exist.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
    /// <exception cref="IOException">The options require a new file and the file exists.</exception>
    /// <exception cref="ArgumentException">The options specify incompatible mode and access values.</exception>
    public Stream Open(FileStreamOptions options);

    /// <summary>
    /// Reads the whole file as text.
    /// </summary>
    /// <param name="cancellationToken">A token to observe while reading.</param>
    /// <returns>The file contents.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
    public Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically writes <paramref name="contents"/> to the file, replacing an existing file only when
    /// <paramref name="overwrite"/> is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// Readers see either the previous or the new content, never a partial write. The file is replaced rather than
    /// updated in place, so links to the original file are broken and the replacement gets the directory's
    /// default file permissions.
    /// </remarks>
    /// <param name="contents">The text to write.</param>
    /// <param name="overwrite">Whether to replace an existing file.</param>
    /// <param name="cancellationToken">A token to observe while writing.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
    /// <exception cref="IOException">
    /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
    /// </exception>
    public Task WriteAllTextAsync(string contents, bool overwrite, CancellationToken cancellationToken);

    /// <summary>
    /// Copies the file to <paramref name="destinationPath"/>.
    /// </summary>
    /// <param name="destinationPath">The path to copy to.</param>
    /// <param name="overwrite">Whether to replace an existing file at <paramref name="destinationPath"/>.</param>
    /// <returns>The copied file.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">
    /// The destination exists and <paramref name="overwrite"/> is <see langword="false"/>.
    /// </exception>
    public IFile CopyTo(string destinationPath, bool overwrite = false);

    /// <summary>
    /// Moves the file to <paramref name="destinationPath"/>. This instance keeps its original path.
    /// </summary>
    /// <param name="destinationPath">The path to move to.</param>
    /// <param name="overwrite">Whether to replace an existing file at <paramref name="destinationPath"/>.</param>
    /// <returns>The file at its new path.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">
    /// The destination exists and <paramref name="overwrite"/> is <see langword="false"/>.
    /// </exception>
    public IFile MoveTo(string destinationPath, bool overwrite = false);

    /// <summary>
    /// Follows the chain of symbolic links from this file to the final target.
    /// </summary>
    /// <returns>The final target file, or <see langword="null"/> if this file is not a link.</returns>
    /// <exception cref="IOException">The link chain could not be resolved.</exception>
    public IFile? ResolveFinalLinkTarget();

    /// <summary>
    /// Deletes the file. Does nothing if it does not exist.
    /// </summary>
    public void Delete();
}
