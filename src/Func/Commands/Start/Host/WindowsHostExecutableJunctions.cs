// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Maintains one junction per host directory under the user's local application data directory.
/// </summary>
/// <remarks>
/// Runs hold the junction open for reading without delete or write sharing, so concurrent runs can share it while
/// pruning, renaming, and retargeting fail until every run releases it.
/// </remarks>
internal sealed partial class WindowsHostExecutableJunctions(ILogger<WindowsHostExecutableJunctions> logger, string? root = null)
    : IHostExecutableJunctions
{
    internal const int MaxPath = 260;
    private const string NamePrefix = "func-host-";
    private const string PendingSuffix = ".pending";
    private const int MaxAttempts = 5;
    private const uint MountPointTag = 0xA0000003;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int MaxReparseBufferSize = 16 * 1024;
    private readonly ILogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [SupportedOSPlatform("windows")]
    public IDisposable Acquire(string executablePath, out string launchPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        string target = GetTarget(executablePath);
        string junctionPath = Path.Combine(GetRoot(), NamePrefix + GetKey(target));
        launchPath = Path.Combine(junctionPath, Path.GetFileName(executablePath));
        if (launchPath.Length >= MaxPath)
        {
            throw new PathTooLongException($"The host junction path '{launchPath}' is also too long.");
        }

        IOException? lastError = null;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                if (TryPin(junctionPath, target) is { } pin)
                {
                    return new Lease(junctionPath, pin);
                }
            }
            catch (IOException ex) when (IsRetryableJunctionRace(ex))
            {
                // Another run may have removed or pinned the stale junction while it was being replaced.
                lastError = ex;
            }

            try
            {
                Publish(junctionPath, target);
            }
            catch (IOException ex)
            {
                // Another run may have published the same junction first, or pruned it before it was pinned.
                lastError = ex;
            }
        }

        throw new IOException($"Could not create the host junction '{junctionPath}'.", lastError);
    }

    private static bool IsRetryableJunctionRace(IOException exception)
    {
        if (exception is DirectoryNotFoundException)
        {
            return true;
        }

        int error = exception.InnerException is Win32Exception win32Exception
            ? win32Exception.NativeErrorCode
            : exception.HResult & 0xFFFF;
        return error is ErrorFileNotFound or ErrorPathNotFound or ErrorAccessDenied or ErrorSharingViolation;
    }

    [SupportedOSPlatform("windows")]
    public void PruneUnused()
    {
        string root;
        List<string> entries;
        try
        {
            root = GetRoot();
            entries = [.. Directory.EnumerateDirectories(root, NamePrefix + "*")];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPruneSkipped(_logger, ex);
            return;
        }

        foreach (string path in entries)
        {
            try
            {
                if (IsUnused(new DirectoryInfo(path)))
                {
                    // Non-recursive deletion removes only the link (or an empty, unpublished directory), never host files.
                    Directory.Delete(path, recursive: false);
                    LogJunctionPruned(_logger, path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A run is still using it, or another run pruned it first; either way it needs no action now.
                LogJunctionPruneSkipped(_logger, ex, path);
            }
        }
    }

    // Deleting a junction that a run has pinned fails with a sharing violation, so in-use junctions survive.
    private static bool IsUnused(DirectoryInfo entry)
        => entry.Name.EndsWith(PendingSuffix, StringComparison.OrdinalIgnoreCase)
            || entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private string GetRoot()
    {
        string path = root ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.IsPathFullyQualified(path)
            ? path
            : throw new IOException("The local application data directory is unavailable.");
    }

    private static string GetTarget(string executablePath)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(executablePath)!));
        if (target.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            target = target[4..];
        }

        if (target.Length < 3 || target[1] != Path.VolumeSeparatorChar)
        {
            throw new IOException("A host junction requires a local drive path.");
        }

        return target;
    }

    // Windows paths are case-insensitive, so equivalent spellings must share a junction.
    private static string GetKey(string target)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())))[..16];

    private SafeFileHandle? TryPin(string junctionPath, string target)
    {
        SafeFileHandle pin = OpenDirectory(junctionPath, GenericRead, FileShare.Read);
        if (pin.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            pin.Dispose();
            return error is ErrorFileNotFound or ErrorPathNotFound or ErrorSharingViolation
                ? null
                : throw new IOException($"Could not open the host junction '{junctionPath}'.", new Win32Exception(error));
        }

        // Validate after pinning so the junction cannot be replaced between the check and the launch.
        var junction = new DirectoryInfo(junctionPath);
        if (junction.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && junction.LinkTarget is { } linkTarget
            && string.Equals(Path.TrimEndingDirectorySeparator(linkTarget), target, StringComparison.OrdinalIgnoreCase))
        {
            return pin;
        }

        pin.Dispose();
        if (!junction.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException($"'{junctionPath}' exists and is not a host junction. Remove it and try again.");
        }

        LogJunctionReplaced(_logger, junctionPath, junction.LinkTarget);
        if (!RemoveDirectory(junctionPath))
        {
            throw CreateIOException($"Could not remove stale host junction '{junctionPath}'.");
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private void Publish(string junctionPath, string target)
    {
        string pending = $"{junctionPath}.{Guid.NewGuid():N}{PendingSuffix}";
        CreateJunction(pending, target);
        try
        {
            // Rename is atomic, so concurrent runs never see a partially created junction under the shared name.
            Directory.Move(pending, junctionPath);
        }
        catch (IOException)
        {
            TryDelete(pending);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CreateJunction(string path, string target)
    {
        byte[] buffer = CreateReparseBuffer(target);
        CreatePrivateDirectory(path);
        try
        {
            using SafeFileHandle handle = OpenDirectory(path, GenericWrite, FileShare.None);
            if (handle.IsInvalid || !SetJunction(handle, SetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                throw CreateIOException("Could not create the host junction.");
            }
        }
        catch (IOException)
        {
            TryDelete(path);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static unsafe void CreatePrivateDirectory(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User ?? throw new IOException("The current Windows user SID is unavailable.");
        DirectorySecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        fixed (byte* descriptor = security.GetSecurityDescriptorBinaryForm())
        {
            var attributes = new SecurityAttributes
            {
                Length = sizeof(SecurityAttributes),
                SecurityDescriptor = (IntPtr)descriptor,
            };

            // Create atomically with the ACL and fail if the name already exists.
            if (!CreateDirectory(path, ref attributes))
            {
                throw CreateIOException("Could not create a private directory for the host junction.");
            }
        }
    }

    private static byte[] CreateReparseBuffer(string target)
    {
        const int headerSize = 16;
        string substituteName = @"\??\" + target;
        int substituteSize = Encoding.Unicode.GetByteCount(substituteName);
        int printSize = Encoding.Unicode.GetByteCount(target);
        int printOffset = substituteSize + sizeof(char);
        int bufferSize = headerSize + printOffset + printSize + sizeof(char);
        if (bufferSize > MaxReparseBufferSize)
        {
            throw new PathTooLongException("The host directory path is too long for a Windows junction.");
        }

        byte[] buffer = new byte[bufferSize];
        // Mount-point offsets are byte offsets relative to the path buffer, after the 16-byte header.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, MountPointTag);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)(bufferSize - 8));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)substituteSize);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)printOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), (ushort)printSize);
        Encoding.Unicode.GetBytes(substituteName, buffer.AsSpan(headerSize));
        Encoding.Unicode.GetBytes(target, buffer.AsSpan(headerSize + printOffset));
        return buffer;
    }

    private static IOException CreateIOException(string message)
    {
        Win32Exception error = new(Marshal.GetLastPInvokeError());
        return new IOException($"{message} {error.Message}", error);
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftover pending entries are pruned by a later run; the original failure is more useful to report.
        }
    }

    private sealed class Lease(string junctionPath, SafeFileHandle pin) : IDisposable
    {
        public void Dispose()
        {
            pin.Dispose();

            // Fails harmlessly while another run still pins the junction; that run removes it on release.
            try
            {
                if (File.GetAttributes(junctionPath).HasFlag(FileAttributes.ReparsePoint))
                {
                    Directory.Delete(junctionPath, recursive: false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use or already removed; a later run's prune handles anything left behind.
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipped pruning host junctions")]
    private static partial void LogPruneSkipped(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Pruned host junction {JunctionPath}")]
    private static partial void LogJunctionPruned(ILogger logger, string junctionPath);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipped pruning host junction {JunctionPath}")]
    private static partial void LogJunctionPruneSkipped(ILogger logger, Exception ex, string junctionPath);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing host junction {JunctionPath} that points to {LinkTarget}")]
    private static partial void LogJunctionReplaced(ILogger logger, string junctionPath, string? linkTarget);

    private static SafeFileHandle OpenDirectory(string path, uint desiredAccess, FileShare shareMode)
        => CreateFile(path, desiredAccess, shareMode, IntPtr.Zero, FileMode.Open, OpenReparsePoint | BackupSemantics, IntPtr.Zero);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectory(string path, ref SecurityAttributes attributes);

    [LibraryImport("kernel32.dll", EntryPoint = "RemoveDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectory(string path);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path, uint desiredAccess, FileShare shareMode, IntPtr securityAttributes,
        FileMode creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetJunction(
        SafeFileHandle handle, uint controlCode, byte[] input, int inputSize,
        IntPtr output, int outputSize, out uint bytesReturned, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }
}
