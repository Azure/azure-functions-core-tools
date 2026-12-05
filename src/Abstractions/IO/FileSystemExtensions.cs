// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;

namespace Azure.Functions.Cli.IO;

/// <summary>
/// Extension methods for <see cref="IFile"/> and <see cref="IDirectory"/>.
/// </summary>
public static class FileSystemExtensions
{
    extension(IFile file)
    {
        /// <summary>
        /// Opens the file with the specified mode and no sharing.
        /// </summary>
        /// <param name="mode">Whether to create, open, truncate, or append to the file.</param>
        /// <returns>A writable stream for append mode, or a readable and writable stream for other modes.</returns>
        public Stream Open(FileMode mode) =>
            file.Open(mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite);

        /// <summary>
        /// Opens the file with the specified mode and access, and no sharing.
        /// </summary>
        /// <param name="mode">Whether to create, open, truncate, or append to the file.</param>
        /// <param name="access">The operations the returned stream allows.</param>
        /// <returns>A stream over the file.</returns>
        public Stream Open(FileMode mode, FileAccess access) => file.Open(mode, access, FileShare.None);

        /// <summary>
        /// Opens the file with the specified mode, access, and sharing.
        /// </summary>
        /// <param name="mode">Whether to create, open, truncate, or append to the file.</param>
        /// <param name="access">The operations the returned stream allows.</param>
        /// <param name="share">The access other handles may have while this stream is open.</param>
        /// <returns>A stream over the file.</returns>
        /// <exception cref="FileNotFoundException"><paramref name="mode"/> requires an existing file and the file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <exception cref="IOException"><paramref name="mode"/> is <see cref="FileMode.CreateNew"/> and the file exists.</exception>
        /// <exception cref="ArgumentException"><paramref name="mode"/> and <paramref name="access"/> are incompatible.</exception>
        public Stream Open(FileMode mode, FileAccess access, FileShare share)
        {
            ArgumentNullException.ThrowIfNull(file);
            return file.Open(new FileStreamOptions
            {
                Mode = mode,
                Access = access,
                Share = share,
            });
        }

        /// <summary>
        /// Opens the file for reading, allowing other readers.
        /// </summary>
        /// <returns>A readable stream.</returns>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Stream OpenRead() => file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);

        /// <summary>
        /// Opens the file for writing from the beginning without truncating it, creating it if needed.
        /// </summary>
        /// <returns>A writable stream with no sharing.</returns>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Stream OpenWrite() => file.Open(FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

        /// <summary>
        /// Opens the file for reading, or returns <see langword="null"/> if it or its directory does not exist.
        /// </summary>
        /// <returns>A readable stream, or <see langword="null"/> when the file is missing.</returns>
        public Stream? OpenReadIfExists()
        {
            ArgumentNullException.ThrowIfNull(file);

            // Catching instead of checking Exists first avoids racing a concurrent delete.
            try
            {
                return file.OpenRead();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the whole file as text, or returns <see langword="null"/> if it or its directory does not exist.
        /// </summary>
        /// <param name="cancellationToken">A token to observe while reading.</param>
        /// <returns>The file contents, or <see langword="null"/> when the file is missing.</returns>
        public async Task<string?> ReadAllTextIfExistsAsync(CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);

            // Catching instead of checking Exists first avoids racing a concurrent delete.
            try
            {
                return await file.ReadAllTextAsync(cancellationToken);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }

        /// <summary>
        /// Writes <paramref name="content"/> to the file, creating it or replacing any existing content.
        /// </summary>
        /// <remarks>
        /// The write is not atomic: a failure can leave a partially written file.
        /// </remarks>
        /// <param name="content">The stream to copy from its current position.</param>
        /// <param name="cancellationToken">A token to observe while writing.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Task WriteAsync(Stream content, CancellationToken cancellationToken) =>
            file.WriteAsync(content, overwrite: true, cancellationToken);

        /// <summary>
        /// Creates the file, or replaces it when <paramref name="overwrite"/> is <see langword="true"/>, and writes
        /// <paramref name="content"/> to it.
        /// </summary>
        /// <remarks>
        /// The write is not atomic: a failure can leave a partially written file.
        /// </remarks>
        /// <param name="content">The stream to copy from its current position.</param>
        /// <param name="overwrite">Whether to replace an existing file.</param>
        /// <param name="cancellationToken">A token to observe while writing.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <exception cref="IOException">The file exists and <paramref name="overwrite"/> is <see langword="false"/>.</exception>
        public async Task WriteAsync(Stream content, bool overwrite, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(content);
            await using Stream stream = file.Create(overwrite);
            await content.CopyToAsync(stream, cancellationToken);
        }

        /// <summary>
        /// Creates the file's containing directory and any missing parents.
        /// </summary>
        /// <returns>This file, so a write can be chained.</returns>
        public IFile EnsureDirectory()
        {
            ArgumentNullException.ThrowIfNull(file);
            file.Directory?.Create();
            return file;
        }

        /// <summary>
        /// Computes the SHA-256 hash of the file's contents.
        /// </summary>
        /// <param name="cancellationToken">A token to observe while reading.</param>
        /// <returns>The hash bytes.</returns>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Task<byte[]> GetHashAsync(CancellationToken cancellationToken) =>
            file.GetHashAsync(HashAlgorithmName.SHA256, cancellationToken);

        /// <summary>
        /// Computes the hash of the file's contents using <paramref name="algorithm"/>.
        /// </summary>
        /// <param name="algorithm">The hash algorithm to use.</param>
        /// <param name="cancellationToken">A token to observe while reading.</param>
        /// <returns>The hash bytes.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is not a supported hash algorithm.</exception>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public async Task<byte[]> GetHashAsync(HashAlgorithmName algorithm, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            await using Stream stream = file.OpenRead();
            return await CryptographicOperations.HashDataAsync(algorithm, stream, cancellationToken);
        }
    }

    extension(IDirectory directory)
    {
        /// <summary>
        /// Recursively copies the directory's contents to <paramref name="destinationPath"/>, creating it if needed.
        /// </summary>
        /// <remarks>
        /// Contents are merged into an existing destination. The copy is not atomic: a failure can leave a partial copy.
        /// </remarks>
        /// <param name="destinationPath">The path to copy to.</param>
        /// <param name="overwrite">Whether to replace existing files in the destination.</param>
        /// <returns>The destination directory.</returns>
        /// <exception cref="ArgumentException"><paramref name="destinationPath"/> is <see langword="null"/>, empty, or whitespace.</exception>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        /// <exception cref="IOException">
        /// The destination is this directory or inside it, or a destination file exists and
        /// <paramref name="overwrite"/> is <see langword="false"/>.
        /// </exception>
        public IDirectory CopyTo(string destinationPath, bool overwrite = false)
        {
            IDirectory destination = GetTransferDestination(directory, destinationPath);
            CopyContents(directory, destination, overwrite);
            return destination;
        }

        /// <summary>
        /// Recursively moves the directory's contents to <paramref name="destinationPath"/>, creating it if needed,
        /// then deletes this directory. This instance keeps its original path.
        /// </summary>
        /// <remarks>
        /// Contents are merged into an existing destination. Each file is moved individually, so the move is not atomic:
        /// a failure can leave contents split between the source and destination.
        /// </remarks>
        /// <param name="destinationPath">The path to move to.</param>
        /// <param name="overwrite">Whether to replace existing files in the destination.</param>
        /// <returns>The destination directory.</returns>
        /// <exception cref="ArgumentException"><paramref name="destinationPath"/> is <see langword="null"/>, empty, or whitespace.</exception>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        /// <exception cref="IOException">
        /// The destination is this directory or inside it, or a destination file exists and
        /// <paramref name="overwrite"/> is <see langword="false"/>.
        /// </exception>
        public IDirectory MoveTo(string destinationPath, bool overwrite = false)
        {
            IDirectory destination = GetTransferDestination(directory, destinationPath);
            MoveContents(directory, destination, overwrite);
            return destination;
        }
    }

    private static IDirectory GetTransferDestination(IDirectory source, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(source);
        IDirectory destination = source.FileSystem.GetDirectory(destinationPath);
        if (!source.Exists)
        {
            throw new DirectoryNotFoundException($"Could not find directory '{source.FullName}'.");
        }

        string relative = Path.GetRelativePath(source.FullName, destination.FullName);
        bool isOutside = Path.IsPathRooted(relative)
            || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        if (!isOutside)
        {
            throw new IOException($"Cannot copy or move directory '{source.FullName}' into itself ('{destination.FullName}').");
        }

        return destination;
    }

    private static void CopyContents(IDirectory source, IDirectory destination, bool overwrite)
    {
        destination.Create();
        foreach (IFile file in source.EnumerateFiles())
        {
            file.CopyTo(destination.GetFile(file.Name).FullName, overwrite);
        }

        foreach (IDirectory child in source.EnumerateDirectories())
        {
            CopyContents(child, destination.GetDirectory(child.Name), overwrite);
        }
    }

    private static void MoveContents(IDirectory source, IDirectory destination, bool overwrite)
    {
        destination.Create();

        // Materialize before mutating so enumeration is not affected by the moves.
        foreach (IFile file in source.EnumerateFiles().ToList())
        {
            file.MoveTo(destination.GetFile(file.Name).FullName, overwrite);
        }

        foreach (IDirectory child in source.EnumerateDirectories().ToList())
        {
            MoveContents(child, destination.GetDirectory(child.Name), overwrite);
        }

        // Non-recursive so anything added concurrently is never silently deleted.
        source.Delete();
    }
}
