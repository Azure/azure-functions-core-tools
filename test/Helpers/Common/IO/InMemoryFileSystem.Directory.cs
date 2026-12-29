// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

public sealed partial class InMemoryFileSystem
{
    private sealed class InMemoryDirectory(InMemoryFileSystem fileSystem, string fullPath) : IDirectory
    {
        private readonly InMemoryFileSystem _fileSystem = fileSystem
            ?? throw new ArgumentNullException(nameof(fileSystem));

        public IFileSystem FileSystem => _fileSystem;

        public string FullName { get; } = fullPath ?? throw new ArgumentNullException(nameof(fullPath));

        public string Name => Path.GetFileName(FullName) is { Length: > 0 } name ? name : FullName;

        public bool Exists => _fileSystem._inner.Directory.Exists(FullName);

        public DateTime LastWriteTimeUtc
        {
            get => _fileSystem._inner.Directory.GetLastWriteTimeUtc(FullName);
            set
            {
                ThrowIfMissing();
                _fileSystem._inner.Directory.SetLastWriteTimeUtc(FullName, value);
            }
        }

        public FileAttributes Attributes
        {
            get
            {
                ThrowIfMissing();
                return _fileSystem._inner.File.GetAttributes(FullName);
            }

            set
            {
                ThrowIfMissing();
                _fileSystem._inner.File.SetAttributes(FullName, value);
            }
        }

        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get
            {
                ThrowIfMissing();
                return _fileSystem._inner.File.GetUnixFileMode(FullName);
            }

            set
            {
                ThrowIfMissing();
                _fileSystem._inner.File.SetUnixFileMode(FullName, value);
            }
        }

        public IDirectory? Parent => Path.GetDirectoryName(FullName) is { Length: > 0 } parent
            ? _fileSystem.GetDirectory(parent)
            : null;

        public IFile GetFile(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            return _fileSystem.GetFile(Path.Combine(FullName, relativePath));
        }

        public IDirectory GetDirectory(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            return _fileSystem.GetDirectory(Path.Combine(FullName, relativePath));
        }

        public void Create() => _fileSystem._inner.Directory.CreateDirectory(FullName);

        [UnsupportedOSPlatform("windows")]
        public void Create(UnixFileMode unixCreateMode) =>
            _fileSystem._inner.Directory.CreateDirectory(FullName, unixCreateMode);

        public IDirectory? ResolveFinalLinkTarget() =>
            _fileSystem._inner.Directory.ResolveLinkTarget(FullName, returnFinalTarget: true) is { } target
                ? _fileSystem.GetDirectory(target.FullName)
                : null;

        public IDirectory MoveTo(string destinationPath)
        {
            IDirectory destination = _fileSystem.GetDirectory(destinationPath);
            ThrowIfMissing();
            _fileSystem._inner.Directory.Move(FullName, destination.FullName);
            return destination;
        }

        public void Delete(bool recursive = false)
        {
            if (Exists)
            {
                _fileSystem._inner.Directory.Delete(FullName, recursive);
            }
        }

        public IEnumerable<IFile> EnumerateFiles(
            string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            _fileSystem._inner.Directory
                .EnumerateFiles(FullName, searchPattern, searchOption)
                .Select(_fileSystem.GetFile);

        public IEnumerable<IDirectory> EnumerateDirectories(
            string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            _fileSystem._inner.Directory
                .EnumerateDirectories(FullName, searchPattern, searchOption)
                .Select(_fileSystem.GetDirectory);

        private void ThrowIfMissing()
        {
            if (!Exists)
            {
                throw new DirectoryNotFoundException($"Could not find directory '{FullName}'.");
            }
        }
    }
}
