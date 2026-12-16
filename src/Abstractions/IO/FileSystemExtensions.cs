// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;

namespace Azure.Functions.Cli.IO;

/// <summary>
/// Extension methods for <see cref="IFileSystem"/>, <see cref="IFile"/>, and <see cref="IDirectory"/>.
/// </summary>
public static partial class FileSystemExtensions
{
    extension(IFileSystem fileSystem)
    {
        /// <summary>
        /// Determines whether a file exists at <paramref name="path"/>.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <returns><see langword="true"/> if the file exists; otherwise <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="fileSystem"/> is <see langword="null"/>.</exception>
        public bool FileExists(string? path)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            return !string.IsNullOrWhiteSpace(path) && !path.Contains('\0') && fileSystem.GetFile(path).Exists;
        }

        /// <summary>
        /// Determines whether a directory exists at <paramref name="path"/>.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <returns><see langword="true"/> if the directory exists; otherwise <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="fileSystem"/> is <see langword="null"/>.</exception>
        public bool DirectoryExists(string? path)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            return !string.IsNullOrWhiteSpace(path) && !path.Contains('\0') && fileSystem.GetDirectory(path).Exists;
        }
    }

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
        /// <exception cref="FileNotFoundException">
        /// <paramref name="mode"/> requires an existing file and the file does not exist.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <exception cref="IOException">
        /// <paramref name="mode"/> is <see cref="FileMode.CreateNew"/> and the file exists.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="mode"/> and <paramref name="access"/> are incompatible.
        /// </exception>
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
        public async Task<string?> ReadAllTextIfExistsAsync(CancellationToken cancellationToken = default)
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
        /// Atomically writes <paramref name="contents"/> to the file, replacing any existing content.
        /// </summary>
        /// <param name="contents">The text to write.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <seealso cref="IFile.WriteAllTextAsync(string, bool, CancellationToken)"/>
        public Task WriteAllTextAsync(string contents) =>
            file.WriteAllTextAsync(contents, CancellationToken.None);

        /// <summary>
        /// Atomically writes <paramref name="contents"/> to the file, replacing any existing content.
        /// </summary>
        /// <param name="contents">The text to write.</param>
        /// <param name="cancellationToken">A token to observe while writing.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <seealso cref="IFile.WriteAllTextAsync(string, bool, CancellationToken)"/>
        public Task WriteAllTextAsync(string contents, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            return file.WriteAllTextAsync(contents, overwrite: true, cancellationToken);
        }

        /// <summary>
        /// Atomically writes <paramref name="contents"/> to the file, replacing an existing file only when
        /// <paramref name="overwrite"/> is <see langword="true"/>.
        /// </summary>
        /// <param name="contents">The text to write.</param>
        /// <param name="overwrite">Whether to replace an existing file.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <exception cref="IOException">
        /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
        /// </exception>
        /// <seealso cref="IFile.WriteAllTextAsync(string, bool, CancellationToken)"/>
        public Task WriteAllTextAsync(string contents, bool overwrite)
        {
            ArgumentNullException.ThrowIfNull(file);
            return file.WriteAllTextAsync(contents, overwrite, CancellationToken.None);
        }

        /// <summary>
        /// Writes <paramref name="content"/> to the file, creating it or replacing any existing content.
        /// </summary>
        /// <remarks>
        /// The write is not atomic: a failure can leave a partially written file.
        /// </remarks>
        /// <param name="content">The stream to copy from its current position.</param>
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Task WriteAsync(Stream content) => file.WriteAsync(content, overwrite: true, CancellationToken.None);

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
        /// <returns>A task that completes when the file is written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        /// <exception cref="IOException">
        /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
        /// </exception>
        public Task WriteAsync(Stream content, bool overwrite) =>
            file.WriteAsync(content, overwrite, CancellationToken.None);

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
        /// <exception cref="IOException">
        /// The file exists and <paramref name="overwrite"/> is <see langword="false"/>.
        /// </exception>
        public async Task WriteAsync(
            Stream content, bool overwrite, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(content);
            cancellationToken.ThrowIfCancellationRequested();
            await using Stream stream = file.Open(new FileStreamOptions
            {
                Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            });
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
        /// <returns>The hash bytes.</returns>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public Task<byte[]> GetHashAsync() => file.GetHashAsync(HashAlgorithmName.SHA256, CancellationToken.None);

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
        /// <exception cref="ArgumentException">
        /// <paramref name="algorithm"/> is not a supported hash algorithm.
        /// </exception>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="DirectoryNotFoundException">The containing directory does not exist.</exception>
        public async Task<byte[]> GetHashAsync(
            HashAlgorithmName algorithm, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(file);
            await using Stream stream = file.OpenRead();
            return await CryptographicOperations.HashDataAsync(algorithm, stream, cancellationToken);
        }
    }

    extension(IDirectory directory)
    {
        /// <summary>
        /// Determines whether the directory contains no files or subdirectories.
        /// </summary>
        /// <returns>
        /// <see langword="true"/> if the directory has no entries; otherwise <see langword="false"/>.
        /// </returns>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        public bool IsEmpty() => !directory.EnumerateFiles().Any() && !directory.EnumerateDirectories().Any();

        /// <summary>
        /// Finds the nearest existing file at <paramref name="relativePath"/>, searching
        /// this directory and then each ancestor.
        /// </summary>
        /// <param name="relativePath">The file path, relative to each searched directory.</param>
        /// <returns>The closest matching file, or <see langword="null"/> if none exists up to the root.</returns>
        /// <exception cref="ArgumentException">
        /// <paramref name="relativePath"/> is <see langword="null"/>, empty, whitespace, or rooted.
        /// </exception>
        public IFile? FindFileUpward(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            if (Path.IsPathRooted(relativePath))
            {
                throw new ArgumentException("The path must be relative.", nameof(relativePath));
            }

            for (IDirectory? current = directory; current is not null; current = current.Parent)
            {
                IFile file = current.GetFile(relativePath);
                if (file.Exists)
                {
                    return file;
                }
            }

            return null;
        }

        /// <summary>
        /// Gets the path of <paramref name="entry"/> relative to this directory.
        /// </summary>
        /// <remarks>
        /// The result starts with <c>..</c> when the entry is outside this directory, and is the entry's full path when
        /// no relative path exists, such as on another drive. Use <see cref="IsWithin"/> to check containment.
        /// </remarks>
        /// <param name="entry">The entry to get a relative path for.</param>
        /// <returns>The relative path, or <c>.</c> when <paramref name="entry"/> is this directory.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is <see langword="null"/>.</exception>
        public string GetRelativePath(IFileSystemEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            return Path.GetRelativePath(directory.FullName, entry.FullName);
        }
    }

    extension(IFileSystemEntry entry)
    {
        /// <summary>
        /// Determines whether the entry is <paramref name="directory"/> or is located beneath it.
        /// </summary>
        /// <remarks>
        /// The check compares paths only and does not resolve symbolic links. Use it to reject user- or
        /// package-supplied paths, such as <c>../outside.txt</c>, that escape a root directory.
        /// </remarks>
        /// <param name="directory">The directory that should contain the entry.</param>
        /// <returns>
        /// <see langword="true"/> if both belong to the same file system and the entry is within
        /// <paramref name="directory"/>; otherwise <see langword="false"/>.
        /// </returns>
        /// <exception cref="ArgumentNullException"><paramref name="directory"/> is <see langword="null"/>.</exception>
        public bool IsWithin(IDirectory directory)
        {
            ArgumentNullException.ThrowIfNull(directory);
            if (!ReferenceEquals(entry.FileSystem, directory.FileSystem))
            {
                return false;
            }

            string relative = directory.GetRelativePath(entry);
            return !Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        }
    }
}
