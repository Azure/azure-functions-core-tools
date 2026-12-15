// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Settings;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class FuncTemplateInfoTests
{
    [Fact]
    public void Constructor_NullTemplate_Throws()
    {
        Action act = () => _ = new FuncTemplateInfo(null!, FuncTemplateHostData.Empty);

        act.Should().Throw<ArgumentNullException>().WithParameterName("template");
    }

    [Fact]
    public void Constructor_NullHostData_Throws()
    {
        Action act = () => _ = new FuncTemplateInfo(Substitute.For<ITemplateInfo>(), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("hostData");
    }

    [Fact]
    public void Constructor_UsesProvidedHostDataWithoutReadingTemplate()
    {
        var template = Substitute.For<ITemplateInfo>();
        FuncTemplateHostData hostData = FuncTemplateHostData.Empty;

        FuncTemplateInfo info = new(template, hostData);

        info.Template.Should().BeSameAs(template);
        info.HostData.Should().BeSameAs(hostData);
        template.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void Create_NullTemplate_Throws()
    {
        Action act = () => FuncTemplateInfo.Create(null!, Substitute.For<IEngineEnvironmentSettings>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("template");
    }

    [Fact]
    public void Create_NullSettings_Throws()
    {
        Action act = () => FuncTemplateInfo.Create(Substitute.For<ITemplateInfo>(), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("settings");
    }

    [Fact]
    public void Create_TemplateWithCachedHostData_WrapsTemplateAndParsedHostData()
    {
        var template = Substitute.For<ITemplateInfo, ITemplateInfoHostJsonCache>();
        ((ITemplateInfoHostJsonCache)template).HostData.Returns("""{"isHidden":true}""");
        var settings = Substitute.For<IEngineEnvironmentSettings>();

        var info = FuncTemplateInfo.Create(template, settings);

        info.Template.Should().BeSameAs(template);
        info.HostData.IsHidden.Should().BeTrue();
    }

    [Fact]
    public void Properties_ForwardToTemplate()
    {
        ITemplateInfo template = Substitute.For<ITemplateInfo>();
        template.Identity.Returns("Func.Tests.Template");
        FuncTemplateInfo info = new(template, FuncTemplateHostData.Empty);

        info.Template.Should().BeSameAs(template);
        info.Identity.Should().Be(template.Identity);
        info.HostConfigPlace.Should().Be(template.HostConfigPlace);
    }

    [Theory]
    [InlineData("item", nameof(TemplateType.Item))]
    [InlineData("PROJECT", nameof(TemplateType.Project))]
    [InlineData("quickstart", nameof(TemplateType.Unknown))]
    [InlineData("1", nameof(TemplateType.Unknown))]
    [InlineData(null, nameof(TemplateType.Unknown))]
    public void Type_ClassifiesTheEngineTypeTag(string? type, string expected)
    {
        ITemplateInfo template = Substitute.For<ITemplateInfo>();
        template.TagsCollection.Returns(type is null
            ? []
            : new Dictionary<string, string> { ["type"] = type });
        FuncTemplateInfo info = new(template, FuncTemplateHostData.Empty);

        info.Type.ToString().Should().Be(expected);
    }

    [Fact]
    public void GetTemplateType_NullTemplate_Throws()
    {
        Action act = () => FuncTemplateInfo.GetTemplateType(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("template");
    }

    [Theory]
    [InlineData("node", "node")]
    [InlineData(" NODE ", "NODE")]
    [InlineData("custom\"stack\\id", "custom\"stack\\id")]
    public void Constraints_StackTagWithoutStackConstraint_AppendsStackOnlyConstraint(string stack, string expected)
    {
        var template = Substitute.For<ITemplateInfo>();
        TemplateConstraintInfo existing = new("os", """["linux"]""");
        template.Constraints.Returns([existing]);
        template.TagsCollection.Returns(new Dictionary<string, string> { ["stack"] = stack });
        FuncTemplateInfo info = new(template, FuncTemplateHostData.Empty);

        var constraints = info.Constraints;

        constraints.Should().HaveCount(2);
        constraints[0].Should().BeSameAs(existing);
        constraints[1].Type.Should().Be("func-stack");
        using var args = JsonDocument.Parse(constraints[1].Args!);
        args.RootElement.EnumerateObject().Should().ContainSingle();
        args.RootElement.GetProperty("name").GetString().Should().Be(expected);
        template.Constraints.Should().ContainSingle().Which.Should().BeSameAs(existing);
    }

    [Theory]
    [InlineData("""{"name":"python","attributes":{"programmingModel":"v2"}}""")]
    [InlineData(null)]
    public void Constraints_AuthoredStackConstraint_PreservesDeclaration(string? args)
    {
        var template = Substitute.For<ITemplateInfo>();
        IReadOnlyList<TemplateConstraintInfo> authored = [new("func-stack", args)];
        template.Constraints.Returns(authored);
        template.TagsCollection.Returns(new Dictionary<string, string> { ["stack"] = "node" });
        FuncTemplateInfo info = new(template, FuncTemplateHostData.Empty);

        info.Constraints.Should().BeSameAs(authored);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Constraints_WithoutStackTag_DoesNotSynthesize(string? stack)
    {
        var template = Substitute.For<ITemplateInfo>();
        IReadOnlyList<TemplateConstraintInfo> authored = [new("os", """["linux"]""")];
        template.Constraints.Returns(authored);
        template.TagsCollection.Returns(stack is null
            ? []
            : new Dictionary<string, string> { ["stack"] = stack });
        FuncTemplateInfo info = new(template, FuncTemplateHostData.Empty);

        info.Constraints.Should().BeSameAs(authored);
    }
}
