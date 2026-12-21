// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class HostSecretsDirectoryInitializerTests : IDisposable
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("func-host-secrets-init-");
    private readonly HostSecretsDirectoryInitializer _initializer = new();

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(false, "files")]
    [InlineData(false, null)]
    public void EnsureCreatedIfRequired_SecretsDisabled_DoesNotCreateDirectory(bool secretsEnabled, string? storageType)
    {
        string path = GetSecretsPath();

        _initializer.EnsureCreatedIfRequired(path, secretsEnabled, storageType);

        Directory.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData("kubernetes")]
    [InlineData("containerapps")]
    public void EnsureCreatedIfRequired_RemoteBackend_DoesNotCreateDirectory(string storageType)
    {
        string path = GetSecretsPath();

        _initializer.EnsureCreatedIfRequired(path, secretsEnabled: true, storageType);

        Directory.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData("files")]
    [InlineData("keyvault")]
    [InlineData(null)]
    public void EnsureCreatedIfRequired_LocalFilesRequired_CreatesDirectory(string? storageType)
    {
        string path = GetSecretsPath();

        _initializer.EnsureCreatedIfRequired(path, secretsEnabled: true, storageType);

        Directory.Exists(path).Should().BeTrue();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void EnsureCreatedIfRequired_OnUnix_RestrictsAppAndSentinelParent()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        string path = GetSecretsPath();

        _initializer.EnsureCreatedIfRequired(path, secretsEnabled: true, storageType: "files");

        File.GetUnixFileMode(path).Should().Be(UserOnly);
        File.GetUnixFileMode(Path.GetDirectoryName(path)!).Should().Be(UserOnly);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void EnsureCreatedIfRequired_OnUnix_PreservesOwnerPermissionsAndRemovesOthers()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        string path = GetSecretsPath();
        Directory.CreateDirectory(path);
        string parentPath = Path.GetDirectoryName(path)!;
        File.SetUnixFileMode(parentPath, UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead);

        _initializer.EnsureCreatedIfRequired(path, secretsEnabled: true, storageType: "files");

        File.GetUnixFileMode(parentPath).Should().Be(UserOnly);
        File.GetUnixFileMode(path).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private string GetSecretsPath() => Path.Combine(_root.FullName, "host", "secrets", "app");
}
