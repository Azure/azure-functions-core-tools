// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.IO;

internal sealed partial class SystemFileSystem
{
    private class SystemDirectory(SystemFileSystem fileSystem, string fullPath) : IDirectory
    {
        private readonly SystemFileSystem _fileSystem = fileSystem
            ?? throw new ArgumentNullException(nameof(fileSystem));

        /// <inheritdoc />
        public IFileSystem FileSystem => _fileSystem;

        /// <inheritdoc />
        public string FullName { get; } = fullPath ?? throw new ArgumentNullException(nameof(fullPath));

        /// <inheritdoc />
        public string Name => Path.GetFileName(FullName) is { Length: > 0 } name ? name : FullName;

        /// <inheritdoc />
        public bool Exists => Directory.Exists(FullName);

        /// <inheritdoc />
        public DateTime LastWriteTimeUtc
        {
            get => Directory.GetLastWriteTimeUtc(FullName);
            set
            {
                ThrowIfMissing();
                Directory.SetLastWriteTimeUtc(FullName, value);
            }
        }

        /// <inheritdoc />
        public FileAttributes Attributes
        {
            get
            {
                ThrowIfMissing();
                return File.GetAttributes(FullName);
            }

            set
            {
                ThrowIfMissing();
                File.SetAttributes(FullName, value);
            }
        }

        /// <inheritdoc />
        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get
            {
                ThrowIfMissing();
                return File.GetUnixFileMode(FullName);
            }

            set
            {
                ThrowIfMissing();
                File.SetUnixFileMode(FullName, value);
            }
        }

        /// <inheritdoc />
        public IDirectory? Parent => Path.GetDirectoryName(FullName) is { Length: > 0 } parent
            ? _fileSystem.GetDirectory(parent)
            : null;

        /// <inheritdoc />
        public IFile GetFile(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            return _fileSystem.GetFile(Path.Combine(FullName, relativePath));
        }

        /// <inheritdoc />
        public IDirectory GetDirectory(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            return _fileSystem.GetDirectory(Path.Combine(FullName, relativePath));
        }

        /// <inheritdoc />
        public void Create() => Directory.CreateDirectory(FullName);

        /// <inheritdoc />
        [UnsupportedOSPlatform("windows")]
        public void Create(UnixFileMode unixCreateMode) => Directory.CreateDirectory(FullName, unixCreateMode);

        /// <inheritdoc />
        public IDirectory? ResolveFinalLinkTarget() =>
            Directory.ResolveLinkTarget(FullName, returnFinalTarget: true) is { } target
                ? _fileSystem.GetDirectory(target.FullName)
                : null;

        /// <inheritdoc />
        public IDirectory MoveTo(string destinationPath)
        {
            IDirectory destination = _fileSystem.GetDirectory(destinationPath);

            // Directory.Move also moves files, so guard against this path being a file.
            ThrowIfMissing();
            Directory.Move(FullName, destination.FullName);
            return destination;
        }

        /// <inheritdoc />
        public void Delete(bool recursive = false)
        {
            if (Directory.Exists(FullName))
            {
                Directory.Delete(FullName, recursive);
            }
        }

        /// <inheritdoc />
        public IEnumerable<IFile> EnumerateFiles(
            string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            Directory.EnumerateFiles(FullName, searchPattern, searchOption).Select(_fileSystem.GetFile);

        /// <inheritdoc />
        public IEnumerable<IDirectory> EnumerateDirectories(
            string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
            Directory.EnumerateDirectories(FullName, searchPattern, searchOption).Select(_fileSystem.GetDirectory);

        /// <inheritdoc />
        public override string ToString() => FullName;

        private void ThrowIfMissing()
        {
            if (!Directory.Exists(FullName))
            {
                throw new DirectoryNotFoundException($"Could not find directory '{FullName}'.");
            }
        }
    }
}
