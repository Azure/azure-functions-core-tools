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
        public DateTime LastWriteTimeUtc => File.GetLastWriteTimeUtc(FullName);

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
                Access = FileAccess.Write,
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
        public Task WriteAllTextAsync(string contents) =>
            WriteAllTextAsync(contents, overwrite: true, CancellationToken.None);

        /// <inheritdoc />
        public Task WriteAllTextAsync(string contents, CancellationToken cancellationToken) =>
            WriteAllTextAsync(contents, overwrite: true, cancellationToken);

        /// <inheritdoc />
        public Task WriteAllTextAsync(string contents, bool overwrite) =>
            WriteAllTextAsync(contents, overwrite, CancellationToken.None);

        /// <inheritdoc />
        public async Task WriteAllTextAsync(
            string contents, bool overwrite, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(contents);

            // Keep the temp beside the destination for atomic rename, with a name short enough for long valid filenames.
            string tempPath = Path.Combine(Path.GetDirectoryName(FullName)!, $".{Path.GetRandomFileName()}.tmp");
            UnixFileMode? newFileMode = null;
            bool tempFileCreated = false;
            try
            {
                await using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    tempFileCreated = true;
                    if (!OperatingSystem.IsWindows())
                    {
                        newFileMode = File.GetUnixFileMode(tempPath);
                        // The default mode can expose partially written contents to other users.
                        File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }

                    await using StreamWriter writer = new(stream, leaveOpen: true);
                    await writer.WriteAsync(contents.AsMemory(), cancellationToken);
                }

                if (!OperatingSystem.IsWindows() && newFileMode is {} defaultMode)
                {
                    // Keep the destination's mode on replacement and the normal creation mode for new files.
                    UnixFileMode mode = overwrite && File.Exists(FullName)
                        ? File.GetUnixFileMode(FullName) : defaultMode;
                    File.SetUnixFileMode(tempPath, mode);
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
    }
}
