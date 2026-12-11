// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

extern alias TestableIO;

using Azure.Functions.Cli.IO;
using MockFileData = TestableIO::System.IO.Abstractions.TestingHelpers.MockFileData;
using MockFileSystem = TestableIO::System.IO.Abstractions.TestingHelpers.MockFileSystem;

namespace Azure.Functions.Cli.Tests.IO;

/// <summary>
/// Implements the CLI file system contracts with in-memory storage for tests.
/// </summary>
public sealed partial class InMemoryFileSystem : IFileSystem
{
    private readonly MockFileSystem _inner;

    public InMemoryFileSystem()
        : this(null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryFileSystem"/> class seeded with <paramref name="files"/>.
    /// </summary>
    /// <param name="files">Files to create, keyed by path. Parent directories are created automatically.</param>
    /// <param name="currentDirectory">
    /// The directory relative paths resolve against; defaults to the backend's root.
    /// </param>
    public InMemoryFileSystem(IDictionary<string, InMemoryFileData>? files, string? currentDirectory = null)
    {
        _inner = new(new Dictionary<string, MockFileData>(), currentDirectory ?? string.Empty);
        _inner.Directory.CreateDirectory(_inner.Path.GetTempPath());
        foreach ((string path, InMemoryFileData data) in files ?? new Dictionary<string, InMemoryFileData>())
        {
            AddFile(path, data);
        }
    }

    /// <summary>
    /// Gets the full paths of every file.
    /// </summary>
    public IEnumerable<string> AllFiles => _inner.AllFiles;

    /// <summary>
    /// Gets the full paths of every directory, including roots.
    /// </summary>
    public IEnumerable<string> AllDirectories => _inner.AllDirectories;

    /// <summary>
    /// Gets the full paths of every file and directory.
    /// </summary>
    public IEnumerable<string> AllPaths => _inner.AllPaths;

    public IDirectory CurrentDirectory => GetDirectory(_inner.Directory.GetCurrentDirectory());

    public IDirectory TempDirectory => GetDirectory(_inner.Path.GetTempPath());

    /// <summary>
    /// Creates or replaces a file, creating parent directories as needed.
    /// </summary>
    public IFile AddFile(string path, InMemoryFileData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        IFile file = GetFile(path);
        _inner.AddFile(file.FullName, new MockFileData(data.Contents));
        return file;
    }

    /// <summary>
    /// Creates or replaces an empty file, creating parent directories as needed.
    /// </summary>
    public IFile AddEmptyFile(string path) => AddFile(path, Array.Empty<byte>());

    /// <summary>
    /// Creates a directory and any missing parents.
    /// </summary>
    public IDirectory AddDirectory(string path)
    {
        IDirectory directory = GetDirectory(path);
        _inner.AddDirectory(directory.FullName);
        return directory;
    }

    /// <summary>
    /// Sets the last write time of an existing file or directory.
    /// </summary>
    public void SetLastWriteTimeUtc(string path, DateTime lastWriteTimeUtc)
    {
        string fullPath = _inner.Path.GetFullPath(path);
        if (_inner.Directory.Exists(fullPath))
        {
            _inner.Directory.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc);
        }
        else
        {
            _inner.File.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc);
        }
    }

    public IFile GetFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new InMemoryFile(this, _inner.Path.GetFullPath(path));
    }

    public IDirectory GetDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new InMemoryDirectory(this, Path.TrimEndingDirectorySeparator(_inner.Path.GetFullPath(path)));
    }
}
