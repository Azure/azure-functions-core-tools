// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Python.Tests;

public sealed class PythonTemplateTests : IAsyncLifetime
{
    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData("func-python", "project", "Azure.Functions.Cli.Python.Project.Python")]
    [InlineData("httptrigger", "item", "Azure.Functions.Cli.Python.HttpTrigger.Python")]
    [InlineData("timertrigger", "item", "Azure.Functions.Cli.Python.TimerTrigger.Python")]
    [InlineData("blobtrigger", "item", "Azure.Functions.Cli.Python.BlobTrigger.Python")]
    [InlineData("eventgridblobtrigger", "item", "Azure.Functions.Cli.Python.EventGridBlobTrigger.Python")]
    [InlineData("queuetrigger", "item", "Azure.Functions.Cli.Python.QueueTrigger.Python")]
    [InlineData("eventgridtrigger", "item", "Azure.Functions.Cli.Python.EventGridTrigger.Python")]
    [InlineData("eventhubtrigger", "item", "Azure.Functions.Cli.Python.EventHubTrigger.Python")]
    [InlineData("servicebusqueuetrigger", "item", "Azure.Functions.Cli.Python.ServiceBusQueueTrigger.Python")]
    [InlineData("servicebustopictrigger", "item", "Azure.Functions.Cli.Python.ServiceBusTopicTrigger.Python")]
    [InlineData("cosmosdbtrigger", "item", "Azure.Functions.Cli.Python.CosmosDBTrigger.Python")]
    public async Task Templates_AreDiscoveredFromWorkload(string shortName, string type, string identity)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        template.Identity.Should().Be(identity);
        template.TagsCollection["type"].Should().Be(type);
        template.TagsCollection["language"].Should().Be("Python");
        template.TagsCollection["stack"].Should().Be("python");
    }

    [Fact]
    public async Task Project_GeneratesUsableProjectWithoutTemplateMetadata()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("func-python", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("function_app.py");
        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Contain("app.register_functions(module.bp)");
        File.ReadAllText(Path.Combine(output, "requirements.txt")).Should().Contain("azure-functions");
        string[] ignoredFiles = File.ReadAllLines(Path.Combine(output, ".funcignore"));
        ignoredFiles.Should().Contain([".git*", "local.settings.json", ".venv/", "venv/"]);
        File.Exists(Path.Combine(output, "funcignore.txt")).Should().BeFalse();
        File.Exists(Path.Combine(output, ".gitignore")).Should().BeFalse();
        File.Exists(Path.Combine(output, "functions", "__init__.py")).Should().BeTrue();
        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.GetProperty("extensionBundle").GetProperty("id").GetString().Should().Be("Microsoft.Azure.Functions.ExtensionBundle");
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        AssertCleanOutput(output);
    }

    [Fact]
    public async Task Project_DefaultExclusions_OmitBuildAndUserFiles()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "content", "templates", "project");
        string packageRoot = Path.Combine(_host.Root, "templates");
        string projectRoot = Path.Combine(packageRoot, "project");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(projectRoot, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        string[] excludedFiles =
        [
            Path.Combine("bin", "artifact.dll"),
            Path.Combine("obj", "generated.txt"),
            "settings.user",
            "packages.lock.json",
        ];
        foreach (string relativePath in excludedFiles)
        {
            string path = Path.Combine(projectRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "excluded");
        }

        await using var host = new TemplateTestHost(packageRoot);
        ITemplateInfo template = await host.GetTemplateAsync("func-python", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await host.InstantiateAsync(
            template, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        foreach (string relativePath in excludedFiles)
        {
            File.Exists(Path.Combine(result.OutputBaseDirectory!, relativePath)).Should().BeFalse();
        }

        Directory.Exists(Path.Combine(result.OutputBaseDirectory!, ".template.config")).Should().BeFalse();
    }

    [Theory]
    [InlineData("anonymous", "ANONYMOUS")]
    [InlineData("function", "FUNCTION")]
    [InlineData("admin", "ADMIN")]
    public async Task HttpTrigger_AuthorizationLevel_GeneratesNamedBlueprint(string authorization, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "Order-API", new Dictionary<string, string?> { ["AuthorizationLevel"] = authorization },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_Order_API.py");
        string source = File.ReadAllText(Path.Combine(output, "functions", "function_Order_API.py"));
        source.Should().ContainAll("name=\"Order_API\"", "route=\"Order_API\"", $"func.AuthLevel.{expected}");
        AssertCleanOutput(output);
    }

    [Fact]
    public async Task HttpTrigger_InvalidAuthorizationLevel_IsRejected()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "Example", new Dictionary<string, string?> { ["AuthorizationLevel"] = "invalid" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
    }

    [Theory]
    [InlineData("httptrigger")]
    [InlineData("timertrigger")]
    [InlineData("blobtrigger")]
    [InlineData("eventgridblobtrigger")]
    [InlineData("queuetrigger")]
    [InlineData("eventgridtrigger")]
    [InlineData("eventhubtrigger")]
    [InlineData("servicebusqueuetrigger")]
    [InlineData("servicebustopictrigger")]
    [InlineData("cosmosdbtrigger")]
    public async Task Item_NameStartingWithDigit_PreservesValidRuntimeName(string shortName)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "123-Events", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", "function_123_Events.py")).Should().Contain("name=\"function_123_Events\"");
        AssertCleanOutput(result.OutputBaseDirectory!);
    }

    [Theory]
    [InlineData("_Probe", "function__Probe")]
    [InlineData("host", "function_host")]
    [InlineData("HOST", "function_HOST")]
    public async Task HttpTrigger_ReservedOrNonLetterName_PreservesValidNameAndRoute(string name, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", $"function_{name}.py")).Should().ContainAll($"name=\"{expected}\"", $"route=\"{expected}\"");
    }

    [Theory]
    [InlineData("EventGridFn", "EventGridFn")]
    [InlineData("host", "function_host")]
    [InlineData("123Probe", "function_123Probe")]
    public async Task EventGridTrigger_LocalEndpointComment_UsesRuntimeName(string name, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("eventgridtrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string path = Path.Combine(result.OutputBaseDirectory!, "functions", $"function_{name}.py");
        string source = File.ReadAllText(path).ReplaceLineEndings("\n");
        source.Should().ContainAll($"/runtime/webhooks/EventGrid?functionName={expected}\n", $"name=\"{expected}\"");
        if (expected == name)
        {
            source.Should().NotContain($"functionName=function_{name}");
        }
    }

    [Fact]
    public async Task HttpTrigger_AuthorizationLevel_DeclaresHostAliases()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", "httptrigger", ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        JsonElement symbol = host.RootElement.GetProperty("symbolInfo").GetProperty("AuthorizationLevel");
        symbol.GetProperty("longName").GetString().Should().Be("auth-level");
        symbol.GetProperty("shortName").GetString().Should().Be("a");
    }

    [Theory]
    [InlineData("blobtrigger",
        "@bp.blob_trigger(arg_name=\"blob\", path=\"samples-workitems/{name}\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("eventgridblobtrigger",
        "@bp.blob_trigger(arg_name=\"blob\", path=\"samples-workitems/{name}\", source=\"EventGrid\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("queuetrigger",
        "@bp.queue_trigger(arg_name=\"message\", queue_name=\"myqueue-items\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("eventgridtrigger", "@bp.event_grid_trigger(arg_name=\"event\")")]
    [InlineData("eventhubtrigger",
        "@bp.event_hub_message_trigger(arg_name=\"event\", event_hub_name=\"samples-workitems\", connection=\"EventHubConnection\")")]
    [InlineData("servicebusqueuetrigger",
        "@bp.service_bus_queue_trigger(arg_name=\"message\", queue_name=\"myqueue\", connection=\"ServiceBusConnection\")")]
    [InlineData("servicebustopictrigger",
        "topic_name=\"mytopic\",\n    subscription_name=\"mysubscription\",\n    connection=\"ServiceBusConnection\",")]
    [InlineData("cosmosdbtrigger",
        "connection=\"CosmosDBConnection\",\n    database_name=\"databaseName\",\n    container_name=\"containerName\",\n    lease_container_name=\"leases\",")]
    public async Task Item_Generation_SubstitutesNameAndDefaultBindingSettings(string shortName, string trigger)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "Order-Events", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_Order_Events.py");
        string source = File.ReadAllText(Path.Combine(output, "functions", "function_Order_Events.py")).ReplaceLineEndings("\n");
        source.Should().ContainAll("bp = func.Blueprint()", "name=\"Order_Events\"", trigger);
        source.Should().NotContainAny("ConnectionValue", "PathValue", "NameValue");
        AssertCleanOutput(output);
    }

    [Theory]
    [InlineData("blobtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("blobtrigger", "Path", "path", "path=\"MySetting/{name}\"")]
    [InlineData("eventgridblobtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("eventgridblobtrigger", "Path", "path", "path=\"MySetting/{name}\"")]
    [InlineData("queuetrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("queuetrigger", "QueueName", "queue-name", "queue_name=\"MySetting\"")]
    [InlineData("eventhubtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("eventhubtrigger", "EventHubName", "event-hub-name", "event_hub_name=\"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "QueueName", "queue-name", "queue_name=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "TopicName", "topic-name", "topic_name=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "SubscriptionName", "subscription-name", "subscription_name=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "DatabaseName", "database-name", "database_name=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "ContainerName", "container-name", "container_name=\"MySetting\"")]
    public async Task Item_BindingParameter_SubstitutesValueAndDeclaresHostAlias(string shortName, string symbol, string longName, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "Example", new Dictionary<string, string?> { [symbol] = "MySetting" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", "function_Example.py")).Should().Contain(expected);
        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", shortName, ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        host.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(longName);
    }

    [Fact]
    public async Task Items_CoexistInGeneratedProjectWithoutReplacingApplication()
    {
        ITemplateInfo project = await _host.GetTemplateAsync("func-python", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateInfo http = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateInfo timer = await _host.GetTemplateAsync("timertrigger", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult projectResult = await _host.InstantiateAsync(
            project, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string app = File.ReadAllText(Path.Combine(output, "function_app.py"));

        ITemplateCreationResult httpResult = await _host.InstantiateAsync(
            http, "GetOrders", outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult timerResult = await _host.InstantiateAsync(
            timer, "Cleanup", outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);

        httpResult.Status.Should().Be(CreationResultStatus.Success, httpResult.ErrorMessage);
        timerResult.Status.Should().Be(CreationResultStatus.Success, timerResult.ErrorMessage);
        timerResult.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_Cleanup.py");
        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Be(app);
        File.ReadAllText(Path.Combine(output, "functions", "function_GetOrders.py"))
            .Should().ContainAll("name=\"GetOrders\"", "func.AuthLevel.FUNCTION");
        File.ReadAllText(Path.Combine(output, "functions", "function_Cleanup.py"))
            .Should().ContainAll("name=\"Cleanup\"", "schedule=\"0 */5 * * * *\"", "func.Blueprint()");
        AssertCleanOutput(output);
    }

    [Fact]
    public async Task TriggerItems_AreAddedAsSeparateBlueprintModules()
    {
        string[] shortNames =
        [
            "blobtrigger", "eventgridblobtrigger", "queuetrigger", "eventgridtrigger",
            "eventhubtrigger", "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger",
        ];
        ITemplateInfo project = await _host.GetTemplateAsync("func-python", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult projectResult = await _host.InstantiateAsync(
            project, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string app = File.ReadAllText(Path.Combine(output, "function_app.py"));

        foreach (string shortName in shortNames)
        {
            ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);
            ITemplateCreationResult result = await _host.InstantiateAsync(
                template, shortName, outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);
            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        }

        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Be(app);
        foreach (string shortName in shortNames)
        {
            File.ReadAllText(Path.Combine(output, "functions", $"function_{shortName}.py"))
                .Should().ContainAll($"name=\"{shortName}\"", "func.Blueprint()");
        }

        AssertCleanOutput(output);
    }

    private static void AssertCleanOutput(string output)
    {
        Directory.GetDirectories(output, ".template.config", SearchOption.AllDirectories).Should().BeEmpty();
        foreach (string file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            File.ReadAllText(file).Should().NotContainAny("FunctionName", "RuntimeName");
        }
    }
}
