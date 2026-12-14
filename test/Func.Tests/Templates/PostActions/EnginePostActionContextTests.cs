// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;
using NSubstitute;
using EnginePostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class EnginePostActionContextTests
{
    [Fact]
    public void Constructor_NullCreationResult_Throws()
    {
        Action act = () => _ = new EnginePostActionContext(
            Substitute.For<IEngineEnvironmentSettings>(),
            Substitute.For<EnginePostAction>(),
            null!,
            Substitute.For<ITemplateInfo>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("creationResult");
    }

    [Theory]
    [InlineData(false, true, "output")]
    [InlineData(true, false, "output")]
    [InlineData(true, true, null)]
    [InlineData(true, true, "")]
    [InlineData(true, true, " ")]
    public void Constructor_IncompleteCreationResult_Throws(bool hasEffects, bool hasResult, string? outputDirectory)
    {
        var result = Substitute.For<ITemplateCreationResult>();
        result.CreationEffects.Returns(hasEffects ? Substitute.For<ICreationEffects>() : null);
        result.CreationResult.Returns(hasResult ? Substitute.For<ICreationResult>() : null);
        result.OutputBaseDirectory.Returns(outputDirectory);

        Action act = () => _ = new EnginePostActionContext(
            Substitute.For<IEngineEnvironmentSettings>(),
            Substitute.For<EnginePostAction>(),
            result,
            Substitute.For<ITemplateInfo>());

        act.Should().Throw<ArgumentException>().WithParameterName("creationResult");
    }
}
