// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.InteropServices;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests.Templates.AddReference;

public sealed partial class PythonUnixManifestPermissionsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("python-unix-permissions-");
    private readonly PythonUnixManifestPermissions _permissions = new();

    [Fact]
    public void EnsureCanReplace_OrdinaryFilesWithMatchingOwnerAndGroup_AllowsReplacement()
    {
        RequireLinuxOrMacOS();
        IFile original = CreateFile("requirements.txt");
        IFile staged = CreateFile("staged.txt");

        _permissions.EnsureCanReplace(original, staged);
    }

    [Fact]
    public void EnsureCanReplace_Windows_DoesNotProbeUnixMetadata()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows uses its own replacement mechanism.");

        _permissions.EnsureCanReplace(FileAt("missing-original.txt"), FileAt("missing-stage.txt"));
    }

    [Fact]
    public void EnsureCanReplace_NullFile_RejectsInvalidArgument()
    {
        IFile file = FileAt("requirements.txt");

        Assert.Throws<ArgumentNullException>("original", () => _permissions.EnsureCanReplace(null!, file));
        Assert.Throws<ArgumentNullException>("staged", () => _permissions.EnsureCanReplace(file, null!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureCanReplace_MissingFile_Refuses(bool originalIsMissing)
    {
        RequireLinuxOrMacOS();
        IFile original = originalIsMissing ? FileAt("requirements.txt") : CreateFile("requirements.txt");
        IFile staged = originalIsMissing ? CreateFile("staged.txt") : FileAt("staged.txt");

        AssertRefuses(original, staged, "could not be verified");
    }

    [Fact]
    public void EnsureCanReplace_Symlink_RefusesWithoutFollowingIt()
    {
        RequireLinuxOrMacOS();
        IFile original = CreateFile("requirements.txt");
        IFile staged = FileAt("staged.txt");
        File.CreateSymbolicLink(staged.FullName, original.FullName);

        Action act = () => _permissions.EnsureCanReplace(original, staged);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage("*not a regular file*");
    }

    [Fact]
    public void EnsureRegularFile_NamedPipe_Refuses()
    {
        RequireLinuxOrMacOS();
        IFile target = FileAt("requirements.txt");
        Assert.Equal(0, MakeFifo(target.FullName, 0x180)); // 0600

        Action act = () => _permissions.EnsureRegularFile(target);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage("*not a regular file*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureCanReplace_ExtendedAttributeOnEitherFile_Refuses(bool setOnOriginal)
    {
        RequireLinuxOrMacOS();
        IFile original = CreateFile("requirements.txt");
        IFile staged = CreateFile("staged.txt");
        string path = (setOnOriginal ? original : staged).FullName;

        byte[] value = [1];
        int result = OperatingSystem.IsLinux()
            ? SetLinuxExtendedAttribute(path, "user.func-access-test", value, (nuint)value.Length, 0)
            : SetMacExtendedAttribute(path, "com.azure.func-access-test", value, (nuint)value.Length, 0, 0);
        Assert.Equal(0, result);

        AssertRefuses(original, staged, "extended attributes");
    }

    [Fact]
    public void EnsureCanReplace_LinuxPosixAcl_Refuses()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux POSIX ACL xattr.");
        IFile original = CreateFile("requirements.txt");
        IFile staged = CreateFile("staged.txt");

        // Linux POSIX ACL xattr v2: owner, named user, owning group, mask, others.
        byte[] acl =
        [
            2, 0, 0, 0,
            1, 0, 6, 0, 255, 255, 255, 255,
            2, 0, 4, 0, 57, 48, 0, 0,
            4, 0, 4, 0, 255, 255, 255, 255,
            16, 0, 4, 0, 255, 255, 255, 255,
            32, 0, 0, 0, 255, 255, 255, 255,
        ];
        Assert.Equal(0, SetLinuxExtendedAttribute(original.FullName, "system.posix_acl_access", acl, (nuint)acl.Length, 0));

        AssertRefuses(original, staged, "extended attributes");
    }

    [Fact]
    public void EnsureCanReplace_MacAcl_Refuses()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS extended ACL.");
        IFile original = CreateFile("requirements.txt");
        IFile staged = CreateFile("staged.txt");

        const int ExtendedAcl = 0x100;
        const string DenyEveryoneWrite = "!#acl 1\ngroup:ABCDEFAB-CDEF-ABCD-EFAB-CDEF0000000C:::deny:write\n";
        nint acl = MacAclFromText(DenyEveryoneWrite);
        Assert.NotEqual(0, acl);
        try
        {
            Assert.Equal(0, SetMacAcl(original.FullName, ExtendedAcl, acl));
        }
        finally
        {
            FreeMacAcl(acl);
        }

        AssertRefuses(original, staged, "custom ACL");
    }

    [Theory]
    [InlineData(65534U, uint.MaxValue)]
    [InlineData(uint.MaxValue, 65534U)]
    public void EnsureCanReplace_DifferentLinuxOwnerOrGroup_Refuses(uint owner, uint group)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && GetEffectiveUserId() == 0, "Requires Linux root to change ownership.");
        IFile original = CreateFile("requirements.txt");
        IFile staged = CreateFile("staged.txt");
        Assert.Equal(0, ChangeOwner(staged.FullName, owner, group));

        AssertRefuses(original, staged, "the owner or group would change");
    }

    public void Dispose() => _root.Delete(recursive: true);

    [LibraryImport("libc", EntryPoint = "setxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetLinuxExtendedAttribute(string path, string name, byte[] value, nuint size, int flags);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "setxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetMacExtendedAttribute(string path, string name, byte[] value, nuint size, uint position, int options);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "acl_from_text", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint MacAclFromText(string text);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "acl_set_file", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetMacAcl(string path, int type, nint acl);

    [LibraryImport("libSystem.B.dylib", EntryPoint = "acl_free")]
    private static partial int FreeMacAcl(nint acl);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();

    [LibraryImport("libc", EntryPoint = "chown", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ChangeOwner(string path, uint owner, uint group);

    [LibraryImport("libc", EntryPoint = "mkfifo", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeFifo(string path, ushort mode);

    private static void RequireLinuxOrMacOS() =>
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Linux and macOS access metadata.");

    private IFile FileAt(string name)
    {
        IFile file = Substitute.For<IFile>();
        file.FullName.Returns(Path.Combine(_root.FullName, name));
        return file;
    }

    private IFile CreateFile(string name)
    {
        IFile file = FileAt(name);
        File.WriteAllText(file.FullName, "azure-functions\n");
        return file;
    }

    private void AssertRefuses(IFile original, IFile staged, string reason)
    {
        PythonDependencyManifestException failure = Assert.Throws<PythonDependencyManifestException>(() => _permissions.EnsureCanReplace(original, staged));
        Assert.Contains(original.FullName, failure.Message);
        Assert.Contains(reason, failure.Message);
        Assert.Contains("manually", failure.Message);
    }
}
