// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.IO;

/// <summary>
/// A uniquely named directory that is deleted, with its contents, when disposed.
/// </summary>
/// <remarks>
/// Only the code that created the directory should dispose it. Deletion on dispose is best-effort
/// and never throws, so cleanup failures do not mask the original outcome.
/// </remarks>
internal sealed class TempDirectory : IDirectory, IDisposable
{
    private readonly IDirectory _directory;

    internal TempDirectory(IDirectory directory) =>
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));

    /// <inheritdoc />
    public IFileSystem FileSystem => _directory.FileSystem;

    /// <inheritdoc />
    public string FullName => _directory.FullName;

    /// <inheritdoc />
    public string Name => _directory.Name;

    /// <inheritdoc />
    public bool Exists => _directory.Exists;

    /// <inheritdoc />
    public DateTime LastWriteTimeUtc => _directory.LastWriteTimeUtc;

    /// <inheritdoc />
    public FileAttributes Attributes
    {
        get => _directory.Attributes;
        set => _directory.Attributes = value;
    }

    /// <inheritdoc />
    [UnsupportedOSPlatform("windows")]
    public UnixFileMode UnixFileMode
    {
        get => _directory.UnixFileMode;
        set => _directory.UnixFileMode = value;
    }

    /// <inheritdoc />
    public IDirectory? Parent => _directory.Parent;

    /// <inheritdoc />
    public IFile GetFile(string relativePath) => _directory.GetFile(relativePath);

    /// <inheritdoc />
    public IDirectory GetDirectory(string relativePath) => _directory.GetDirectory(relativePath);

    /// <inheritdoc />
    public void Create() => _directory.Create();

    /// <inheritdoc />
    [UnsupportedOSPlatform("windows")]
    public void Create(UnixFileMode unixCreateMode) => _directory.Create(unixCreateMode);

    /// <inheritdoc />
    public IDirectory? ResolveFinalLinkTarget() => _directory.ResolveFinalLinkTarget();

    /// <inheritdoc />
    public IDirectory MoveTo(string destinationPath) => _directory.MoveTo(destinationPath);

    /// <inheritdoc />
    public void Delete(bool recursive = false) => _directory.Delete(recursive);

    /// <inheritdoc />
    public IEnumerable<IFile> EnumerateFiles(
        string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        _directory.EnumerateFiles(searchPattern, searchOption);

    /// <inheritdoc />
    public IEnumerable<IDirectory> EnumerateDirectories(
        string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        _directory.EnumerateDirectories(searchPattern, searchOption);

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup: a locked or in-use file must not mask the caller's outcome.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup: a read-only or permission-protected entry must not mask the caller's outcome.
        }
    }
}
