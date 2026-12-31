// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;

namespace Azure.Functions.Cli.Tests.Commands;

public class JsonOutputAdvisoryTests
{
    private readonly TestInteractionService _interaction = new();

    [Theory]
    [InlineData(true, "profile", "list", "--format", "json")]
    [InlineData(true, "workload", "list", "--format=JSON")]
    [InlineData(true, "workload", "search", "--format", "json")]
    [InlineData(false, "profile", "list")]
    [InlineData(false, "workload", "list", "--format", "default")]
    [InlineData(false, "workload", "search", "--format", "default")]
    [InlineData(false, "workload", "list", "--format")]
    [InlineData(false, "workload", "search", "--format=json", "--format=default")]
    public void JsonFormat_SuppressesAdvisories(bool expected, params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);
        ParseResult parsed = root.Parse(args, new ParserConfiguration { EnablePosixBundling = false });
        var command = (FuncCliCommand)parsed.CommandResult.Command;

        command.WritesJsonOutput(parsed).Should().Be(expected);
        command.SuppressAdvisories(parsed).Should().Be(expected);
        command.ReservesStandardOutput(parsed).Should().Be(expected);
    }
}
