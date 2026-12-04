// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests;

public class DotNetProjectInitializerTests
{
    [Fact]
    public void GetInitOptions_DoesNotContributeOptions()
    {
        DotNetProjectInitializer initializer = new(DotNetWorkloadTests.Stack);
        RootCommand root = [];
        Option[] initialOptions = [.. root.Options];

        IReadOnlyList<Option> options = initializer.GetInitOptions(new InitOptionRegistry(root));

        options.Should().BeEmpty();
        root.Options.Should().Equal(initialOptions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("fsharp")]
    public async Task InitializeAsync_RejectsLegacyScaffolding(string language)
    {
        DotNetProjectInitializer initializer = new(DotNetWorkloadTests.Stack);
        InitContext context = new(
            WorkingDirectory.FromExplicit(Path.Combine(Path.GetTempPath(), "unused-dotnet-project")),
            "MyApp", initializer.Stack.SupportedLanguages.Single(l => l.LanguageIdentifier == language), Force: false);
        ParseResult parseResult = new RootCommand().Parse([]);

        NotSupportedException exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => initializer.InitializeAsync(context, parseResult, TestContext.Current.CancellationToken));

        exception.Message.Should().Contain("template engine");
    }

    [Fact]
    public void Constructor_NullStack_Throws()
    {
        FluentActions.Invoking(() => new DotNetProjectInitializer(null!))
            .Should().ThrowExactly<ArgumentNullException>().WithParameterName("stack");
    }

    [Fact]
    public void GetInitOptions_NullRegistry_Throws()
    {
        DotNetProjectInitializer initializer = new(DotNetWorkloadTests.Stack);

        FluentActions.Invoking(() => initializer.GetInitOptions(null!))
            .Should().ThrowExactly<ArgumentNullException>().WithParameterName("registry");
    }

    [Fact]
    public async Task InitializeAsync_NullArguments_Throws()
    {
        DotNetProjectInitializer initializer = new(DotNetWorkloadTests.Stack);
        InitContext context = new(
            WorkingDirectory.FromExplicit(Path.Combine(Path.GetTempPath(), "unused-dotnet-project")),
            "MyApp", DotNetProjectStack.CSharp, Force: false);
        ParseResult parseResult = new RootCommand().Parse([]);

        (await Assert.ThrowsAsync<ArgumentNullException>(
            () => initializer.InitializeAsync(null!, parseResult, TestContext.Current.CancellationToken)))
            .ParamName.Should().Be("context");
        (await Assert.ThrowsAsync<ArgumentNullException>(
            () => initializer.InitializeAsync(context, null!, TestContext.Current.CancellationToken)))
            .ParamName.Should().Be("parseResult");
    }
}
