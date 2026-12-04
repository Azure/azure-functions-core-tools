// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Java.Tests;

[Trait("Category", "Integration")]
[Trait("Category", "Java")]
public sealed class JavaTemplateMavenPackagingTests : IAsyncLifetime
{
    private const string PackageName = "com.example.functions";

    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"), usePhysicalFileSystem: true);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [MavenFact]
    public async Task GeneratedProject_PackagesEveryFunctionWithMaven()
    {
        string project = await GenerateProjectAsync(
            ("httptrigger", "HelloWorld", null),
            ("httptrigger", "Orders", "anonymous"),
            ("httptrigger", "Get-Orders", null),
            ("timertrigger", "Cleanup", null),
            ("httptrigger", "class", null),
            ("timertrigger", "CON", null),
            ("timertrigger", "host", null),
            // Maven replaces the staged lib directory when copying dependencies.
            ("httptrigger", "lib", null),
            ("blobtrigger", "Blob", null),
            ("eventgridblobtrigger", "EventGridBlob", null),
            ("queuetrigger", "Queue", null),
            ("eventgridtrigger", "EventGrid", null),
            ("eventhubtrigger", "EventHub", null),
            ("servicebusqueuetrigger", "ServiceBusQueue", null),
            ("servicebustopictrigger", "ServiceBusTopic", null),
            ("cosmosdbtrigger", "CosmosDB", null));

        await VerifyMavenPrerequisitesAsync(project);
        (int exitCode, string log) = await RunMavenAsync(project, "--batch-mode", "-q", "clean", "package", "-DskipTests");

        exitCode.Should().Be(0, log);
        string staged = Path.Combine(project, "target", "azure-functions", "sample-app");
        File.Exists(Path.Combine(staged, "host.json")).Should().BeTrue("host.json must be staged at the app root");
        Dictionary<string, string> expectedEntryPoints = new()
        {
            ["HelloWorldSample"] = "FunctionHelloWorldSample",
            ["HelloWorld"] = "FunctionHelloWorld",
            ["Orders"] = "FunctionOrders",
            ["GetOrders"] = "FunctionGetOrders",
            ["Cleanup"] = "FunctionCleanup",
            ["Class"] = "FunctionClass",
            ["FunctionCON"] = "FunctionFunctionCON",
            ["FunctionHost"] = "FunctionFunctionHost",
            ["FunctionLib"] = "FunctionFunctionLib",
            ["Blob"] = "FunctionBlob",
            ["EventGridBlob"] = "FunctionEventGridBlob",
            ["Queue"] = "FunctionQueue",
            ["EventGrid"] = "FunctionEventGrid",
            ["EventHub"] = "FunctionEventHub",
            ["ServiceBusQueue"] = "FunctionServiceBusQueue",
            ["ServiceBusTopic"] = "FunctionServiceBusTopic",
            ["CosmosDB"] = "FunctionCosmosDB",
        };
        foreach ((string function, string className) in expectedEntryPoints)
        {
            using JsonDocument metadata = ReadFunctionMetadata(staged, function);
            metadata.RootElement.GetProperty("entryPoint").GetString().Should().Be($"{PackageName}.{className}.run", function);
        }

        using JsonDocument http = ReadFunctionMetadata(staged, "Orders");
        GetBinding(http, "httpTrigger").GetProperty("authLevel").GetString().Should().Be("ANONYMOUS");
        using JsonDocument timer = ReadFunctionMetadata(staged, "Cleanup");
        GetBinding(timer, "timerTrigger").GetProperty("schedule").GetString().Should().Be("0 */5 * * * *");
        using JsonDocument blob = ReadFunctionMetadata(staged, "Blob");
        GetBinding(blob, "blobTrigger").GetProperty("path").GetString().Should().Be("mycontainer/{name}");
        using JsonDocument topic = ReadFunctionMetadata(staged, "ServiceBusTopic");
        GetBinding(topic, "serviceBusTrigger").GetProperty("topicName").GetString().Should().Be("mysbtopic");
    }

    private async Task<string> GenerateProjectAsync(params (string ShortName, string Name, string? AuthLevel)[] items)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ITemplateInfo projectTemplate = await _host.GetTemplateAsync("func-java", "Java", cancellationToken);
        ITemplateCreationResult project = await _host.InstantiateAsync(
            projectTemplate, "Sample.App", new Dictionary<string, string?> { ["PackageName"] = PackageName }, cancellationToken: cancellationToken);
        project.Status.Should().Be(CreationResultStatus.Success, project.ErrorMessage);
        string output = project.OutputBaseDirectory!;

        foreach ((string shortName, string name, string? authLevel) in items)
        {
            ITemplateInfo template = await _host.GetTemplateAsync(shortName, "Java", cancellationToken);
            Dictionary<string, string?> parameters = new() { ["PackageName"] = PackageName };
            if (authLevel is not null)
            {
                parameters["AuthLevel"] = authLevel;
            }

            ITemplateCreationResult item = await _host.InstantiateAsync(template, name, parameters, output, cancellationToken);
            item.Status.Should().Be(CreationResultStatus.Success, $"{shortName} '{name}': {item.ErrorMessage}");
        }

        return output;
    }

    private static async Task<(int ExitCode, string Log)> RunMavenAsync(string workingDirectory, params string[] arguments)
    {
        // Maven's Windows launcher is a batch script, which must run through cmd.exe.
        ProcessStartInfo startInfo = OperatingSystem.IsWindows()
            ? new("cmd.exe") { ArgumentList = { "/d", "/c", "mvn" } }
            : new("mvn");
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.WorkingDirectory = workingDirectory;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("Maven could not be started.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            throw new InvalidOperationException("Maven was not found. Install Maven 3.6+ and add it to PATH.", exception);
        }

        using (process)
        {
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> standardError = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            return (process.ExitCode, await standardOutput + await standardError);
        }
    }

    private static async Task VerifyMavenPrerequisitesAsync(string workingDirectory)
    {
        (int exitCode, string output) = await RunMavenAsync(workingDirectory, "--version");
        exitCode.Should().Be(0, $"Maven 3.6+ and a JDK 21+ are required. Install them, set JAVA_HOME, and add mvn to PATH.{Environment.NewLine}{output}");

        string[] lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? mavenVersionLine = lines.FirstOrDefault(line => line.StartsWith("Apache Maven ", StringComparison.Ordinal));
        string mavenVersionText = mavenVersionLine is null ? string.Empty : mavenVersionLine["Apache Maven ".Length..].Split(' ')[0];
        if (!Version.TryParse(mavenVersionText, out Version? mavenVersion) || mavenVersion < new Version(3, 6))
        {
            throw new InvalidOperationException($"Maven 3.6+ is required; detected '{mavenVersionText}'.");
        }

        string? javaVersionLine = lines.FirstOrDefault(line => line.StartsWith("Java version: ", StringComparison.Ordinal));
        string javaVersionText = javaVersionLine is null
            ? string.Empty
            : javaVersionLine["Java version: ".Length..].Split(',')[0].Trim();
        string javaMajorText = javaVersionText.Split('.')[0];
        if (!int.TryParse(javaMajorText, out int javaMajor) || javaMajor < 21)
        {
            throw new InvalidOperationException($"JDK 21 or later is required; Maven is using Java '{javaVersionText}'.");
        }

        string? javaHomeLine = lines.FirstOrDefault(line => line.StartsWith("Java home: ", StringComparison.Ordinal));
        const string RuntimePrefix = ", runtime: ";
        int runtimeIndex = javaVersionLine?.IndexOf(RuntimePrefix, StringComparison.Ordinal) ?? -1;
        string? runtimeJavaHome = runtimeIndex < 0 || javaVersionLine is null
            ? null
            : javaVersionLine[(runtimeIndex + RuntimePrefix.Length)..];
        string javaHome = javaHomeLine is not null
            ? javaHomeLine["Java home: ".Length..]
            : runtimeJavaHome ?? string.Empty;
        string javac = Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        File.Exists(javac).Should().BeTrue($"Maven must run under a JDK with javac available at '{javac}'.");
    }

    private static JsonDocument ReadFunctionMetadata(string staged, string function)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(staged, function, "function.json")));

    private static JsonElement GetBinding(JsonDocument metadata, string type)
        => metadata.RootElement.GetProperty("bindings").EnumerateArray().Single(binding => binding.GetProperty("type").GetString() == type);

    private sealed class MavenFactAttribute : FactAttribute
    {
        public MavenFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
            => Explicit = true;
    }
}
