// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Common;

internal sealed partial class PhysicalFileSystem
{
    private const uint WindowsShareReadWriteDelete = 0x00000007;
    private const uint WindowsOpenExisting = 3;
    private const uint WindowsBackupSemantics = 0x02000000;
    private const int WindowsFileIdInfoClass = 18;
    private const int LinuxCurrentDirectory = -100;
    private const uint LinuxInode = 0x00000100;
    private const uint MacIdentityAttributeMask = 0x02000002;
    private const uint MacReturnedAttributes = 0x80000000;
    private const nuint MacPackInvalidAttributes = 8;

    /// <inheritdoc />
    public bool AreSameDirectory(string firstPath, string secondPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(secondPath);
        EnsureDirectory(firstPath);
        EnsureDirectory(secondPath);

        if (OperatingSystem.IsWindows())
        {
            using SafeFileHandle first = OpenWindowsDirectory(firstPath);
            using SafeFileHandle second = OpenWindowsDirectory(secondPath);
            return GetWindowsIdentity(first, firstPath) == GetWindowsIdentity(second, secondPath);
        }

        if (OperatingSystem.IsLinux())
        {
            return GetLinuxIdentity(firstPath) == GetLinuxIdentity(secondPath);
        }

        if (OperatingSystem.IsMacOS())
        {
            return GetMacIdentity(firstPath) == GetMacIdentity(secondPath);
        }

        throw new PlatformNotSupportedException("Comparing directory identities is supported on Windows, Linux, and macOS.");
    }

    private static void EnsureDirectory(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
        {
            throw new IOException($"'{path}' is not a directory.");
        }
    }

    private static SafeFileHandle OpenWindowsDirectory(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (fullPath.Length >= 248 && !fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            fullPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath[2..]
                : @"\\?\" + fullPath;
        }

        SafeFileHandle handle = CreateFile(fullPath, 0, WindowsShareReadWriteDelete, 0, WindowsOpenExisting, WindowsBackupSemantics, 0);
        if (handle.IsInvalid)
        {
            IOException error = DirectoryIdentityError(path);
            handle.Dispose();
            throw error;
        }

        return handle;
    }

    private static DirectoryIdentity GetWindowsIdentity(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandleEx(handle, WindowsFileIdInfoClass, out WindowsFileIdInfo info, (uint)Marshal.SizeOf<WindowsFileIdInfo>()))
        {
            throw DirectoryIdentityError(path);
        }

        return new(info.VolumeSerialNumber, info.FileIdLow, info.FileIdHigh);
    }

    private static DirectoryIdentity GetLinuxIdentity(string path)
    {
        if (Statx(LinuxCurrentDirectory, path, 0, LinuxInode, out LinuxStatx info) != 0)
        {
            throw DirectoryIdentityError(path);
        }

        if ((info.Mask & LinuxInode) == 0)
        {
            throw new IOException($"The filesystem does not provide an identity for directory '{path}'.");
        }

        ulong device = ((ulong)info.DeviceMajor << 32) | info.DeviceMinor;
        return new(device, info.Inode, 0);
    }

    private static DirectoryIdentity GetMacIdentity(string path)
    {
        MacAttributeList attributes = new()
        {
            BitmapCount = 5,
            CommonAttributes = MacIdentityAttributeMask | MacReturnedAttributes,
        };
        if (GetAttributeList(path, ref attributes, out MacIdentityAttributes info,
            (nuint)Marshal.SizeOf<MacIdentityAttributes>(), MacPackInvalidAttributes) != 0)
        {
            throw DirectoryIdentityError(path);
        }

        if (info.Length < Marshal.SizeOf<MacIdentityAttributes>()
            || (info.ReturnedCommonAttributes & MacIdentityAttributeMask) != MacIdentityAttributeMask)
        {
            throw new IOException($"The filesystem does not provide an identity for directory '{path}'.");
        }

        return new(unchecked((uint)info.Device), info.FileId, 0);
    }

    private static IOException DirectoryIdentityError(string path)
        => new($"Could not read the filesystem identity of directory '{path}'.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int informationClass, out WindowsFileIdInfo info, uint size);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxStatx info);

    [LibraryImport("libc", EntryPoint = "getattrlist", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetAttributeList(
        string path, ref MacAttributeList attributes, out MacIdentityAttributes info, nuint size, nuint options);

    private readonly record struct DirectoryIdentity(ulong Device, ulong FileIdLow, ulong FileIdHigh);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    // The statx ABI is fixed across the supported Linux architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)]
        public uint Mask;

        [FieldOffset(32)]
        public ulong Inode;

        [FieldOffset(136)]
        public uint DeviceMajor;

        [FieldOffset(140)]
        public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacAttributeList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttributes;
        public uint VolumeAttributes;
        public uint DirectoryAttributes;
        public uint FileAttributes;
        public uint ForkAttributes;
    }

    // Darwin packs the returned attributes on four-byte boundaries.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MacIdentityAttributes
    {
        public uint Length;
        public uint ReturnedCommonAttributes;
        public uint ReturnedVolumeAttributes;
        public uint ReturnedDirectoryAttributes;
        public uint ReturnedFileAttributes;
        public uint ReturnedForkAttributes;
        public int Device;
        public ulong FileId;
    }
}
