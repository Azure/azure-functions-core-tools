// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.IO;

/// <summary>
/// A file or directory path in an <see cref="IFileSystem"/>.
/// </summary>
public interface IFileSystemEntry
{
    /// <summary>
    /// Gets the file system that created this entry.
    /// </summary>
    public IFileSystem FileSystem { get; }

    /// <summary>
    /// Gets the absolute path of the entry.
    /// </summary>
    public string FullName { get; }

    /// <summary>
    /// Gets the last segment of <see cref="FullName"/>.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the entry currently exists.
    /// </summary>
    public bool Exists { get; }

    /// <summary>
    /// Gets or sets the time, in UTC, the entry was last written to.
    /// </summary>
    /// <exception cref="FileNotFoundException">The value is set and the file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The value is set and the directory, or a file's parent directory, does not exist.
    /// </exception>
    public DateTime LastWriteTimeUtc { get; set; }

    /// <summary>
    /// Gets or sets the entry's attributes.
    /// </summary>
    /// <remarks>
    /// Platforms support different subsets; on Unix, only <see cref="FileAttributes.ReadOnly"/> and, on macOS,
    /// <see cref="FileAttributes.Hidden"/> can be set.
    /// </remarks>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The directory, or a file's parent directory, does not exist.
    /// </exception>
    public FileAttributes Attributes { get; set; }

    /// <summary>
    /// Gets or sets the entry's Unix permissions, such as the executable bit.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The current platform is Windows.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The directory, or a file's parent directory, does not exist.
    /// </exception>
    [UnsupportedOSPlatform("windows")]
    public UnixFileMode UnixFileMode { get; set; }
}
