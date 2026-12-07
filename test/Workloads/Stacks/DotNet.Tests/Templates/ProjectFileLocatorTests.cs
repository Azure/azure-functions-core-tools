// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.DotNet.Templates;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.TestHelpers.Common.IO;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests.Templates;

public sealed class ProjectFileLocatorTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-locator-" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly ProjectFileLocator _locator;

    public ProjectFileLocatorTests()
    {
        _fileSystem.AddDirectory(_root);
        _locator = new();
    }

    [Fact]
    public void FindProjectFilesAtOrAbove_NearestDirectoryWins_SortedOrdinally()
    {
        string nested = Path.Combine(_root, "src", "app");
        _fileSystem.AddDirectory(nested);
        Touch(_root, "Root.csproj");
        Touch(nested, "b.csproj", "B.fsproj", "Program.cs", "notes.projx");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(
            _fileSystem.GetDirectory(nested), new HashSet<string>());

        result.Select(file => file.FullName).Should().Equal(
            Path.Combine(nested, "B.fsproj"), Path.Combine(nested, "b.csproj"));
    }

    [Fact]
    public void FindProjectFilesAtOrAbove_FilteredOut_ContinuesToParent()
    {
        string nested = Path.Combine(_root, "app");
        _fileSystem.AddDirectory(nested);
        Touch(_root, "Root.csproj");
        Touch(nested, "App.fsproj");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(
            _fileSystem.GetDirectory(nested), new HashSet<string>(StringComparer.Ordinal) { ".csproj" });

        result.Select(file => file.FullName).Should().Equal(Path.Combine(_root, "Root.csproj"));
    }

    [Fact]
    public void FindProjectFilesAtOrAbove_MissingStartDirectory_SearchesExistingAncestors()
    {
        Touch(_root, "Root.csproj");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(
            _fileSystem.GetDirectory(Path.Combine(_root, "missing", "deeper")), new HashSet<string>());

        result.Select(file => file.FullName).Should().Equal(Path.Combine(_root, "Root.csproj"));
    }

    private void Touch(string directory, params string[] names)
    {
        foreach (string name in names)
        {
            _fileSystem.AddEmptyFile(Path.Combine(directory, name));
        }
    }
}
