// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Profiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Hosting;

public sealed class ProfileRegistrationTests
{
    [Fact]
    public void AddProfiles_UsesEnvironmentConfigurationForCdnOverride()
    {
        ICliConfigurationProvider configurationProvider = Substitute.For<ICliConfigurationProvider>();
        configurationProvider.GetEnvironmentConfiguration(Arg.Any<string[]>()).Returns(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PROFILES_CDN_BASE_URL"] = "https://profiles.test/mirror",
            })
            .Build());
        ServiceCollection services = new();
        services.AddSingleton(configurationProvider);
        services.AddProfiles();
        using ServiceProvider provider = services.BuildServiceProvider();

        RemoteProfileOptions options = provider.GetRequiredService<IOptions<RemoteProfileOptions>>().Value;

        options.CdnBaseUrl.Should().Be(new Uri("https://profiles.test/mirror/"));
    }
}
