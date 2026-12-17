// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Tests.IO;
using Microsoft.TemplateEngine.Abstractions;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class TemplaterFactoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-templater-factory-tests", Guid.NewGuid().ToString("N"));

    private string Home => Path.Combine(_root, "home");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort cleanup of the temp func home
        }
    }

    [Fact]
    public void Create_BindsTheSuppliedContext()
    {
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components(), EngineFileSystem());
        TemplateEngineContext context = Context("command");

        using Templater templater = factory.Create(context);

        templater.Context.Should().BeSameAs(context);
    }

    [Fact]
    public async Task Create_ReadsTemplatesFromTemplatesDirectoryUnderFuncHome()
    {
        await InstallFixturesUnderHomeAsync();
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components(), EngineFileSystem());

        using Templater templater = factory.Create(Context("command"));
        TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

        result.Templates.Should().Contain(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
    }

    [Fact]
    public async Task Create_EachCallReturnsAnIndependentTemplater()
    {
        await InstallFixturesUnderHomeAsync();
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components(), EngineFileSystem());
        Templater first = factory.Create(Context("first"));
        using Templater second = factory.Create(Context("second"));

        first.Dispose();
        TemplateResolutionResult result = await second.ListAsync(CancellationToken.None);

        result.Templates.Should().Contain(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
    }

    [Fact]
    public void Create_HostFileSystemForwardsToInjectedFileSystem()
    {
        InMemoryFileSystem fileSystem = new();
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components(), fileSystem);

        using Templater templater = factory.Create(Context("command"));

        templater.Settings.Host.FileSystem.Should().BeOfType<TemplateEngineFileSystem>()
            .Which.FileSystem.Should().BeSameAs(fileSystem);
    }

    [Fact]
    public void Create_NullContext_Throws()
    {
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components(), EngineFileSystem());

        Action act = () => factory.Create(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    [Fact]
    public void Constructor_NullConfigurationPaths_Throws()
    {
        Action act = () => _ = new TemplaterFactory(null!, Components(), EngineFileSystem());

        act.Should().Throw<ArgumentNullException>().WithParameterName("configurationPaths");
    }

    [Fact]
    public void Constructor_NullComponentProvider_Throws()
    {
        Action act = () => _ = new TemplaterFactory(new CliConfigurationPathsOptions(Home), null!, EngineFileSystem());

        act.Should().Throw<ArgumentNullException>().WithParameterName("componentProvider");
    }

    [Fact]
    public void Constructor_NullFileSystem_Throws()
    {
        Action act = () => _ = new TemplaterFactory(new CliConfigurationPathsOptions(Home), Components(), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("fileSystem");
    }

    [Fact]
    public void Create_RegistersComponentsFromInjectedProvider()
    {
        var component = Substitute.For<IGenerator>();
        component.Id.Returns(Guid.NewGuid());
        var provider = Substitute.For<IFuncTemplateComponentProvider>();
        ICoreTemplateComponent coreComponent = Substitute.For<ICoreTemplateComponent>();
        coreComponent.InterfaceType.Returns(typeof(IGenerator));
        coreComponent.Instance.Returns(component);
        provider.Get().Returns([coreComponent]);
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), provider, EngineFileSystem());

        using Templater templater = factory.Create(Context("command"));

        templater.Settings.Components.OfType<IGenerator>().Should().ContainSingle().Which.Should().BeSameAs(component);
        provider.Received(1).Get();
    }

    private static FuncTemplateComponentsProvider Components() => new([], [], Substitute.For<IInteractionService>());

    private async Task InstallFixturesUnderHomeAsync()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, Path.Combine(Home, "templates"));
    }

    private TemplateEngineContext Context(string directory)
        => new(WorkingDirectory.FromExplicit(Path.Combine(_root, directory)));

    private static Cli.IO.IFileSystem EngineFileSystem() => new Cli.IO.SystemFileSystem();
}
