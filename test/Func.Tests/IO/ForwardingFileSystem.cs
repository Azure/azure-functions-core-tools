// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

/// <summary>
/// Forwards to the physical file system without being <see cref="SystemFileSystem"/>, so tests can exercise the
/// code paths used for non-physical file systems against real directories.
/// </summary>
internal sealed class ForwardingFileSystem : IFileSystem
{
    private readonly SystemFileSystem _inner = new();

    public IFile GetFile(string path) => Wrap(_inner.GetFile(path));

    public IDirectory GetDirectory(string path) => Wrap(_inner.GetDirectory(path));

    private IFile Wrap(IFile file) => new ForwardingFile(this, file);

    private IDirectory Wrap(IDirectory directory) => new ForwardingDirectory(this, directory);

    private IDirectory? WrapNullable(IDirectory? directory) => directory is null ? null : Wrap(directory);

    private sealed class ForwardingFile(ForwardingFileSystem fileSystem, IFile inner) : IFile
    {
        public IFileSystem FileSystem => fileSystem;

        public string FullName => inner.FullName;

        public string Name => inner.Name;

        public bool Exists => inner.Exists;

        public DateTime LastWriteTimeUtc => inner.LastWriteTimeUtc;

        public FileAttributes Attributes
        {
            get => inner.Attributes;
            set => inner.Attributes = value;
        }

        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get => inner.UnixFileMode;
            set => inner.UnixFileMode = value;
        }

        public long Length => inner.Length;

        public IDirectory? Directory => fileSystem.WrapNullable(inner.Directory);

        public Stream Create(bool overwrite = true) => inner.Create(overwrite);

        public Stream Open(FileStreamOptions options) => inner.Open(options);

        public Task<string> ReadAllTextAsync(CancellationToken cancellationToken) => inner.ReadAllTextAsync(cancellationToken);

        public Task WriteAllTextAsync(string contents, CancellationToken cancellationToken) =>
            inner.WriteAllTextAsync(contents, cancellationToken);

        public IFile CopyTo(string destinationPath, bool overwrite = false) => fileSystem.Wrap(inner.CopyTo(destinationPath, overwrite));

        public IFile MoveTo(string destinationPath, bool overwrite = false) => fileSystem.Wrap(inner.MoveTo(destinationPath, overwrite));

        public IFile? ResolveFinalLinkTarget() => inner.ResolveFinalLinkTarget() is { } target ? fileSystem.Wrap(target) : null;

        public void Delete() => inner.Delete();
    }

    private sealed class ForwardingDirectory(ForwardingFileSystem fileSystem, IDirectory inner) : IDirectory
    {
        public IFileSystem FileSystem => fileSystem;

        public string FullName => inner.FullName;

        public string Name => inner.Name;

        public bool Exists => inner.Exists;

        public DateTime LastWriteTimeUtc => inner.LastWriteTimeUtc;

        public FileAttributes Attributes
        {
            get => inner.Attributes;
            set => inner.Attributes = value;
        }

        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get => inner.UnixFileMode;
            set => inner.UnixFileMode = value;
        }

        public IDirectory? Parent => fileSystem.WrapNullable(inner.Parent);

        public IFile GetFile(string relativePath) => fileSystem.Wrap(inner.GetFile(relativePath));

        public IDirectory GetDirectory(string relativePath) => fileSystem.Wrap(inner.GetDirectory(relativePath));

        public void Create() => inner.Create();

        public IDirectory? ResolveFinalLinkTarget() => fileSystem.WrapNullable(inner.ResolveFinalLinkTarget());

        public IDirectory MoveTo(string destinationPath) => fileSystem.Wrap(inner.MoveTo(destinationPath));

        public void Delete(bool recursive = false) => inner.Delete(recursive);

        public IEnumerable<IFile> EnumerateFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            inner.EnumerateFiles(searchPattern, searchOption).Select(fileSystem.Wrap);

        public IEnumerable<IDirectory> EnumerateDirectories(
            string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            inner.EnumerateDirectories(searchPattern, searchOption).Select(fileSystem.Wrap);
    }
}
