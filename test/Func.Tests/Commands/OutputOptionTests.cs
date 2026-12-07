// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.Commands;

public sealed class OutputOptionTests
{
    [Theory]
    [InlineData("--output")]
    [InlineData("-o")]
    public void Parse_ExplicitPathBindsWorkingDirectory(string alias)
    {
        OutputOption option = new(new SystemFileSystem());
        Command command = new("generate") { option };
        string path = Path.Combine("projects", "My App");

        ParseResult result = command.Parse([alias, path]);

        result.Errors.Should().BeEmpty();
        CommandDirectory directory = result.GetValue(option)!;
        directory.Directory.FullName.Should().Be(Path.GetFullPath(path));
        directory.WasExplicit.Should().BeTrue();
        directory.OriginalPath.Should().Be(path);
    }

    [Fact]
    public void Parse_OmittedOptionDefaultsToCurrentDirectory()
    {
        OutputOption option = new(new SystemFileSystem());
        Command command = new("generate") { option };

        ParseResult result = command.Parse([]);

        result.Errors.Should().BeEmpty();
        CommandDirectory directory = result.GetValue(option)!;
        directory.Directory.FullName.Should().Be(Environment.CurrentDirectory);
        directory.WasExplicit.Should().BeFalse();
        directory.OriginalPath.Should().BeNull();
    }

    [Theory]
    [InlineData("--output", "")]
    [InlineData("-o", " ")]
    public void Parse_EmptyPathIsRejected(string alias, string path)
    {
        OutputOption option = new(new SystemFileSystem());
        Command command = new("generate") { option };

        ParseResult result = command.Parse([alias, path]);

        result.Errors.Should().Contain(error => error.Message == "The output directory cannot be empty.");
    }

    [Theory]
    [InlineData("--output")]
    [InlineData("-o")]
    public void Parse_MissingPathIsRejected(string alias)
    {
        OutputOption option = new(new SystemFileSystem());
        Command command = new("generate") { option };

        ParseResult result = command.Parse([alias]);

        result.Errors.Should().NotBeEmpty();
    }
}
