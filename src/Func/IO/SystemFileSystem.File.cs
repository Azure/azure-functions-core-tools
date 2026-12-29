// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.IO;

internal sealed partial class SystemFileSystem
{
    private sealed class SystemFile(SystemFileSystem fileSystem, string fullPath) : IFile
    {
        private readonly SystemFileSystem _fileSystem = fileSystem
            ?? throw new ArgumentNullException(nameof(fileSystem));

        /// <inheritdoc />
        public IFileSystem FileSystem => _fileSystem;

        /// <inheritdoc />
        public string FullName { get; } = fullPath ?? throw new ArgumentNullException(nameof(fullPath));

        /// <inheritdoc />
        public string Name => Path.GetFileName(FullName);

        /// <inheritdoc />
        public bool Exists => File.Exists(FullName);

        /// <inheritdoc />
        public DateTime LastWriteTimeUtc
        {
            get => File.GetLastWriteTimeUtc(FullName);
            set
            {
                // File.SetLastWriteTimeUtc creates a missing file on some platforms.
                ThrowIfMissing();
                File.SetLastWriteTimeUtc(FullName, value);
            }
        }

        /// <inheritdoc />
        public FileAttributes Attributes
        {
            get => File.GetAttributes(FullName);
            set => File.SetAttributes(FullName, value);
        }

        /// <inheritdoc />
        [UnsupportedOSPlatform("windows")]
        public UnixFileMode UnixFileMode
        {
            get => File.GetUnixFileMode(FullName);
            set => File.SetUnixFileMode(FullName, value);
        }

        /// <inheritdoc />
        public long Length => new FileInfo(FullName).Length;

        /// <inheritdoc />
        public IDirectory? Directory => Path.GetDirectoryName(FullName) is { Length: > 0 } parent
            ? _fileSystem.GetDirectory(parent)
            : null;

        /// <inheritdoc />
        public Stream Create(bool overwrite = true) =>
            Open(new FileStreamOptions
            {
                Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
            });

        /// <inheritdoc />
        public Stream Open(FileStreamOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return File.Open(FullName, options);
        }

        /// <inheritdoc />
        public Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default) =>
            File.ReadAllTextAsync(FullName, cancellationToken);

        /// <inheritdoc />
        public async Task WriteAllTextAsync(string contents, bool overwrite, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contents);

            // Keep the temp beside the destination for atomic rename, with a name short enough for long valid filenames.
            string tempPath = Path.Combine(Path.GetDirectoryName(FullName)!, $".{Path.GetRandomFileName()}.tmp");
            bool tempFileCreated = false;
            try
            {
                await using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    tempFileCreated = true;
                    await using StreamWriter writer = new(stream, leaveOpen: true);
                    await writer.WriteAsync(contents.AsMemory(), cancellationToken);
                }

                File.Move(tempPath, FullName, overwrite);
            }
            catch
            {
                if (tempFileCreated)
                {
                    DeleteTempFile(tempPath);
                }

                throw;
            }
        }

        /// <inheritdoc />
        public IFile CopyTo(string destinationPath, bool overwrite = false)
        {
            IFile destination = _fileSystem.GetFile(destinationPath);
            File.Copy(FullName, destination.FullName, overwrite);
            return destination;
        }

        /// <inheritdoc />
        public IFile MoveTo(string destinationPath, bool overwrite = false)
        {
            IFile destination = _fileSystem.GetFile(destinationPath);
            File.Move(FullName, destination.FullName, overwrite);
            return destination;
        }

        /// <inheritdoc />
        public IFile? ResolveFinalLinkTarget() =>
            File.ResolveLinkTarget(FullName, returnFinalTarget: true) is { } target
                ? _fileSystem.GetFile(target.FullName)
                : null;

        /// <inheritdoc />
        public void Delete()
        {
            // File.Delete can throw when the parent directory is missing; the contract is a no-op.
            if (File.Exists(FullName))
            {
                File.Delete(FullName);
            }
        }

        /// <inheritdoc />
        public override string ToString() => FullName;

        private static void DeleteTempFile(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // Best-effort cleanup: the original write failure is the one worth surfacing.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup: the original write failure is the one worth surfacing.
            }
        }

        private void ThrowIfMissing()
        {
            if (File.Exists(FullName))
            {
                return;
            }

            if (Path.GetDirectoryName(FullName) is { Length: > 0 } parent && !System.IO.Directory.Exists(parent))
            {
                throw new DirectoryNotFoundException($"Could not find directory '{parent}'.");
            }

            throw new FileNotFoundException($"Could not find file '{FullName}'.", FullName);
        }
    }
}
