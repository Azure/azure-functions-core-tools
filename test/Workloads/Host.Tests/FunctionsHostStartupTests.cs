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
    [InlineData()]
    [InlineData("HttpFn")]
    [InlineData("HttpFn", "TimerFn")]
    public void ConfigureServices_CliFunctionSelection_ReplacesBoundHostJsonArray(params string[] functions)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureFunctionsCli:Functions"] = "not JSON",
            ["AzureFunctionsCli:Functions:0"] = "InheritedSelection",
            ["AzureFunctionsCli:Functions:2"] = "InheritedTail",
        }).Build();
        string[] arguments = [.. functions.Select((function, index) => $"--AzureFunctionsCli:Functions:{index}={function}")];
        IConfiguration cliConfiguration = new ConfigurationBuilder().AddCommandLine(arguments).Build();
        FunctionsHostStartup startup = new(configuration, enableAuth: false, new ScriptApplicationHostOptions(), cliConfiguration);
        ServiceCollection services = new();
        using var provider = (ServiceProvider)startup.ConfigureServices(services);
        ScriptJobHostOptions options = new() { Functions = ["HttpFn", "TimerFn", "EventHubFn"] };

        ApplyPostConfiguration(provider, options);

        options.Functions.Should().Equal(functions.Length == 0 ? ["HttpFn", "TimerFn", "EventHubFn"] : functions);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ConfigureServices_CliFunctionSelection_ValidatesNamesWhenOptionsAreResolved(string function)
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        IConfiguration cliConfiguration = new ConfigurationBuilder().AddCommandLine([$"--AzureFunctionsCli:Functions:0={function}"]).Build();
        FunctionsHostStartup startup = new(configuration, enableAuth: false, new ScriptApplicationHostOptions(), cliConfiguration);
        ServiceCollection services = new();
        using var provider = (ServiceProvider)startup.ConfigureServices(services);
        ScriptJobHostOptions options = new() { Functions = ["HttpFn"] };

        Action action = () => ApplyPostConfiguration(provider, options);

        action.Should().ThrowExactly<OptionsValidationException>().Which.Failures.Should().Contain(CliFunctionSelectionOptionsValidator.BlankNameFailure);
        options.Functions.Should().Equal("HttpFn");
    }

    private static void ApplyPostConfiguration(IServiceProvider provider, ScriptJobHostOptions options)
    {
        foreach (IPostConfigureOptions<ScriptJobHostOptions> configure in provider.GetServices<IPostConfigureOptions<ScriptJobHostOptions>>())
        {
            configure.PostConfigure(Options.DefaultName, options);
        }
    }
}
