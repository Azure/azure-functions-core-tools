// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests;

public class DotnetPathResolverTests
{
    private static readonly string _executableName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    private static readonly string _root = Path.GetFullPath(Path.DirectorySeparatorChar.ToString());

    [Fact]
    public void TryResolveExecutable_AbsolutePath_FindsExistingExecutable()
    {
        string processPath = Environment.ProcessPath!;

        bool found = Environment.TryResolveExecutable(processPath, out string? resolvedPath);

        found.Should().BeTrue();
        resolvedPath.Should().Be(Path.GetFullPath(processPath));
    }

    [Fact]
    public void TryResolveExecutable_PathSearch_FindsFirstExistingExecutable()
    {
        string host = Path.Combine(_root, "sdk", _executableName);
        string path = string.Join(Path.PathSeparator, Path.Combine(_root, "missing"), Path.GetDirectoryName(host));

        bool found = Environment.TryResolveExecutable(_executableName, path, candidate => candidate == host, out string? resolvedPath);

        found.Should().BeTrue();
        resolvedPath.Should().Be(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryResolveExecutable_NameWithoutExtension_DoesNotAppendExe(bool useAbsolutePath)
    {
        string host = Path.Combine(_root, "sdk", "dotnet.exe");
        string? directory = Path.GetDirectoryName(host);
        string name = useAbsolutePath ? Path.Combine(directory!, "dotnet") : "dotnet";

        bool found = Environment.TryResolveExecutable(name, directory, candidate => candidate == host, out string? resolvedPath);

        found.Should().BeFalse();
        resolvedPath.Should().BeNull();
    }

    [Fact]
    public void Resolve_GlobalToolWithHostOnlyOnPath_ReturnsHost()
    {
        string host = Path.Combine(_root, "usr", "bin", _executableName);
        TestResolver resolver = new();
        resolver.ProcessPath = Path.Combine(_root, "home", "user", ".dotnet", "tools", "azfunc");
        resolver.Variables["PATH"] = Path.GetDirectoryName(host);
        resolver.Files.Add(host);

        resolver.Resolve().Should().Be(host);
    }

    [Theory]
    [InlineData("host")]
    [InlineData("process")]
    [InlineData("root")]
    [InlineData("default")]
    public void Resolve_ExistingHostSource_TakesPrecedenceOverPath(string source)
    {
        string preferred = Path.Combine(_root, "preferred", _executableName);
        string fallback = Path.Combine(_root, "fallback", _executableName);
        TestResolver resolver = new();
        resolver.Variables["PATH"] = Path.GetDirectoryName(fallback);
        resolver.Files.UnionWith([preferred, fallback]);
        switch (source)
        {
            case "host":
                resolver.Variables["DOTNET_HOST_PATH"] = preferred;
                break;
            case "process":
                resolver.ProcessPath = preferred;
                break;
            case "root":
                resolver.Variables["DOTNET_ROOT"] = Path.GetDirectoryName(preferred);
                break;
            case "default":
                resolver.DefaultPaths = [preferred];
                break;
        }

        resolver.Resolve().Should().Be(preferred);
    }

    [Fact]
    public void Resolve_PathContainsMissingAndQuotedDirectories_ReturnsFirstExistingHost()
    {
        string first = Path.Combine(_root, "first sdk", _executableName);
        string second = Path.Combine(_root, "second", _executableName);
        TestResolver resolver = new();
        resolver.Variables["DOTNET_HOST_PATH"] = Path.Combine(_root, "missing", _executableName);
        resolver.Variables["PATH"] = string.Join(
            Path.PathSeparator, string.Empty, Path.Combine(_root, "missing"), $"\"{Path.GetDirectoryName(first)}\"", Path.GetDirectoryName(second));
        resolver.Files.UnionWith([first, second]);

        resolver.Resolve().Should().Be(first);
    }

    [Fact]
    public void Resolve_PathContainsRelativeDirectory_DoesNotUseLocalHost()
    {
        TestResolver resolver = new();
        resolver.Variables["PATH"] = "local";
        resolver.Files.Add(Path.Combine("local", _executableName));

        FluentActions.Invoking(resolver.Resolve).Should().Throw<GracefulException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    public void Resolve_NoHostFound_ThrowsUserError(string? path)
    {
        TestResolver resolver = new();
        resolver.Variables["PATH"] = path;

        FluentActions.Invoking(resolver.Resolve).Should().Throw<GracefulException>()
            .WithMessage("*Could not locate the dotnet host*");
    }

    [Fact]
    public void Resolve_AfterSuccessfulLookup_CachesPath()
    {
        string host = Path.Combine(_root, "sdk", _executableName);
        TestResolver resolver = new();
        resolver.Variables["PATH"] = Path.GetDirectoryName(host);
        resolver.Files.Add(host);
        resolver.Resolve().Should().Be(host);
        resolver.Variables.Clear();
        resolver.Files.Clear();

        resolver.Resolve().Should().Be(host);
    }

    private sealed class TestResolver : DotnetPathResolver
    {
        public Dictionary<string, string?> Variables { get; } = [];

        public HashSet<string> Files { get; } = [];

        public string? ProcessPath { get; set; }

        public IReadOnlyList<string> DefaultPaths { get; set; } = [];

        protected override string? GetEnvironmentVariable(string name) => Variables.GetValueOrDefault(name);

        protected override string? GetProcessPath() => ProcessPath;

        protected override bool FileExists(string path) => Files.Contains(path);

        protected override IReadOnlyList<string> GetDefaultInstallPaths() => DefaultPaths;
    }
}
