// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads.DotNet.Templates;
using TestFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests.Templates;

public sealed class ProjectFileLocatorTests
{
    private readonly TestFileSystem _fileSystem = new();
    private readonly IDirectory _root;
    private readonly ProjectFileLocator _locator = new();

    public ProjectFileLocatorTests() => _root = _fileSystem.AddDirectory("root");

    [Fact]
    public void FindProjectFilesAtOrAbove_NearestDirectoryWins_SortedOrdinally()
    {
        IDirectory nested = _fileSystem.AddDirectory(Path.Combine(_root.FullName, "src", "app"));
        Touch(_root, "Root.csproj");
        Touch(nested, "b.csproj", "B.fsproj", "Program.cs", "notes.projx");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(nested, new HashSet<string>());

        result.Select(file => file.FullName).Should().Equal(
            Path.Combine(nested.FullName, "B.fsproj"), Path.Combine(nested.FullName, "b.csproj"));
    }

    [Fact]
    public void FindProjectFilesAtOrAbove_FilteredOut_ContinuesToParent()
    {
        IDirectory nested = _fileSystem.AddDirectory(Path.Combine(_root.FullName, "app"));
        Touch(_root, "Root.csproj");
        Touch(nested, "App.fsproj");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(
            nested, new HashSet<string>(StringComparer.Ordinal) { ".csproj" });

        result.Select(file => file.FullName).Should().Equal(Path.Combine(_root.FullName, "Root.csproj"));
    }

    [Fact]
    public void FindProjectFilesAtOrAbove_MissingStartDirectory_SearchesExistingAncestors()
    {
        Touch(_root, "Root.csproj");

        IReadOnlyList<IFile> result = _locator.FindProjectFilesAtOrAbove(
            _root.GetDirectory(Path.Combine("missing", "deeper")), new HashSet<string>());

        result.Select(file => file.FullName).Should().Equal(Path.Combine(_root.FullName, "Root.csproj"));
    }

    private void Touch(IDirectory directory, params string[] names)
    {
        foreach (string name in names)
        {
            _fileSystem.AddEmptyFile(Path.Combine(directory.FullName, name));
        }
    }
}