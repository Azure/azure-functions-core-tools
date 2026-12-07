// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.Commands;

public class CommandDirectoryTests : IDisposable
{
    private readonly string _tempDir;

    public CommandDirectoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-loc-{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void FromCurrentDirectory_IsNotExplicit()
    {
        var workingDirectory = CommandDirectory.FromCurrentDirectory(new SystemFileSystem());

        workingDirectory.WasExplicit.Should().BeFalse();
        workingDirectory.Directory.FullName.Should().Be(Directory.GetCurrentDirectory());
    }

    [Fact]
    public void FromExplicitPath_PreservesRequestedPathAndIsExplicit()
    {
        var workingDirectory = CommandDirectory.FromExplicitPath(_tempDir, new SystemFileSystem());

        workingDirectory.WasExplicit.Should().BeTrue();
        workingDirectory.Directory.FullName.Should().Be(_tempDir);
        workingDirectory.DisplayPath.Should().Be(_tempDir);
    }

    [Fact]
    public void Exists_ReflectsDirectoryState()
    {
        CommandDirectory workingDirectory = new(new SystemFileSystem().GetDirectory(_tempDir), wasExplicit: false);
        workingDirectory.Exists.Should().BeFalse();

        Directory.CreateDirectory(_tempDir);
        workingDirectory.Exists.Should().BeTrue();
    }
}
