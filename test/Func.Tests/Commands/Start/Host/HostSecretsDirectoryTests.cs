// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Configuration;

namespace Azure.Functions.Cli.Tests.Commands.Start.Host;

public sealed class HostSecretsDirectoryTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("func-host-secrets-");
    private readonly HostSecretsDirectory _secrets;

    public HostSecretsDirectoryTests()
    {
        _secrets = new(new CliConfigurationPathsOptions(_home.FullName));
    }

    public void Dispose() => _home.Delete(recursive: true);

    [Fact]
    public void GetPath_ReturnsPerAppFolderUnderCliHomeWithoutCreatingIt()
    {
        string projectPath = Path.Combine(_home.FullName, "projects", "app");

        string path = _secrets.GetPath(projectPath);

        path.Should().Be(Path.Combine(_home.FullName, "host", "secrets", HostSecretsDirectory.GetAppKey(projectPath)));
        Directory.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void GetPath_SameProject_ReturnsSameFolder()
    {
        string projectPath = Path.Combine(_home.FullName, "projects", "app");

        string first = _secrets.GetPath(projectPath);
        string second = _secrets.GetPath(projectPath + Path.DirectorySeparatorChar);

        second.Should().Be(first);
    }

    [Fact]
    public void GetPath_DifferentProjects_ReturnDifferentFolders()
    {
        string first = _secrets.GetPath(Path.Combine(_home.FullName, "projects", "app1"));
        string second = _secrets.GetPath(Path.Combine(_home.FullName, "projects", "app2"));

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
}
