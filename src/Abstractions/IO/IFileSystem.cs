// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.IO;

/// <summary>
/// File system access for the CLI and its workloads. Resolve it from dependency injection
/// instead of calling <see cref="System.IO.File"/> or <see cref="System.IO.Directory"/> directly.
/// </summary>
/// <remarks>
/// Entries returned by this type are bound to a path, not a snapshot: every property read
/// reflects the current state on disk. Add new behavior as extension methods over these members.
/// </remarks>
public interface IFileSystem
{
    /// <summary>
    /// Gets the process's current working directory.
    /// </summary>
    public IDirectory CurrentDirectory { get; }

    /// <summary>
    /// Gets the directory for temporary files.
    /// </summary>
    public IDirectory TempDirectory { get; }

    /// <summary>
    /// Gets the file at <paramref name="path"/>. The file does not need to exist.
    /// </summary>
    /// <param name="path">An absolute path, or a path relative to the current directory.</param>
    /// <returns>The file at <paramref name="path"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="path"/> is <see langword="null"/>, empty, or whitespace.
    /// </exception>
    public IFile GetFile(string path);

    /// <summary>
    /// Gets the directory at <paramref name="path"/>. The directory does not need to exist.
    /// </summary>
    /// <param name="path">An absolute path, or a path relative to the current directory.</param>
    /// <returns>The directory at <paramref name="path"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="path"/> is <see langword="null"/>, empty, or whitespace.
    /// </exception>
    public IDirectory GetDirectory(string path);

}
