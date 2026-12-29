// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Update;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Update;

public sealed class UpdateRegistrationTests
{
    [Fact]
    public void AddCliUpdate_DefaultConfiguration_UsesPublicCdn()
    {
        using ServiceProvider provider = CreateProvider();

        UpdateCdnOptions options = provider.GetRequiredService<IOptions<UpdateCdnOptions>>().Value;
        HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(UpdateRegistration.HttpClientName);

        options.BaseUrl.Should().Be("https://cdn.functions.azure.com/");
        client.BaseAddress.Should().Be(new Uri("https://cdn.functions.azure.com/"));
    }

    [Fact]
    public void AddCliUpdate_EnvironmentOverride_UsesConfiguredCdn()
    {
        using ServiceProvider provider = CreateProvider("https://localhost:7443/");

        HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(UpdateRegistration.HttpClientName);

        client.BaseAddress.Should().Be(new Uri("https://localhost:7443/"));
    }

    [Fact]
    public void AddCliUpdate_PathPrefixedOverride_PreservesPrefix()
    {
        using ServiceProvider provider = CreateProvider("https://localhost:7443/mirror");

        UpdateCdnOptions options = provider.GetRequiredService<IOptions<UpdateCdnOptions>>().Value;
        HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(UpdateRegistration.HttpClientName);

        options.BaseUrl.Should().Be("https://localhost:7443/mirror/");
        client.BaseAddress.Should().Be(new Uri("https://localhost:7443/mirror/"));
        new Uri(client.BaseAddress, CdnReleaseFeed.ManifestPath)
            .Should().Be(new Uri("https://localhost:7443/mirror/public/cli/v5/version.json"));
    }

    [Fact]
    public void AddCliUpdate_InvalidOverride_DefersFailureUntilClientCreation()
    {
        ICliConfigurationProvider configurationProvider = CreateConfigurationProvider("not-a-url");
        using ServiceProvider provider = CreateProvider(configurationProvider);

        provider.GetRequiredService<IReleaseFeed>().Should().BeOfType<CdnReleaseFeed>();
        provider.GetRequiredService<ICliUpdater>().Should().BeOfType<CliUpdater>();
        configurationProvider.DidNotReceive().GetEnvironmentConfiguration(Arg.Any<string[]>());

        FluentActions.Invoking(() =>
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(UpdateRegistration.HttpClientName))
            .Should().Throw<InvalidOperationException>()
            .WithMessage($"*{UpdateRegistration.CdnBaseUrlEnvironmentVariable}*absolute HTTP(S) URL*");
    }

    [Fact]
    public void AddCliUpdate_RegistersReleaseFeedAndUpdater()
    {
        using ServiceProvider provider = CreateProvider();

        provider.GetRequiredService<IReleaseFeed>().Should().BeOfType<CdnReleaseFeed>();
        provider.GetRequiredService<ICliUpdater>().Should().BeOfType<CliUpdater>();
    }

    private static ServiceProvider CreateProvider(string? overrideUrl = null)
        => CreateProvider(CreateConfigurationProvider(overrideUrl));

    private static ServiceProvider CreateProvider(ICliConfigurationProvider configurationProvider)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configurationProvider);
        services.AddOptions<CliEnvironmentOptions>();
        services.AddCliUpdate();
        return services.BuildServiceProvider();
    }

    private static ICliConfigurationProvider CreateConfigurationProvider(string? overrideUrl)
    {
        ICliConfigurationProvider provider = Substitute.For<ICliConfigurationProvider>();
        provider.GetEnvironmentConfiguration(Arg.Any<string[]>()).Returns(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["UPDATE_CDN_URL"] = overrideUrl,
            })
            .Build());
        return provider;
    }
}
