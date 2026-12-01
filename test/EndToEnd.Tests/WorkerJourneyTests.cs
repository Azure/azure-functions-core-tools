// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;

namespace Azure.Functions.Cli.EndToEnd.Tests;

public sealed class WorkerJourneyTests(ITestOutputHelper output)
{
    private const string WindowsOnly = "The workload end-to-end journeys currently run on Windows x64 only.";
    private const string PublicFeed = "https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public";

    [Fact(Skip = WindowsOnly, SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public Task Node_InstalledWorkloads_InitAndRunHttpFunction() =>
        RunJourneyAsync("Node", "javascript", "package.json", "HelloWorld", "Hello, world!", TestContext.Current.CancellationToken);

    [Fact(Skip = WindowsOnly, SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public Task Java_InstalledWorkloads_InitAndRunHttpFunction() =>
        RunJourneyAsync("Java", "java", "pom.xml", "HelloWorldSample?name=E2E", "Hello, E2E!", TestContext.Current.CancellationToken);

    [Fact(Skip = WindowsOnly, SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public Task Go_InstalledWorkloads_InitAndRunHttpFunction() =>
        RunJourneyAsync("Go", "go", "go.mod", "HelloWorld", "Hello from Go!", TestContext.Current.CancellationToken);

    [Fact(Skip = WindowsOnly, SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public Task PowerShell_InstalledWorkloads_InitAndRunHttpFunction() =>
        RunJourneyAsync("PowerShell", "powershell", "profile.ps1", "e2e", "Hello from PowerShell!", TestContext.Current.CancellationToken);

    private async Task RunJourneyAsync(
        string stack, string language, string scaffold, string route, string body, CancellationToken cancellationToken)
    {
        using CliTestSession cli = new();
        await cli.InstallWorkloadsAsync(stack, hasWorker: true, output, cancellationToken);

        bool removeGeneratedBundle = stack == "Go";
        string[] bundleOptions = removeGeneratedBundle ? [] : ["--no-bundles"];
        await cli.RunCheckedAsync(
            ["init", ".", "--stack", stack.ToLowerInvariant(), "--language", language, "--name", "e2e-app", .. bundleOptions],
            output, cancellationToken);
        File.Exists(Path.Combine(cli.ProjectPath, scaffold)).Should().BeTrue();
        string hostJson = Path.Combine(cli.ProjectPath, "host.json");
        File.Exists(hostJson).Should().BeTrue();
        if (removeGeneratedBundle)
        {
            // The Go template doesn't expose --no-bundles, and HTTP doesn't need the separate bundle workload.
            JsonObject config = JsonNode.Parse(await File.ReadAllTextAsync(hostJson, cancellationToken)) as JsonObject
                ?? throw new InvalidOperationException("The generated host.json must contain a JSON object.");
            if (config.Remove("extensionBundle"))
            {
                await File.WriteAllTextAsync(hostJson, config.ToJsonString(), cancellationToken);
            }
        }

        switch (stack)
        {
            case "Node":
                await File.WriteAllTextAsync(Path.Combine(cli.ProjectPath, ".npmrc"),
                    $"registry={PublicFeed}/npm/registry/\n", cancellationToken);
                break;
            case "PowerShell":
                string function = Directory.CreateDirectory(Path.Combine(cli.ProjectPath, "e2e")).FullName;
                await File.WriteAllTextAsync(Path.Combine(function, "function.json"), """
                    {
                      "bindings": [
                        { "authLevel": "anonymous", "type": "httpTrigger", "direction": "in", "name": "Request", "methods": ["get"] },
                        { "type": "http", "direction": "out", "name": "Response" }
                      ]
                    }
                    """, cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(function, "run.ps1"), """
                    param($Request, $TriggerMetadata)
                    Push-OutputBinding -Name Response -Value ([HttpResponseContext]@{
                        StatusCode = [System.Net.HttpStatusCode]::OK
                        Body = 'Hello from PowerShell!'
                    })
                    """, cancellationToken);
                break;
        }

        await cli.AssertHttpFunctionAsync(route, body, TimeSpan.FromMinutes(6), output, cancellationToken);
    }
}
