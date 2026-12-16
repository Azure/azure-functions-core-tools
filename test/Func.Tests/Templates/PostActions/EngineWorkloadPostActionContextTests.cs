// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Edge.Template;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;
using IPostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class EngineWorkloadPostActionContextTests
{
    private static readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "template-context");

    private readonly InMemoryFileSystem _fileSystem = new();

    [Fact]
    public void Configuration_SnapshotsEngineEnvironmentWithNormalizedKeys()
    {
        Dictionary<string, string> variables = new(StringComparer.Ordinal)
        {
            ["Fixture__Nested__Value"] = "first",
            ["FIXTURE:Nested:Value"] = "last",
            ["Empty"] = "",
        };
        var engine = EngineContext(variables);
        var reporter = Substitute.For<IFunctionsReporter>();

        TemplateContext first = new EngineWorkloadPostActionContext(engine, reporter);
        variables["FIXTURE:Nested:Value"] = "changed";
        TemplateContext second = new EngineWorkloadPostActionContext(engine, reporter);

        first.Configuration.GetSection("fixture:nested")["value"].Should().Be("last");
        first.Configuration.GetSection("fixture").GetChildren().Should().ContainSingle()
            .Which.Key.Should().Be("Nested");
        first.Configuration["Empty"].Should().BeEmpty();
        first.Configuration["Missing"].Should().BeNull();
        first.Reporter.Should().BeSameAs(reporter);
        first.Configuration["fixture:nested:value"] = "local";
        second.Configuration["Fixture:Nested:Value"].Should().Be("changed");
        variables["FIXTURE:Nested:Value"].Should().Be("changed");
        variables["Fixture__Nested__Value"].Should().Be("first");
    }

    [Theory]
    [InlineData("WorkingDirectory", "command-directory", true)]
    [InlineData("func:stack", "node", true)]
    [InlineData("Custom:ExactSpelling", "value", true)]
    [InlineData("empty", "", true)]
    [InlineData("present-null", null, true)]
    [InlineData("missing", null, false)]
    [InlineData("missing-with-value", "value", false)]
    public void TryGetHostParamDefault_DelegatesNameAndResult(string name, string? expected, bool found)
    {
        var host = Substitute.For<ITemplateEngineHost>();
        host.TryGetHostParamDefault(name, out Arg.Any<string?>()).Returns(call =>
        {
            call[1] = expected;
            return found;
        });
        TemplateContext context = new EngineWorkloadPostActionContext(EngineContext(host: host), NullFunctionsReporter.Instance);

        bool result = context.TryGetHostParamDefault(name, out string? value);

        result.Should().Be(found);
        value.Should().Be(expected);
        host.Received(1).TryGetHostParamDefault(name, out Arg.Any<string?>());
        context.Configuration[name].Should().BeNull();
    }

    [Fact]
    public void TryGetHostParamDefault_NullName_Throws()
    {
        TemplateContext context = new EngineWorkloadPostActionContext(EngineContext(), NullFunctionsReporter.Instance);

        Action act = () => context.TryGetHostParamDefault(null!, out _);

        act.Should().Throw<ArgumentNullException>().WithParameterName("name");
    }

    [Fact]
    public void Constructor_NullContext_Throws()
    {
        Action act = () => _ = new EngineWorkloadPostActionContext(null!, NullFunctionsReporter.Instance);

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    [Fact]
    public void Outputs_ResolveThroughEngineHostFileSystem()
    {
        PostActionContext context = new EngineWorkloadPostActionContext(EngineContext(), NullFunctionsReporter.Instance);

        context.Outputs.OutputDirectory.FileSystem.Should().BeSameAs(_fileSystem);
        context.Outputs.OutputDirectory.FullName.Should().Be(_fileSystem.GetDirectory(_outputDirectory).FullName);
    }

    [Fact]
    public void Constructor_HostFileSystemNotBackedByCliFileSystem_Throws()
    {
        var host = Substitute.For<ITemplateEngineHost>();
        host.FileSystem.Returns(Substitute.For<IPhysicalFileSystem>());

        Action act = () => _ = new EngineWorkloadPostActionContext(EngineContext(host: host, attachFileSystem: false), NullFunctionsReporter.Instance);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Constructor_NullReporter_Throws()
    {
        Action act = () => _ = new EngineWorkloadPostActionContext(EngineContext(), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("reporter");
    }

    private EnginePostActionContext EngineContext(
        IReadOnlyDictionary<string, string>? variables = null, ITemplateEngineHost? host = null, bool attachFileSystem = true)
    {
        host ??= Substitute.For<ITemplateEngineHost>();
        if (attachFileSystem)
        {
            host.FileSystem.Returns(new TemplateEngineFileSystem(_fileSystem));
        }

        var settings = Substitute.For<IEngineEnvironmentSettings>();
        settings.Environment.GetEnvironmentVariables().Returns(variables ?? new Dictionary<string, string>());
        settings.Host.Returns(host);
        var result = Substitute.For<ITemplateCreationResult>();
        result.CreationEffects.Returns(Substitute.For<ICreationEffects, ICreationEffects2>());
        result.CreationResult.Returns(Substitute.For<ICreationResult>());
        result.OutputBaseDirectory.Returns(_outputDirectory);
        return new(
            settings,
            Substitute.For<IPostAction>(),
            result,
            Substitute.For<ITemplateInfo>());
    }
}
