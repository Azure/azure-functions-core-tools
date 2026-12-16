// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests;

public class DotNetStartOptionContributorTests
{
    private readonly DotNetStartOptionContributor _contributor = new(DotNetWorkloadTests.Stack);
    private readonly IFuncCommandOptionValues _values = Substitute.For<IFuncCommandOptionValues>();

    private FuncCommandOption<T> DeclaredOption<T>(string name) => _contributor.Options.OfType<FuncCommandOption<T>>().Single(option => option.Name == name);

    [Fact]
    public void Stack_IsDotNet()
    {
        _contributor.Stack.Descriptor.Identifier.Should().Be("dotnet");
    }

    [Fact]
    public void DeferredWorkerEnvironmentPrefix_MatchesSharedConstant()
    {
        // The host Program.cs duplicates this value because it can't reference Abstractions.
        // This test ensures the contributor's constant (derived from StartHostConfiguration) stays
        // in sync with the expected literal the host uses.
        DotNetStartOptionContributor.DeferredWorkerEnvironmentPrefix
            .Should().Be(StartHostConfiguration.DeferredWorkerEnvironmentPrefix);
    }

    [Fact]
    public void Options_DeclaresExpectedOptions()
    {
        _contributor.Options.Select(o => o.Name).Should().Equal(
            ["--dotnet-isolated-debug", "--enable-json-output", "--json-output-file"]);
        _contributor.Options.Should().OnlyContain(option =>
            !string.IsNullOrWhiteSpace(option.Description)
            && !option.Description.Contains('\r')
            && !option.Description.Contains('\n'));
    }

    [Fact]
    public void Configure_NullOptions_Throws()
    {
        Action act = () => _contributor.Configure(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("options");
    }

    [Fact]
    public void Configure_WithNoOptions_ReturnsEmpty()
    {
        StartHostConfiguration configuration = _contributor.Configure(_values);

        configuration.EnvironmentVariables.Should().BeEmpty();
        configuration.Items.Should().BeEmpty();
    }

    [Fact]
    public void Configure_WithDebug_SetsDebuggerWaitAndStartupHook()
    {
        _values.GetValue(DeclaredOption<bool>("--dotnet-isolated-debug")).Returns(true);

        StartHostConfiguration configuration = _contributor.Configure(_values);

        configuration.EnvironmentVariables.Should().Contain(
            DotNetStartOptionContributor.DebuggerWaitEnvironmentVariable, bool.TrueString);
        configuration.EnvironmentVariables.Should().Contain(
            DotNetStartOptionContributor.DeferredStartupHooksEnvironmentVariable, DotNetStartOptionContributor.WorkerStartupHook);
        configuration.EnvironmentVariables.Should().NotContainKey(
            DotNetStartOptionContributor.JsonOutputEnvironmentVariable);
        configuration.EnvironmentVariables.Should().NotContainKey(
            DotNetStartOptionContributor.StartupHooksEnvironmentVariable);
        configuration.StartupNotice.Should().Be(DotNetStartOptionContributor.DebuggerWaitNotice);
        configuration.OutputInterceptor.Should().NotBeNull();
    }

    [Fact]
    public void Configure_WithEnableJsonOutput_SetsJsonOutputAndStartupHook()
    {
        _values.GetValue(DeclaredOption<bool>("--enable-json-output")).Returns(true);

        StartHostConfiguration configuration = _contributor.Configure(_values);

        configuration.EnvironmentVariables.Should().Contain(
            DotNetStartOptionContributor.JsonOutputEnvironmentVariable, bool.TrueString);
        configuration.EnvironmentVariables.Should().Contain(
            DotNetStartOptionContributor.DeferredStartupHooksEnvironmentVariable, DotNetStartOptionContributor.WorkerStartupHook);
        configuration.EnvironmentVariables.Should().NotContainKey(
            DotNetStartOptionContributor.DebuggerWaitEnvironmentVariable);
        configuration.StartupNotice.Should().BeNull();
        configuration.OutputInterceptor.Should().NotBeNull();
    }

    [Fact]
    public void Configure_WithJsonOutputFile_ImpliesJsonOutputAndCreatesInterceptor()
    {
        _values.GetValue(DeclaredOption<string?>("--json-output-file")).Returns("out.json");

        StartHostConfiguration configuration = _contributor.Configure(_values);

        configuration.EnvironmentVariables.Should().Contain(
            DotNetStartOptionContributor.JsonOutputEnvironmentVariable, bool.TrueString);
        configuration.EnvironmentVariables.Should().ContainKey(
            DotNetStartOptionContributor.DeferredStartupHooksEnvironmentVariable);
        configuration.OutputInterceptor.Should().NotBeNull()
            .And.BeOfType<DotNetHostOutputInterceptor>();
    }
}
