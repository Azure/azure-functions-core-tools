// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Console;

namespace Azure.Functions.Cli.Tests.Console;

public sealed class DiagnosticUrlRedactorTests
{
    [Theory]
    [InlineData(
        "Failed at https://user:password@feed.test/index.json?token=secret#fragment.",
        "Failed at https://feed.test/index.json.")]
    [InlineData(
        "See https://feed.test/a?token=first and https://user:password@other.test/b#secret.",
        "See https://feed.test/a and https://other.test/b.")]
    [InlineData(
        "Failed at https://feed.test/index?token=prefix'private-token.",
        "Failed at https://feed.test/index.")]
    [InlineData(
        "Cannot reach 'https://reader:pa'ss@feed.test/index'.",
        "Cannot reach 'https://feed.test/index'.")]
    [InlineData(
        "Cannot reach 'https://feed.test/index?token=prefix'private-token'.",
        "Cannot reach 'https://feed.test/index'.")]
    [InlineData(
        "See 'https://aka.ms/help' or https://example.test/what's-new.",
        "See 'https://aka.ms/help' or https://example.test/what's-new.")]
    public void RedactText_RemovesSensitiveUrlParts(string input, string expected)
    {
        string redacted = DiagnosticUrlRedactor.RedactText(input);

        redacted.Should().Be(expected);
    }

    [Fact]
    public void RedactText_MalformedUrl_DoesNotExposeCandidate()
    {
        string redacted = DiagnosticUrlRedactor.RedactText(
            "Could not read https://user:secret@[invalid-host/path?token=private.");

        redacted.Should().Be("Could not read [unparseable URL].");
        redacted.Should().NotContain("secret").And.NotContain("private");
    }

    [Fact]
    public void RedactException_RedactsNestedAndAggregateExceptionDetails()
    {
        AggregateException exception = new(
            "Download failed at https://feed.test/index?token=outer",
            new IOException("Mirror failed at https://user:secret@mirror.test/index#fragment"));

        Exception redacted = DiagnosticUrlRedactor.RedactException(exception);

        redacted.ToString().Should().Contain("AggregateException")
            .And.Contain("IOException")
            .And.Contain("https://feed.test/index")
            .And.Contain("https://mirror.test/index")
            .And.NotContain("outer")
            .And.NotContain("secret")
            .And.NotContain("fragment");
    }

    [Fact]
    public void RedactException_NullException_Throws()
    {
        Action act = () => DiagnosticUrlRedactor.RedactException(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("exception");
    }
}
