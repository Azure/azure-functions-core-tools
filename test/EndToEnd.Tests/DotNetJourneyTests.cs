// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Xml.Linq;

namespace Azure.Functions.Cli.EndToEnd.Tests;

[CollectionDefinition(nameof(DotNetCliCollection))]
public sealed class DotNetCliCollection : ICollectionFixture<DotNetCliSessionFixture>;

[Collection(nameof(DotNetCliCollection))]
[Trait("Category", "E2E")]
public sealed class DotNetJourneyTests(DotNetCliSessionFixture fixture, ITestOutputHelper output)
{
    [Fact(Explicit = true, Skip = "The .NET end-to-end journey currently runs on Windows x64 only.",
        SkipType = typeof(CliTestSession), SkipUnless = nameof(CliTestSession.IsWindowsX64))]
    public async Task DotNet_InstalledWorkloads_CreateAndRunHelloWorld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ICliTestClient cli = await fixture.GetClientAsync(cancellationToken);
        DirectoryInfo workspace = Directory.CreateTempSubdirectory("func-e2e-project-");
        string projectPath = Path.Combine(workspace.FullName, "project");
        try
        {
            await ConfigureRestoreAsync(workspace.FullName, cancellationToken);

            await cli.RunCheckedAsync(workspace.FullName,
                ["new", "app", "--output", projectPath, "--stack", "dotnet", "--language", "csharp",
                    "--name", "EndToEndApp", "--no-telemetry"],
                output, cancellationToken);
            File.Exists(Path.Combine(projectPath, "EndToEndApp.csproj")).Should().BeTrue();
            File.Exists(Path.Combine(projectPath, "host.json")).Should().BeTrue();

            await CliTestSession.AssertHttpFunctionAsync(
                cli, workspace.FullName, "HelloWorld", "Hello, world!", TimeSpan.FromMinutes(2), output, cancellationToken);
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static async Task ConfigureRestoreAsync(string workspace, CancellationToken cancellationToken)
    {
        string restoreSource = Environment.GetEnvironmentVariable("FUNC_E2E_NUGET_SOURCE")
            ?? XDocument.Load(Path.Combine(CliTestSession.RepositoryPath, "NuGet.Config")).Root?.Element("packageSources")?.Elements("add")
                .SingleOrDefault(source => (string?)source.Attribute("key") == "upstream-public")?.Attribute("value")?.Value
            ?? throw new InvalidOperationException("The repository NuGet.Config does not define the upstream-public source.");
        XElement nugetConfig = new("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "end-to-end"), new XAttribute("value", restoreSource))));
        // The project template's post-action restores packages, so configure NuGet before scaffolding.
        await File.WriteAllTextAsync(Path.Combine(workspace, "NuGet.Config"), nugetConfig.ToString(), cancellationToken);
    }
}
