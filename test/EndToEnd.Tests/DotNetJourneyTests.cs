// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Xml.Linq;

namespace Azure.Functions.Cli.EndToEnd.Tests;

public sealed class DotNetJourneyTests(ITestOutputHelper output)
{
    [Fact(Skip = "The .NET end-to-end journey currently runs on Windows x64 only.",
        SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public async Task DotNet_InstalledWorkloads_InitAndRunHelloWorld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using CliTestSession cli = new();
        await cli.InstallDotNetWorkloadsAsync(output, cancellationToken);

        string restoreSource = Environment.GetEnvironmentVariable("FUNC_E2E_NUGET_SOURCE")
            ?? XDocument.Load(Path.Combine(cli.RepositoryPath, "NuGet.Config")).Root?.Element("packageSources")?.Elements("add")
                .SingleOrDefault(source => (string?)source.Attribute("key") == "upstream-public")?.Attribute("value")?.Value
            ?? throw new InvalidOperationException("The repository NuGet.Config does not define the upstream-public source.");
        XElement nugetConfig = new("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "end-to-end"), new XAttribute("value", restoreSource))));
        // The init post-action restores packages, so configure NuGet before scaffolding into the empty project directory.
        await File.WriteAllTextAsync(Path.Combine(cli.RootPath, "NuGet.Config"), nugetConfig.ToString(), cancellationToken);

        await cli.RunCheckedAsync(["init", "--stack", "dotnet", "--language", "csharp", "--name", "EndToEndApp", "--no-telemetry"],
            output, cancellationToken);
        File.Exists(Path.Combine(cli.ProjectPath, "EndToEndApp.csproj")).Should().BeTrue();
        File.Exists(Path.Combine(cli.ProjectPath, "host.json")).Should().BeTrue();

        await cli.AssertHttpFunctionAsync("HelloWorld", "Hello, world!", TimeSpan.FromMinutes(2), output, cancellationToken);
    }
}
