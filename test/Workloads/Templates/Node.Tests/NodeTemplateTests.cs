// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Node.Tests;

public sealed class NodeTemplateTests : IAsyncLifetime
{
    private const string JavaScript = "JavaScript";
    private const string TypeScript = "TypeScript";
    private const string StableBundleId = "Microsoft.Azure.Functions.ExtensionBundle";

    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"));

    public static TheoryData<string, string, string, string[]> CoreTriggerCases
    {
        get
        {
            TheoryData<string, string, string, string[]> cases = [];
            foreach (string language in new[] { JavaScript, TypeScript })
            {
                cases.Add(language, "blobtrigger", "storageBlob", ["path: 'samples-workitems/{name}'", "connection: 'AzureWebJobsStorage'"]);
                cases.Add(language, "eventgridblobtrigger", "storageBlob", ["path: 'samples-workitems/{name}'", "connection: 'AzureWebJobsStorage'", "source: 'EventGrid'"]);
                cases.Add(language, "queuetrigger", "storageQueue", ["queueName: 'myqueue-items'", "connection: 'AzureWebJobsStorage'"]);
                cases.Add(language, "eventgridtrigger", "eventGrid", []);
                cases.Add(language, "eventhubtrigger", "eventHub", ["eventHubName: 'samples-workitems'", "connection: 'EventHubConnection'", "consumerGroup: '$Default'", "cardinality: 'many'"]);
                cases.Add(language, "servicebusqueuetrigger", "serviceBusQueue", ["queueName: 'myqueue'", "connection: 'ServiceBusConnection'"]);
                cases.Add(language, "servicebustopictrigger", "serviceBusTopic", ["topicName: 'mytopic'", "subscriptionName: 'mysubscription'", "connection: 'ServiceBusConnection'"]);
                cases.Add(language, "cosmosdbtrigger", "cosmosDB", ["databaseName: 'databaseName'", "containerName: 'containerName'", "connection: 'CosmosDBConnection'", "leaseContainerName: 'leases'", "createLeaseContainerIfNotExists: true"]);
            }

            return cases;
        }
    }

    public static TheoryData<string, string, string, string, string> CoreTriggerParameterCases
    {
        get
        {
            TheoryData<string, string, string, string, string> cases = [];
            (string Template, string Symbol, string Alias, string Option)[] parameters =
            [
                ("blobtrigger", "Connection", "connection", "connection"),
                ("blobtrigger", "Path", "path", "path"),
                ("eventgridblobtrigger", "Connection", "connection", "connection"),
                ("eventgridblobtrigger", "Path", "path", "path"),
                ("queuetrigger", "Connection", "connection", "connection"),
                ("queuetrigger", "QueueName", "queue-name", "queueName"),
                ("eventhubtrigger", "Connection", "connection", "connection"),
                ("eventhubtrigger", "EventHubName", "event-hub-name", "eventHubName"),
                ("eventhubtrigger", "ConsumerGroup", "consumer-group", "consumerGroup"),
                ("servicebusqueuetrigger", "Connection", "connection", "connection"),
                ("servicebusqueuetrigger", "QueueName", "queue-name", "queueName"),
                ("servicebustopictrigger", "Connection", "connection", "connection"),
                ("servicebustopictrigger", "TopicName", "topic-name", "topicName"),
                ("servicebustopictrigger", "SubscriptionName", "subscription-name", "subscriptionName"),
                ("cosmosdbtrigger", "Connection", "connection", "connection"),
                ("cosmosdbtrigger", "DatabaseName", "database-name", "databaseName"),
                ("cosmosdbtrigger", "ContainerName", "container-name", "containerName")
            ];
            foreach (string language in new[] { JavaScript, TypeScript })
            {
                foreach ((string Template, string Symbol, string Alias, string Option) parameter in parameters)
                {
                    cases.Add(language, parameter.Template, parameter.Symbol, parameter.Alias, parameter.Option);
                }
            }

            return cases;
        }
    }

    public static TheoryData<string, string> ItemCases
    {
        get
        {
            TheoryData<string, string> cases = [];
            foreach (string language in new[] { JavaScript, TypeScript })
            {
                foreach (string shortName in ItemShortNames)
                {
                    cases.Add(language, shortName);
                }
            }

            return cases;
        }
    }

    public static TheoryData<string, string, string> ItemInProjectSubdirectoryCases
    {
        get
        {
            TheoryData<string, string, string> cases = [];
            foreach (string language in new[] { JavaScript, TypeScript })
            {
                foreach (string shortName in ItemShortNames)
                {
                    foreach (string output in new[] { "my/preferred/path", "src/functions", "src/functions/child" })
                    {
                        cases.Add(language, shortName, output);
                    }
                }
            }

            return cases;
        }
    }

    private static string[] ItemShortNames =>
    [
        "httptrigger", "timertrigger", "blobtrigger", "eventgridblobtrigger", "queuetrigger",
        "eventgridtrigger", "eventhubtrigger", "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger"
    ];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData("func-proj", "project")]
    [InlineData("httptrigger", "item")]
    [InlineData("timertrigger", "item")]
    [InlineData("blobtrigger", "item")]
    [InlineData("eventgridblobtrigger", "item")]
    [InlineData("queuetrigger", "item")]
    [InlineData("eventgridtrigger", "item")]
    [InlineData("eventhubtrigger", "item")]
    [InlineData("servicebusqueuetrigger", "item")]
    [InlineData("servicebustopictrigger", "item")]
    [InlineData("cosmosdbtrigger", "item")]
    public async Task Discovery_SharedShortName_ExposesDistinctVariantPerLanguage(string shortName, string type)
    {
        ITemplateInfo javaScript = await GetTemplateAsync(shortName, JavaScript, type);
        ITemplateInfo typeScript = await GetTemplateAsync(shortName, TypeScript, type);

        javaScript.Identity.Should().EndWith(".JavaScript");
        typeScript.Identity.Should().EndWith(".TypeScript");
        javaScript.GroupIdentity.Should().NotBeNullOrWhiteSpace().And.Be(typeScript.GroupIdentity);
    }

    [Theory]
    [InlineData("javascript", JavaScript)]
    [InlineData("typescript", TypeScript)]
    public async Task Project_LanguageShortName_ResolvesSameTemplateAsSharedShortName(string shortName, string language)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "project");
        ITemplateInfo shared = await GetTemplateAsync("func-proj", language, "project");

        template.Identity.Should().Be(shared.Identity);
    }

    [Theory]
    [InlineData(JavaScript, false, false)]
    [InlineData(JavaScript, true, true)]
    [InlineData(TypeScript, false, false)]
    [InlineData(TypeScript, true, true)]
    public async Task Project_Options_GenerateConsistentStandaloneProject(string language, bool noHttp, bool noBundle)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", language, "project");
        Dictionary<string, string?> parameters = [];
        if (noHttp)
        {
            parameters["NoHttp"] = "true";
        }

        if (noBundle)
        {
            parameters["NoBundle"] = "true";
        }

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "My Sample.App", parameters, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        bool isTypeScript = language == TypeScript;
        string extension = ExtensionFor(language);

        using var package = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "package.json")));
        JsonElement root = package.RootElement;
        root.GetProperty("name").GetString().Should().Be("my-sample.app");
        root.GetProperty("main").GetString().Should().Be(isTypeScript ? "dist/src/functions/*.js" : "src/functions/*.js");
        root.GetProperty("dependencies").TryGetProperty("@azure/functions", out _).Should().BeTrue();
        JsonElement scripts = root.GetProperty("scripts");
        scripts.GetProperty("start").GetString().Should().Be("azfunc start");
        scripts.TryGetProperty("build", out _).Should().Be(isTypeScript);
        root.TryGetProperty("devDependencies", out JsonElement devDependencies).Should().Be(isTypeScript);
        if (isTypeScript)
        {
            devDependencies.TryGetProperty("typescript", out _).Should().BeTrue();
            devDependencies.TryGetProperty("@types/node", out _).Should().BeTrue();
            scripts.GetProperty("build").GetString().Should().Be("npm run clean && tsc");
            scripts.GetProperty("clean").GetString().Should().Be("rimraf dist");
            scripts.TryGetProperty("prestart", out _).Should().BeFalse();
        }

        File.Exists(Path.Combine(output, "tsconfig.json")).Should().Be(isTypeScript);
        if (isTypeScript)
        {
            File.ReadAllText(Path.Combine(output, "src", "NoFunctions.ts")).Should().Contain("export {};");
        }

        File.Exists(Path.Combine(output, ".funcignore")).Should().BeTrue();
        File.Exists(Path.Combine(output, "src", "functions", $"HelloWorld.{extension}")).Should().Be(!noHttp);

        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.TryGetProperty("extensionBundle", out JsonElement bundle).Should().Be(!noBundle);
        if (!noBundle)
        {
            bundle.GetProperty("id").GetString().Should().Be(StableBundleId);
            bundle.GetProperty("version").GetString().Should().Be("[4.*, 5.0.0)");
        }

        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        File.Exists(Path.Combine(output, ".gitignore")).Should().BeFalse();

        IPostAction action = result.CreationResult!.PostActions.Should().ContainSingle().Subject;
        action.ActionId.Should().Be(new Guid("210D431B-A78B-4D2F-B762-4ED3E3EA9025"));
        action.ContinueOnError.Should().BeFalse();
        using var actionFiles = JsonDocument.Parse(action.Args["files"]);
        actionFiles.RootElement.EnumerateArray().Select(file => file.GetString()).Should().Equal("package.json");
        action.ManualInstructions.Should().Contain("npm install");

        AssertNoTemplateArtifacts(output);
    }

    [Theory]
    [InlineData(JavaScript, "Stable", CreationResultStatus.Success, StableBundleId)]
    [InlineData(JavaScript, "Preview", CreationResultStatus.Success, StableBundleId + ".Preview")]
    [InlineData(TypeScript, "Experimental", CreationResultStatus.Success, StableBundleId + ".Experimental")]
    [InlineData(TypeScript, "Nightly", CreationResultStatus.InvalidParamValues, null)]
    public async Task Project_BundlesChannel_ValidatesAndSubstitutesBundleId(
        string language, string channel, CreationResultStatus expectedStatus, string? expectedId)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", language, "project");

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "bundleapp", new Dictionary<string, string?> { ["BundlesChannel"] = channel }, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(expectedStatus, result.ErrorMessage);
        if (expectedStatus == CreationResultStatus.Success)
        {
            using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "host.json")));
            host.RootElement.GetProperty("extensionBundle").GetProperty("id").GetString().Should().Be(expectedId);
        }
    }

    [Theory]
    [InlineData(JavaScript, "httptrigger")]
    [InlineData(TypeScript, "httptrigger")]
    [InlineData(JavaScript, "timertrigger")]
    [InlineData(TypeScript, "timertrigger")]
    public async Task Item_Generation_ReplacesFunctionNameInFileAndRegistration(string language, string shortName)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "MyFunction", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        string relativePath = $"src/functions/MyFunction.{ExtensionFor(language)}";
        result.CreationResult!.PrimaryOutputs.Should().ContainSingle().Which.Path.Replace('\\', '/').Should().Be(relativePath);
        Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Should().ContainSingle()
            .Which.Should().Be(Path.GetFullPath(Path.Combine(output, relativePath)));

        string source = File.ReadAllText(Path.Combine(output, relativePath));
        source.Should().Contain(language == TypeScript ? "from '@azure/functions'" : "require('@azure/functions')");
        if (shortName == "httptrigger")
        {
            source.Should().ContainAll("app.http('MyFunction'", "Hello, ${name}!");
        }
        else
        {
            source.Should().ContainAll("app.timer('MyFunction'", "schedule: '0 */5 * * * *'");
        }

        result.CreationResult.PostActions.Should().BeEmpty();
        AssertNoTemplateArtifacts(output);
    }

    [Theory]
    [MemberData(nameof(CoreTriggerCases))]
    public async Task CoreTrigger_Generation_ReplacesNameAndUsesExpectedBindingDefaults(
        string language, string shortName, string registration, string[] defaults)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "MyFunction", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        string relativePath = $"src/functions/MyFunction.{ExtensionFor(language)}";
        result.CreationResult!.PrimaryOutputs.Should().ContainSingle().Which.Path.Replace('\\', '/').Should().Be(relativePath);
        Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Should().ContainSingle()
            .Which.Should().Be(Path.GetFullPath(Path.Combine(output, relativePath)));
        string source = File.ReadAllText(Path.Combine(output, relativePath));
        source.Should().Contain(language == TypeScript ? "from '@azure/functions'" : "require('@azure/functions')");
        source.Should().Contain($"app.{registration}('MyFunction'");
        foreach (string expected in defaults)
        {
            source.Should().Contain(expected);
        }

        if (shortName == "cosmosdbtrigger")
        {
            source.Should().NotContainAny("connectionStringSetting", "collectionName", "createLeaseCollectionIfNotExists");
        }

        result.CreationResult.PostActions.Should().BeEmpty();
        AssertNoTemplateArtifacts(output);
    }

    [Theory]
    [MemberData(nameof(CoreTriggerParameterCases))]
    public async Task CoreTrigger_Parameter_SubstitutesValueAndDeclaresHostAlias(
        string language, string shortName, string symbol, string alias, string option)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");
        Dictionary<string, string?> parameters = new() { [symbol] = "custom-value" };

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "MyFunction", parameters, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "src", "functions", $"MyFunction.{ExtensionFor(language)}"));
        string suffix = symbol == "Path" ? "/{name}" : string.Empty;
        source.Should().Contain($"{option}: 'custom-value{suffix}'");
        string path = Path.Combine(
            AppContext.BaseDirectory, "content", "templates", language.ToLowerInvariant(), shortName, ".template.config", "func.host.json");
        using var metadata = JsonDocument.Parse(File.ReadAllText(path));
        metadata.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(alias);
        AssertNoTemplateArtifacts(result.OutputBaseDirectory!);
    }

    [Theory]
    [InlineData(JavaScript, null, "function", CreationResultStatus.Success)]
    [InlineData(JavaScript, "anonymous", "anonymous", CreationResultStatus.Success)]
    [InlineData(JavaScript, "admin", "admin", CreationResultStatus.Success)]
    [InlineData(JavaScript, "invalid", null, CreationResultStatus.InvalidParamValues)]
    [InlineData(TypeScript, null, "function", CreationResultStatus.Success)]
    [InlineData(TypeScript, "anonymous", "anonymous", CreationResultStatus.Success)]
    [InlineData(TypeScript, "admin", "admin", CreationResultStatus.Success)]
    [InlineData(TypeScript, "invalid", null, CreationResultStatus.InvalidParamValues)]
    public async Task HttpTrigger_AuthLevel_ValidatesAndSubstitutes(
        string language, string? authLevel, string? expectedAuthLevel, CreationResultStatus expectedStatus)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger", language, "item");
        Dictionary<string, string?> parameters = [];
        if (authLevel is not null)
        {
            parameters["AuthLevel"] = authLevel;
        }

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "MyFunction", parameters, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(expectedStatus, result.ErrorMessage);
        if (expectedStatus == CreationResultStatus.Success)
        {
            string source = File.ReadAllText(Path.Combine(
                result.OutputBaseDirectory!, "src", "functions", $"MyFunction.{ExtensionFor(language)}"));
            source.Should().Contain($"authLevel: '{expectedAuthLevel}'");
            AssertNoTemplateArtifacts(result.OutputBaseDirectory!);
        }
    }

    [Theory]
    [InlineData(JavaScript)]
    [InlineData(TypeScript)]
    public void HttpTrigger_ExposesAuthLevelAliases(string language)
    {
        string templateLanguage = language == JavaScript ? "javascript" : "typescript";
        string path = Path.Combine(
            AppContext.BaseDirectory, "content", "templates", templateLanguage, "httptrigger", ".template.config", "func.host.json");
        using var metadata = JsonDocument.Parse(File.ReadAllText(path));

        JsonElement symbol = metadata.RootElement.GetProperty("symbolInfo").GetProperty("AuthLevel");
        symbol.GetProperty("longName").GetString().Should().Be("auth-level");
        symbol.GetProperty("shortName").GetString().Should().Be("a");
    }

    [Theory]
    [InlineData(JavaScript)]
    [InlineData(TypeScript)]
    public async Task Items_AddedToGeneratedProject_DoNotOverwriteExistingFunctions(string language)
    {
        string extension = ExtensionFor(language);
        string project = Path.Combine(_host.OutputDirectory, "app");
        string functions = Path.Combine(project, "src", "functions");
        ITemplateInfo projectTemplate = await GetTemplateAsync("func-proj", language, "project");
        ITemplateInfo http = await GetTemplateAsync("httptrigger", language, "item");
        ITemplateInfo timer = await GetTemplateAsync("timertrigger", language, "item");
        ITemplateCreationResult created = await _host.InstantiateAsync(projectTemplate, "app", outputDirectory: project, cancellationToken: TestContext.Current.CancellationToken);
        created.Status.Should().Be(CreationResultStatus.Success, created.ErrorMessage);
        string helloWorld = File.ReadAllText(Path.Combine(functions, $"HelloWorld.{extension}"));

        ITemplateCreationResult httpResult = await _host.InstantiateAsync(http, "Greeting", outputDirectory: project, cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult timerResult = await _host.InstantiateAsync(timer, "Cleanup", outputDirectory: project, cancellationToken: TestContext.Current.CancellationToken);

        httpResult.Status.Should().Be(CreationResultStatus.Success, httpResult.ErrorMessage);
        timerResult.Status.Should().Be(CreationResultStatus.Success, timerResult.ErrorMessage);
        httpResult.CreationEffects!.FileChanges.Should().OnlyContain(change => change.ChangeKind == ChangeKind.Create);
        timerResult.CreationEffects!.FileChanges.Should().OnlyContain(change => change.ChangeKind == ChangeKind.Create);
        string[] coreTriggers =
        [
            "blobtrigger", "eventgridblobtrigger", "queuetrigger", "eventgridtrigger",
            "eventhubtrigger", "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger"
        ];
        foreach (string shortName in coreTriggers)
        {
            ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");
            ITemplateCreationResult result = await _host.InstantiateAsync(
                template, shortName, outputDirectory: project, cancellationToken: TestContext.Current.CancellationToken);
            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
            result.CreationEffects!.FileChanges.Should().ContainSingle().Which.ChangeKind.Should().Be(ChangeKind.Create);
            File.Exists(Path.Combine(functions, $"{shortName}.{extension}")).Should().BeTrue();
        }

        File.ReadAllText(Path.Combine(functions, $"HelloWorld.{extension}")).Should().Be(helloWorld);
        Directory.EnumerateFiles(functions).Select(Path.GetFileName).Should().BeEquivalentTo(
            new[] { $"HelloWorld.{extension}", $"Greeting.{extension}", $"Cleanup.{extension}" }
                .Concat(coreTriggers.Select(shortName => $"{shortName}.{extension}")));
        File.ReadAllText(Path.Combine(functions, $"Greeting.{extension}")).Should().Contain("app.http('Greeting'");
        File.ReadAllText(Path.Combine(functions, $"Cleanup.{extension}")).Should().Contain("app.timer('Cleanup'");
    }

    [Theory]
    [MemberData(nameof(ItemCases))]
    public async Task Item_OutputAtProjectRoot_CreatesFunctionUnderSrcFunctions(string language, string shortName)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");
        string project = Path.Combine(_host.OutputDirectory, "app");
        Directory.CreateDirectory(project);

        ITemplateCreationResult result = await _host.InstantiateInProjectAsync(
            template, "MyFunction", project, project, TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string relativePath = $"src/functions/MyFunction.{ExtensionFor(language)}";
        result.CreationResult!.PrimaryOutputs.Should().ContainSingle().Which.Path.Replace('\\', '/').Should().Be(relativePath);
        Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories).Should().ContainSingle()
            .Which.Should().Be(Path.GetFullPath(Path.Combine(project, relativePath)));
        AssertNoTemplateArtifacts(project);
    }

    [Theory]
    [MemberData(nameof(ItemInProjectSubdirectoryCases))]
    public async Task Item_OutputInProjectSubdirectory_CreatesFunctionDirectlyInOutput(string language, string shortName, string output)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, language, "item");
        string project = Path.Combine(_host.OutputDirectory, "app");
        string destination = Path.GetFullPath(Path.Combine(project, output));
        Directory.CreateDirectory(destination);

        ITemplateCreationResult result = await _host.InstantiateInProjectAsync(
            template, "MyFunction", project, destination, TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string fileName = $"MyFunction.{ExtensionFor(language)}";
        result.CreationResult!.PrimaryOutputs.Should().ContainSingle().Which.Path.Replace('\\', '/').Should().Be(fileName);
        Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories).Should().ContainSingle()
            .Which.Should().Be(Path.Combine(destination, fileName));
        File.ReadAllText(Path.Combine(destination, fileName)).Should().Contain("('MyFunction'");
        AssertNoTemplateArtifacts(project);
    }

    private static string ExtensionFor(string language) => language == TypeScript ? "ts" : "js";

    private static void AssertNoTemplateArtifacts(string output)
    {
        Directory.EnumerateDirectories(output, ".template.config", SearchOption.AllDirectories).Should().BeEmpty();
        foreach (string file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            File.ReadAllText(file).Should().NotContainAny(
                "#if", "#endif", "functions-project", "HttpFunction", "TimerFunction", "NoHttp", "NoBundle", "BundlesChannel",
                "BlobFunction", "EventGridFunction", "EventHubFunction", "QueueFunction", "CosmosDBFunction",
                "ConnectionValue", "PathValue", "QueueNameValue", "EventHubNameValue", "ConsumerGroupValue",
                "TopicNameValue", "SubscriptionNameValue", "DatabaseNameValue", "ContainerNameValue");
        }
    }

    private async Task<ITemplateInfo> GetTemplateAsync(string shortName, string language, string type)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, language, TestContext.Current.CancellationToken);
        template.TagsCollection["type"].Should().Be(type);
        template.TagsCollection["language"].Should().Be(language);
        template.TagsCollection["stack"].Should().Be("node");
        return template;
    }
}
