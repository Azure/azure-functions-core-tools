// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Configuration;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Commands.Start.Host;

public sealed class HostSecretsDirectoryTests : IDisposable
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("func-host-secrets-");
    private readonly HostSecretsDirectory _secrets;

    public HostSecretsDirectoryTests()
    {
        _secrets = new(new CliConfigurationPathsOptions(_home.FullName), new SystemFileSystem());
    }

    public void Dispose() => _home.Delete(recursive: true);

    [Fact]
    public void EnsureCreated_CreatesPerAppFolderUnderCliHome()
    {
        string projectPath = Path.Combine(_home.FullName, "projects", "app");

        string path = _secrets.EnsureCreated(projectPath);

        path.Should().Be(Path.Combine(_home.FullName, "host", "secrets", HostSecretsDirectory.GetAppKey(projectPath)));
        Directory.Exists(path).Should().BeTrue();
    }

    [Fact]
    public void EnsureCreated_SameProject_ReturnsSameFolder()
    {
        string projectPath = Path.Combine(_home.FullName, "projects", "app");

        string first = _secrets.EnsureCreated(projectPath);
        string second = _secrets.EnsureCreated(projectPath + Path.DirectorySeparatorChar);

        second.Should().Be(first);
    }

    [Fact]
    public void EnsureCreated_DifferentProjects_ReturnDifferentFolders()
    {
        string first = _secrets.EnsureCreated(Path.Combine(_home.FullName, "projects", "app1"));
        string second = _secrets.EnsureCreated(Path.Combine(_home.FullName, "projects", "app2"));

        second.Should().NotBe(first);
    }

    [Fact]
    public void GetAppKey_OnWindows_IgnoresCase()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Paths are case-sensitive on this platform.");
        }

        HostSecretsDirectory.GetAppKey(@"C:\Projects\App").Should().Be(HostSecretsDirectory.GetAppKey(@"c:\projects\app"));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void EnsureCreated_OnUnix_CreatesUserOnlyFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        string path = _secrets.EnsureCreated(Path.Combine(_home.FullName, "projects", "app"));

        File.GetUnixFileMode(path).Should().Be(UserOnly);
        File.GetUnixFileMode(Path.GetDirectoryName(path)!).Should().Be(UserOnly);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void EnsureCreated_OnUnix_TightensExistingFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes are not supported on Windows.");
        }

        const UnixFileMode Shared = UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string projectPath = Path.Combine(_home.FullName, "projects", "app");
        string expected = Path.Combine(_home.FullName, "host", "secrets", HostSecretsDirectory.GetAppKey(projectPath));
        Directory.CreateDirectory(expected);
        File.SetUnixFileMode(expected, Shared);
        File.SetUnixFileMode(Path.GetDirectoryName(expected)!, Shared);

        string path = _secrets.EnsureCreated(projectPath);

        File.GetUnixFileMode(path).Should().Be(UserOnly);
        File.GetUnixFileMode(Path.GetDirectoryName(path)!).Should().Be(UserOnly);
    }
}
