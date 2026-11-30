// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Console;

public sealed class InteractionFunctionsReporterTests
{
    private readonly IInteractionService _interaction = Substitute.For<IInteractionService>();

    [Fact]
    public void Constructor_NullInteraction_Throws()
    {
        Action act = () => _ = new InteractionFunctionsReporter(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("interaction");
    }

    [Fact]
    public void ReportStatus_WritesHint()
    {
        var reporter = new InteractionFunctionsReporter(_interaction);

        reporter.ReportStatus("Restoring packages");

        _interaction.Received(1).WriteHint("Restoring packages");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ReportStatus_BlankMessage_WritesNothing(string? message)
    {
        var reporter = new InteractionFunctionsReporter(_interaction);

        reporter.ReportStatus(message!);

        _interaction.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void WriteLog_MapsSeverityToInteraction()
    {
        var reporter = new InteractionFunctionsReporter(_interaction);

        reporter.WriteLog("info");
        reporter.WriteLog("warning", FunctionsReportSeverity.Warning);
        reporter.WriteLog("error", FunctionsReportSeverity.Error);

        Received.InOrder(() =>
        {
            _interaction.WriteLine("info");
            _interaction.WriteWarning("warning");
            _interaction.WriteError("error");
        });
    }

    [Fact]
    public void WriteLog_EmptyLine_IsWritten()
    {
        var reporter = new InteractionFunctionsReporter(_interaction);

        reporter.WriteLog(string.Empty);

        _interaction.Received(1).WriteLine(string.Empty);
    }

    [Fact]
    public void WriteLog_NullLine_WritesNothing()
    {
        var reporter = new InteractionFunctionsReporter(_interaction);

        reporter.WriteLog(null!);

        _interaction.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void WriteLog_InteractionThrows_Propagates()
    {
        _interaction.When(i => i.WriteError("boom")).Do(_ => throw new IOException("closed"));
        var reporter = new InteractionFunctionsReporter(_interaction);

        Action act = () => reporter.WriteLog("boom", FunctionsReportSeverity.Error);

        act.Should().Throw<IOException>();
    }
}
