// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.Commands.Templating;

public sealed class TemplateCommandTests
{
    [Theory]
    [InlineData("--output", false)]
    [InlineData("-o", true)]
    public void Parse_InheritedNameAndOutputPreserveTemplateOptions(string outputOption, bool optionsFirst)
    {
        StubTemplateCommand command = new();
        RootCommand root = [command];
        string output = Path.Combine("projects", "App");
        string[] arguments = optionsFirst
            ? ["generate", outputOption, output, "custom", "--framework", "net11.0"]
            : ["generate", "custom", "--framework", "net11.0", outputOption, output];

        ParseResult result = Parser.Parse(root, arguments);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.TemplateArgument).Should().Be("custom");
        CommandDirectory directory = result.GetValue(command.OutputOption)!;
        directory.Directory.FullName.Should().Be(Path.GetFullPath(output));
        directory.WasExplicit.Should().BeTrue();
        directory.OriginalPath.Should().Be(output);
        TemplateCommand.GetTemplateTokens(result, []).Should().Equal("--framework", "net11.0");
    }

    [Fact]
    public void Parse_NoNameOrOutputUsesCurrentDirectoryAndPreservesTemplateOptions()
    {
        StubTemplateCommand command = new();
        RootCommand root = [command];

        ParseResult result = Parser.Parse(root, ["generate", "--framework", "net11.0"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.TemplateArgument).Should().BeNull();
        CommandDirectory directory = result.GetValue(command.OutputOption)!;
        directory.Directory.FullName.Should().Be(Environment.CurrentDirectory);
        directory.WasExplicit.Should().BeFalse();
        directory.OriginalPath.Should().BeNull();
        TemplateCommand.GetTemplateTokens(result, []).Should().Equal("--framework", "net11.0");
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(null, " ")]
    [InlineData("--output", "")]
    [InlineData("-o", " ")]
    public void Parse_EmptyNameOrOutputIsRejected(string? option, string value)
    {
        StubTemplateCommand command = new();
        RootCommand root = [command];
        string[] arguments = option is null ? ["generate", value] : ["generate", option, value];

        ParseResult result = Parser.Parse(root, arguments);

        result.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("--overwrite=invalid")]
    [InlineData("--overwrite:invalid")]
    public void Parse_InvalidInlineBooleanValueIsNotATemplateName(string argument)
    {
        StubTemplateCommand command = new();
        command.Options.Add(new Option<bool>("--overwrite"));
        RootCommand root = [command];

        Action parse = () => Parser.Parse(root, ["generate", argument]);

        parse.Should().ThrowExactly<CommandParsingException>()
            .WithMessage("Invalid value 'invalid' for option '--overwrite'. Expected 'true' or 'false'.");
    }

    [Fact]
    public void Parse_BooleanOptionCanPrecedeTemplateName()
    {
        StubTemplateCommand command = new();
        Option<bool> overwrite = new("--overwrite");
        command.Options.Add(overwrite);
        RootCommand root = [command];

        ParseResult result = Parser.Parse(root, ["generate", "--overwrite", "custom"]);

        result.Errors.Should().BeEmpty();
        result.GetValue(command.TemplateArgument).Should().Be("custom");
        result.GetValue(overwrite).Should().BeTrue();
    }

    private sealed class StubTemplateCommand()
        : TemplateCommand("generate", "Generate files from a template.", new SystemFileSystem())
    {
    }
}
