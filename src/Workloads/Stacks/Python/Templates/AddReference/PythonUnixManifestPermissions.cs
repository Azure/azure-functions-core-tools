// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.InteropServices;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal interface IPythonUnixManifestPermissions
{
    public void EnsureRegularFile(IFile file);

    public void EnsureCanReplace(IFile original, IFile staged);
}

internal sealed partial class PythonUnixManifestPermissions : IPythonUnixManifestPermissions
{
    private const int AtCurrentWorkingDirectory = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint LinuxRequiredAttributes = 0x0001 | 0x0008 | 0x0010; // STATX_TYPE, STATX_UID, STATX_GID
    private const ushort LinuxFileTypeMask = 0xf000;
    private const ushort LinuxRegularFile = 0x8000;
    private const ulong LinuxAccessFlags = 0x0010 | 0x0020 | 0x0800 | 0x100000; // Immutable, append-only, encrypted, verity.

    private const uint MacReturnedAttributes = 0x80000000;
    private const uint MacExtendedSecurity = 0x00400000;
    private const uint MacRequiredAttributes = MacReturnedAttributes | 0x00000008 | 0x00008000 | 0x00010000 | 0x00040000; // Type, UID, GID, flags.
    private const uint MacRegularFile = 1; // VREG
    private const int MacFixedAttributeSize = 40;
    private const uint MacAttributeOptions = 0x00000001 | 0x00000004; // FSOPT_NOFOLLOW | FSOPT_REPORT_FULLSIZE
    private const int MacListAttributesNoFollow = 1;

    public void EnsureRegularFile(IFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!OperatingSystem.IsWindows())
        {
            _ = ReadAccessMetadata(file.FullName, file.FullName, checkExtendedAttributes: false);
        }
    }

    public void EnsureCanReplace(IFile original, IFile staged)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(staged);

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string manifest = original.FullName;
        FileAccessMetadata current = ReadAccessMetadata(manifest, manifest);
        FileAccessMetadata replacement = ReadAccessMetadata(staged.FullName, manifest);
        if (current.Owner != replacement.Owner || current.Group != replacement.Group)
        {
            throw Refuse(manifest, "the owner or group would change");
        }

        if (current.AccessFlags != replacement.AccessFlags)
        {
            throw Refuse(manifest, "file access flags would change");
        }
    }

    private static FileAccessMetadata ReadAccessMetadata(string path, string manifest, bool checkExtendedAttributes = true)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0'))
        {
            throw Refuse(manifest, "file access metadata could not be verified");
        }

        try
        {
            if (OperatingSystem.IsLinux())
            {
                return ReadLinuxAccessMetadata(path, manifest, checkExtendedAttributes);
            }

            if (OperatingSystem.IsMacOS())
            {
                return ReadMacAccessMetadata(path, manifest, checkExtendedAttributes);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw Refuse(manifest, "native access metadata could not be verified");
        }

        throw Refuse(manifest, "file access metadata cannot be verified on this platform");
    }

    private static FileAccessMetadata ReadLinuxAccessMetadata(string path, string manifest, bool checkExtendedAttributes)
    {
        if (Statx(AtCurrentWorkingDirectory, path, AtSymlinkNoFollow, LinuxRequiredAttributes, out LinuxStat stat) != 0
            || (stat.Mask & LinuxRequiredAttributes) != LinuxRequiredAttributes)
        {
            throw Refuse(manifest, "file type, owner, or group could not be verified");
        }

        if ((stat.Mode & LinuxFileTypeMask) != LinuxRegularFile)
        {
            throw NonRegularFile(path);
        }

        if (checkExtendedAttributes)
        {
            EnsureNoExtendedAttributes(LinuxListExtendedAttributes(path, 0, 0), manifest);
        }

        return new(stat.Owner, stat.Group, stat.Attributes & LinuxAccessFlags);
    }

    private static FileAccessMetadata ReadMacAccessMetadata(string path, string manifest, bool checkExtendedAttributes)
    {
        MacAttributeList request = new()
        {
            BitmapCount = 5,
            Common = checkExtendedAttributes ? MacRequiredAttributes | MacExtendedSecurity : MacRequiredAttributes,
        };
        if (GetAttributeList(path, in request, out MacFileAttributes attributes, MacFixedAttributeSize, MacAttributeOptions) != 0
            || (attributes.Common & MacRequiredAttributes) != MacRequiredAttributes)
        {
            throw Refuse(manifest, "file type, owner, group, or access flags could not be verified");
        }

        if (attributes.Type != MacRegularFile)
        {
            throw NonRegularFile(path);
        }

        if (!checkExtendedAttributes)
        {
            return new(attributes.Owner, attributes.Group, attributes.Flags);
        }

        // Darwin only returns ATTR_CMN_EXTENDED_SECURITY when the file has an ACL.
        // We need its presence bit, not the variable-length ACL payload.
        if ((attributes.Common & MacExtendedSecurity) != 0)
        {
            throw Refuse(manifest, "the original or staged file has a custom ACL");
        }

        if (attributes.Length != MacFixedAttributeSize)
        {
            throw Refuse(manifest, "the ACL could not be verified");
        }

        EnsureNoExtendedAttributes(MacListExtendedAttributes(path, 0, 0, MacListAttributesNoFollow), manifest);
        return new(attributes.Owner, attributes.Group, attributes.Flags);
    }

    private static void EnsureNoExtendedAttributes(nint attributeListSize, string manifest)
    {
        if (attributeListSize < 0)
        {
            throw Refuse(manifest, "ACLs or extended attributes could not be verified");
        }

        if (attributeListSize > 0)
        {
            // These may encode access controls (including Linux ACLs). An empty list is
            // required rather than assuming any filesystem-specific attribute is harmless.
            throw Refuse(manifest, "the original or staged file has extended attributes that may affect access");
        }
    }

    private static PythonDependencyManifestException Refuse(string manifest, string reason) =>
        new($"Cannot safely replace '{manifest}' because {reason}. Edit the dependency declaration in the existing file manually to preserve its access permissions.");

    private static PythonDependencyManifestException NonRegularFile(string path) =>
        new($"'{path}' is not a regular file. Use a regular project manifest.");

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxStat stat);

    [LibraryImport("libc", EntryPoint = "llistxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint LinuxListExtendedAttributes(string path, nint buffer, nuint size);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "getattrlist", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetAttributeList(string path, in MacAttributeList list, out MacFileAttributes buffer, nuint size, nuint options);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "listxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint MacListExtendedAttributes(string path, nint buffer, nuint size, int options);

    // Linux struct statx is a stable 256-byte UAPI structure on all supported architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)]
        public uint Mask;
        [FieldOffset(8)]
        public ulong Attributes;
        [FieldOffset(20)]
        public uint Owner;
        [FieldOffset(24)]
        public uint Group;
        [FieldOffset(28)]
        public ushort Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacAttributeList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint Common;
        public uint Volume;
        public uint Directory;
        public uint File;
        public uint Fork;
    }

    // Darwin packs the length and returned bitmap first, then the requested fixed attributes.
    [StructLayout(LayoutKind.Explicit, Size = MacFixedAttributeSize)]
    private struct MacFileAttributes
    {
        [FieldOffset(0)]
        public uint Length;
        [FieldOffset(4)]
        public uint Common;
        [FieldOffset(24)]
        public uint Type;
        [FieldOffset(28)]
        public uint Owner;
        [FieldOffset(32)]
        public uint Group;
        [FieldOffset(36)]
        public uint Flags;
    }

    private readonly record struct FileAccessMetadata(uint Owner, uint Group, ulong AccessFlags);
}
