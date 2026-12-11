// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonWorkloadTests
{
    internal static PythonProjectStack Stack { get; } = new(new("python", "python", "Python"), new());

    [Fact]
    public void Configure_RegistersProjectStack()
    {
        ServiceCollection services = new();
        FunctionsCliBuilder builder = Substitute.For<FunctionsCliBuilder>();
        builder.Services.Returns(services);

        new PythonWorkload(Stack.Descriptor).Configure(builder);

        ServiceProvider provider = services.BuildServiceProvider();
        IProjectStack stack = provider.GetRequiredService<IProjectStack>();
        stack.Should().BeSameAs(provider.GetRequiredService<PythonProjectStack>());
        stack.Descriptor.Should().BeSameAs(Stack.Descriptor);
        stack.SupportedLanguages.Select(l => l.LanguageIdentifier).Should().Equal("python");
    }

    [Fact]
    public void Configure_NullBuilder_Throws()
    {
        FluentActions.Invoking(() => new PythonWorkload(Stack.Descriptor).Configure(null!)).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void Configure_AddsProjectFactory()
    {
        ServiceCollection services = new();
        FunctionsCliBuilder builder = Substitute.For<FunctionsCliBuilder>();
        builder.Services.Returns(services);

        new PythonWorkload(Stack.Descriptor).Configure(builder);

        builder.Received(1).AddProjectFactory<PythonProjectFactory>();
        builder.Received(1).AddTemplateComponent<PythonRestorePostActionProcessor>();
        builder.Received(1).AddTemplateComponent<PythonAddReferencePostActionProcessor>();
        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IUvSyncRunner>().Should().BeOfType<UvSyncRunner>();
    }
}
