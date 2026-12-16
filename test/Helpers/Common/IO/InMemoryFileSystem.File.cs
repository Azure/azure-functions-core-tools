// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

public sealed partial class InMemoryFileSystem
{
    private sealed class InMemoryFile(InMemoryFileSystem fileSystem, string fullPath) : IFile
    {
        private readonly InMemoryFileSystem _fileSystem = fileSystem
            ?? throw new ArgumentNullException(nameof(fileSystem));

        public IFileSystem FileSystem => _fileSystem;

        public string FullName { get; } = fullPath ?? throw new ArgumentNullException(nameof(fullPath));

        public string Name => Path.GetFileName(FullName);

        public bool Exists => _fileSystem._inner.File.Exists(FullName);

        public DateTime LastWriteTimeUtc
        {
            get => _fileSystem._inner.File.GetLastWriteTimeUtc(FullName);
            set
            {
                ThrowIfMissing();
                _fileSystem._inner.File.SetLastWriteTimeUtc(FullName, value);
            }
        }

        public FileAttributes Attributes
        {
            get => _fileSystem._inner.File.GetAttributes(FullName);
            set => _fileSystem._inner.File.SetAttributes(FullName, value);
        }

        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get => _fileSystem._inner.File.GetUnixFileMode(FullName);
            set => _fileSystem._inner.File.SetUnixFileMode(FullName, value);
        }

        public long Length => _fileSystem._inner.FileInfo.New(FullName).Length;

        public IDirectory? Directory => Path.GetDirectoryName(FullName) is { Length: > 0 } parent
            ? _fileSystem.GetDirectory(parent)
            : null;

        public Stream Create(bool overwrite = true) =>
            Open(new FileStreamOptions
            {
                Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
            });

        public Stream Open(FileStreamOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return _fileSystem._inner.FileInfo.New(FullName).Open(options);
        }

        public Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default) =>
            _fileSystem._inner.File.ReadAllTextAsync(FullName, cancellationToken);

        public async Task WriteAllTextAsync(string contents, bool overwrite, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contents);
            string tempPath = Path.Combine(Directory!.FullName, $".{Name}.{Path.GetRandomFileName()}.tmp");
            try
            {
                await _fileSystem._inner.File.WriteAllTextAsync(tempPath, contents, cancellationToken);
                _fileSystem._inner.File.Move(tempPath, FullName, overwrite);
            }
            finally
            {
                if (_fileSystem._inner.File.Exists(tempPath))
                {
                    _fileSystem._inner.File.Delete(tempPath);
                }
            }
        }

        public IFile CopyTo(string destinationPath, bool overwrite = false)
        {
            IFile destination = _fileSystem.GetFile(destinationPath);
            _fileSystem._inner.File.Copy(FullName, destination.FullName, overwrite);
            return destination;
        }

        public IFile MoveTo(string destinationPath, bool overwrite = false)
        {
            IFile destination = _fileSystem.GetFile(destinationPath);
            _fileSystem._inner.File.Move(FullName, destination.FullName, overwrite);
            return destination;
        }

        public IFile? ResolveFinalLinkTarget() =>
            (_fileSystem._inner.File.GetAttributes(FullName) & FileAttributes.ReparsePoint) != 0
                && _fileSystem._inner.File.ResolveLinkTarget(FullName, returnFinalTarget: true) is { } target
                ? _fileSystem.GetFile(target.FullName)
                : null;

        public void Delete()
        {
            if (Exists)
            {
                _fileSystem._inner.File.Delete(FullName);
            }
        }

        private void ThrowIfMissing()
        {
            if (Exists)
            {
                return;
            }

            if (_fileSystem._inner.Path.GetDirectoryName(FullName) is { Length: > 0 } parent
                && !_fileSystem._inner.Directory.Exists(parent))
            {
                throw new DirectoryNotFoundException($"Could not find directory '{parent}'.");
            }

            throw new FileNotFoundException($"Could not find file '{FullName}'.", FullName);
        }
    }
}
