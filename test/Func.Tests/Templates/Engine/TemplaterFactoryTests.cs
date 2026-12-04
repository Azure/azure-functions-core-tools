// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class TemplaterFactoryTests
{
    private readonly TemplateFixtures _templates = new();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-templater-factory-tests", Guid.NewGuid().ToString("N"));

    private string Home => Path.Combine(_root, "home");

    [Fact]
    public void VirtualizedFactory_BindsTheSuppliedContext()
    {
        ITemplaterFactory factory = _templates.CreateFactory(new CliConfigurationPathsOptions(Home), Components());
        TemplateEngineContext context = Context("command");

        using Templater templater = factory.Create(context);

        templater.Context.Should().BeSameAs(context);
        templater.Settings.Paths.GlobalSettingsDir.Should().Be(Path.Combine(Home, "templates"));
    }

    [Fact]
    public async Task VirtualizedFactory_ReadsTemplatesFromTemplatesDirectoryUnderFuncHome()
    {
        await InstallFixturesUnderHomeAsync();
        ITemplaterFactory factory = _templates.CreateFactory(new CliConfigurationPathsOptions(Home), Components());

        using Templater templater = factory.Create(Context("command"));
        TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

        result.Templates.Should().Contain(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
    }

    [Fact]
    public async Task VirtualizedFactory_EachCallReturnsAnIndependentTemplater()
    {
        await InstallFixturesUnderHomeAsync();
        ITemplaterFactory factory = _templates.CreateFactory(new CliConfigurationPathsOptions(Home), Components());
        Templater first = factory.Create(Context("first"));
        using Templater second = factory.Create(Context("second"));

        first.Dispose();
        TemplateResolutionResult result = await second.ListAsync(CancellationToken.None);

        result.Templates.Should().Contain(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
    }

    [Fact]
    public async Task VirtualizedFactory_SeparateFixturesWithSameHomeDoNotShareInstalledPackages()
    {
        await InstallFixturesUnderHomeAsync();
        ITemplaterFactory factory = new TemplateFixtures().CreateFactory(new CliConfigurationPathsOptions(Home), Components());

        using Templater isolated = factory.Create(Context("isolated"));
        TemplateResolutionResult result = await isolated.ListAsync(TestContext.Current.CancellationToken);

        result.Templates.Should().BeEmpty();
        using Templater original = _templates.CreateTemplaterFactory(Home).Create(Context("original"));
        (await original.ListAsync(TestContext.Current.CancellationToken)).Templates.Should()
            .Contain(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
    }

    [Fact]
    public void Create_NullContext_Throws()
    {
        TemplaterFactory factory = new(new CliConfigurationPathsOptions(Home), Components());

        Action act = () => factory.Create(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    [Fact]
    public void Constructor_NullConfigurationPaths_Throws()
    {
        Action act = () => _ = new TemplaterFactory(null!, Components());

        act.Should().Throw<ArgumentNullException>().WithParameterName("configurationPaths");
    }

    [Fact]
    public void Constructor_NullComponentProvider_Throws()
    {
        Action act = () => _ = new TemplaterFactory(new CliConfigurationPathsOptions(Home), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("componentProvider");
    }

    [Fact]
    public void VirtualizedFactory_RegistersComponentsFromInjectedProvider()
    {
        var component = Substitute.For<IGenerator>();
        component.Id.Returns(Guid.NewGuid());
        var provider = Substitute.For<IFuncTemplateComponentProvider>();
        ICoreTemplateComponent coreComponent = Substitute.For<ICoreTemplateComponent>();
        coreComponent.InterfaceType.Returns(typeof(IGenerator));
        coreComponent.Instance.Returns(component);
        provider.Get().Returns([coreComponent]);
        ITemplaterFactory factory = _templates.CreateFactory(new CliConfigurationPathsOptions(Home), provider);

        using Templater templater = factory.Create(Context("command"));

        templater.Settings.Components.OfType<IGenerator>().Should().ContainSingle().Which.Should().BeSameAs(component);
        provider.Received(1).Get();
    }

    private static FuncTemplateComponentsProvider Components() => new([], [], Substitute.For<IInteractionService>());

    private async Task InstallFixturesUnderHomeAsync()
    {
        string packageDirectory = _templates.WriteBasicPackage(_root);
        await _templates.InstallAsync(packageDirectory, Path.Combine(Home, "templates"));
    }

    private TemplateEngineContext Context(string directory)
        => new(WorkingDirectory.FromExplicit(Path.Combine(_root, directory)));
}
