// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Azure.WebJobs.Script;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public class FunctionsHostStartupTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("[\"HttpFn\"]")]
    public void ConfigureServices_CliFunctionSelection_ReplacesBoundHostJsonArray(string? functionsJson)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureFunctionsCli:Functions"] = functionsJson,
        }).Build();
        FunctionsHostStartup startup = new(configuration, enableAuth: false, new ScriptApplicationHostOptions());
        ServiceCollection services = new();
        using var provider = (ServiceProvider)startup.ConfigureServices(services);
        ScriptJobHostOptions options = new() { Functions = ["HttpFn", "TimerFn", "EventHubFn"] };

        foreach (IPostConfigureOptions<ScriptJobHostOptions> configure in provider.GetServices<IPostConfigureOptions<ScriptJobHostOptions>>())
        {
            configure.PostConfigure(Options.DefaultName, options);
        }

        options.Functions.Should().Equal(functionsJson is null ? ["HttpFn", "TimerFn", "EventHubFn"] : ["HttpFn"]);
    }
}
