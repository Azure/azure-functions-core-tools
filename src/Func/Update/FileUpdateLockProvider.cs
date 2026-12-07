// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Update;

/// <inheritdoc cref="IUpdateLockProvider" />
internal sealed class FileUpdateLockProvider(IFileSystem fileSystem) : IUpdateLockProvider
{
    internal const string LockFileName = ".func-update.lock";
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public IDisposable Acquire(string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);

        IFile lockFile = _fileSystem.GetDirectory(installDirectory).GetFile(LockFileName);
        try
        {
            return lockFile.Open(new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 1,
                Options = FileOptions.None,
            });
        }
        catch (IOException ex) when (IsLockContention(ex))
        {
            throw new GracefulException(
                $"Another Azure Functions CLI update is already running for '{installDirectory}'. Wait for it to finish and try again.",
                ex,
                isUserError: true);
        }
    }

    private static bool IsLockContention(IOException exception)
    {
        // FileStream exposes a Win32 HRESULT on Windows and raw EWOULDBLOCK errno on Unix.
        if (OperatingSystem.IsWindows())
        {
            return exception.HResult == unchecked((int)0x80070020);
        }

        return (OperatingSystem.IsLinux() && exception.HResult == 11)
            || (OperatingSystem.IsMacOS() && exception.HResult == 35);
    }
}
