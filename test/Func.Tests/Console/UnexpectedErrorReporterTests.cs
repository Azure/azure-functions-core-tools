// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads.Compatibility;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Console;

public sealed class UnexpectedErrorReporterTests
{
    [Fact]
    public void Report_EmptyMessage_UsesExceptionTypeWithoutExposingStack()
    {
        var interaction = Substitute.For<IInteractionService>();
        var reporter = new UnexpectedErrorReporter(interaction);
        var exception = new FileNotFoundException(string.Empty, "System.Diagnostics.Process");

        string reported = reporter.Report(exception, verbose: false);

        reported.Should().Be("An unexpected error occurred: FileNotFoundException");
        interaction.Received().WriteError("An unexpected error occurred: FileNotFoundException");
        interaction.DidNotReceive().WriteHint(Arg.Any<string>());
    }

    [Fact]
    public void Report_Verbose_IncludesExceptionTypeFileNameAndInnerException()
    {
        var interaction = Substitute.For<IInteractionService>();
        var reporter = new UnexpectedErrorReporter(interaction);
        var exception = new FileNotFoundException(string.Empty, "System.Diagnostics.Process", new InvalidOperationException("inner"));

        reporter.Report(exception, verbose: true);

        interaction.Received().WriteError(Arg.Is<string>(message =>
            message.Contains("FileNotFoundException", StringComparison.Ordinal)
            && message.Contains("System.Diagnostics.Process", StringComparison.Ordinal)
            && message.Contains("inner", StringComparison.Ordinal)));
    }

    [Fact]
    public void Report_NullException_Throws()
    {
        var reporter = new UnexpectedErrorReporter(Substitute.For<IInteractionService>());

        Action action = () => reporter.Report(null!, verbose: true);

        action.Should().Throw<ArgumentNullException>().WithParameterName("exception");
    }

    [Fact]
    public void Constructor_NullInteraction_Throws()
    {
        Action action = () => _ = new UnexpectedErrorReporter(null!);

        action.Should().Throw<ArgumentNullException>().WithParameterName("interaction");
    }

    [Fact]
    public void Report_MissingMethodFromWorkloadCode_NamesTheWorkloadInsteadOfAnUnexpectedError()
    {
        // Mirrors RC1 + #6224: the Node workload calls IFunctionsReporter.Output, which RC1's Abstractions lacks.
        var interaction = Substitute.For<IInteractionService>();
        var version = Substitute.For<ICliVersionProvider>();
        version.Version.Returns("5.0.0-rc.1");
        Assembly workloadAssembly = typeof(UnexpectedErrorReporterTests).Assembly;
        var reporter = new UnexpectedErrorReporter(interaction, version, a => a == workloadAssembly ? new WorkloadReference("Node.js", "5.0.0", "node") : null);
        Exception exception = Capture(() => throw new MissingMethodException("Method not found: 'System.IO.TextWriter IFunctionsReporter.get_Output()'."));

        string reported = reporter.Report(new InvalidOperationException("wrapped", exception), verbose: false);

        reported.Should().Be("Node.js 5.0.0 was built for a different version of the Azure Functions CLI than 5.0.0-rc.1 and can't run (Method not found: 'System.IO.TextWriter IFunctionsReporter.get_Output()'). Update the CLI, or run func workload update node.");
        interaction.DidNotReceive().WriteHint(Arg.Any<string>());
    }

    [Fact]
    public void Report_MissingFieldFromWorkloadCode_NamesTheWorkloadInsteadOfAnUnexpectedError()
    {
        var interaction = Substitute.For<IInteractionService>();
        var version = Substitute.For<ICliVersionProvider>();
        version.Version.Returns("5.0.0-rc.2");
        Assembly workloadAssembly = typeof(UnexpectedErrorReporterTests).Assembly;
        var reporter = new UnexpectedErrorReporter(interaction, version, a => a == workloadAssembly ? new WorkloadReference("Node.js", "1.0.0", "node") : null);
        Exception exception = Capture(() => throw new MissingFieldException("Field not found: 'Azure.Functions.Cli.Abstractions.Contract.Value'."));

        string reported = reporter.Report(exception, verbose: false);

        reported.Should().Be("Node.js 1.0.0 was built for a different version of the Azure Functions CLI than 5.0.0-rc.2 and can't run (Field not found: 'Azure.Functions.Cli.Abstractions.Contract.Value'). Update the CLI, or run func workload update node.");
        interaction.DidNotReceive().WriteHint(Arg.Any<string>());
    }

    [Fact]
    public void Report_TypeLoadNotTracedToAWorkload_KeepsUnexpectedErrorAndAddsHint()
    {
        var interaction = Substitute.For<IInteractionService>();
        var reporter = new UnexpectedErrorReporter(interaction, identifyWorkload: _ => null);
        Exception exception = Capture(() => throw new TypeLoadException("Could not load type 'X'."));

        string reported = reporter.Report(exception, verbose: false);

        reported.Should().Be("An unexpected error occurred: Could not load type 'X'.");
        interaction.Received().WriteHint(Arg.Is<string>(h => h.Contains("func workload list --all-versions", StringComparison.Ordinal)));
    }

    private static Exception Capture(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("Expected an exception.");
    }
}
