// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.TestHelpers.Templates;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.FileProviders;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using Microsoft.TemplateEngine.Edge;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Utils;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates;

/// <summary>
/// Shares in-memory template sources and hives within one test.
/// </summary>
internal sealed class TemplateFixtures
{
    public const string ItemTemplateIdentity = "Func.Tests.Item";
    public const string ItemTemplateShortName = "func-tests-item";
    public const string ProjectTemplateIdentity = "Func.Tests.Project";
    public const string ProjectTemplateShortName = "func-tests-project";
    public const string InitProjectTemplateIdentity = "Func.Tests.InitProject";
    public const string InitProjectTemplateShortName = "func-python";
    public const string OtherTypeTemplateIdentity = "Func.Tests.OtherType";
    public const string UntypedTemplateIdentity = "Func.Tests.Untyped";

    private readonly Dictionary<string, IPhysicalFileSystem> _fileSystems = [];
    private readonly Dictionary<string, string> _sourceDirectories = [];
    private readonly string _sourceRoot = Path.Combine(Path.GetTempPath(), "func-template-sources-" + Guid.NewGuid().ToString("N"));

    public TemplateFixtures()
    {
        using FuncTemplateEngineHost host = new(new TemplateEngineContext(WorkingDirectory.FromExplicit(_sourceRoot)), []);
        host.VirtualizeDirectory(_sourceRoot);
        SourceFileSystem = host.FileSystem;
    }

    public IPhysicalFileSystem SourceFileSystem { get; }

    public ITemplaterFactory CreateEmptyTemplaterFactory()
        => CreateTemplaterFactory(
            Path.Combine(Path.GetTempPath(), "func-init-template-tests", Guid.NewGuid().ToString("N")));

    public ITemplaterFactory CreateTemplaterFactory(
        string home, IEnumerable<ICoreTemplateComponent>? components = null, IInteractionService? interaction = null)
    {
        interaction ??= Substitute.For<IInteractionService>();
        ICoreTemplateComponent dispatcher = Substitute.For<ICoreTemplateComponent>();
        dispatcher.InterfaceType.Returns(typeof(PostActionDispatcher));
        dispatcher.Instance.Returns(new PostActionDispatcher(interaction));
        return CreateFactory(
            new CliConfigurationPathsOptions(home),
            new FuncTemplateComponentsProvider([dispatcher, .. components ?? []], [], interaction));
    }

    public ITemplaterFactory CreateFactory(CliConfigurationPathsOptions paths, IFuncTemplateComponentProvider components)
        => new VirtualizedTemplaterFactory(paths, components, GetFileSystem(Path.Combine(paths.Home, "templates")));

    public Templater CreateTemplater(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components)
        => new(context, CreateSettings(context, settingsLocation, components));

    public EngineEnvironmentSettings CreateSettings(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components)
        => new(CreateHost(context, settingsLocation, components),
            settingsLocation: settingsLocation,
            environment: new TemplateEngineEnvironment());

    private ITemplateEngineHost CreateHost(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components)
        => new VirtualizedTemplateEngineHost(context, components, GetFileSystem(settingsLocation));

    public IPhysicalFileSystem GetFileSystem(string settingsLocation)
    {
        if (!_fileSystems.TryGetValue(settingsLocation, out IPhysicalFileSystem? fileSystem))
        {
            fileSystem = new InMemoryFileSystem(settingsLocation, SourceFileSystem);
            _fileSystems.Add(settingsLocation, fileSystem);
        }

        return fileSystem;
    }

    public IFileSystem CreateInstallerFileSystem(string settingsLocation)
    {
        IPhysicalFileSystem storage = GetFileSystem(settingsLocation);
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.FileExists(Arg.Any<string>()).Returns(call => storage.FileExists(call.Arg<string>()));
        fileSystem.DirectoryExists(Arg.Any<string>()).Returns(call => storage.DirectoryExists(call.Arg<string>()));
        fileSystem.When(fs => fs.CreateDirectory(Arg.Any<string>())).Do(call => storage.CreateDirectory(call.Arg<string>()));
        fileSystem.When(fs => fs.DeleteDirectory(Arg.Any<string>())).Do(call => storage.DirectoryDelete(call.Arg<string>(), true));
        fileSystem.When(fs => fs.DeleteFile(Arg.Any<string>())).Do(call =>
        {
            string path = call.Arg<string>();
            if (storage.DirectoryExists(path))
            {
                throw new IOException("Cannot delete a directory as a file.");
            }

            storage.FileDelete(path);
        });
        fileSystem.When(fs => fs.MoveFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())).Do(call =>
        {
            storage.FileCopy(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<bool>(2));
            storage.FileDelete(call.ArgAt<string>(0));
        });
        fileSystem.CreateTempDirectory(Arg.Any<string>()).Returns(call =>
        {
            string path = Path.Combine(call.Arg<string>(), Path.GetRandomFileName());
            storage.CreateDirectory(path);
            return new TempDirectory(path, fileSystem);
        });
        fileSystem.SaveStreamToFileAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await using Stream target = storage.CreateFile(call.Arg<string>());
            await call.Arg<Stream>().CopyToAsync(target, call.Arg<CancellationToken>());
        });
        fileSystem.GetFileInfo(Arg.Any<string>()).Returns(call =>
        {
            string path = call.Arg<string>();
            IFileInfo info = Substitute.For<IFileInfo>();
            info.PhysicalPath.Returns(path);
            info.Exists.Returns(_ => storage.FileExists(path));
            info.LastModified.Returns(_ => new DateTimeOffset(storage.GetLastWriteTimeUtc(path)));
            return info;
        });
        return fileSystem;
    }

    /// <summary>
    /// Writes a folder package with one item template, one basic project template, and two templates without an item
    /// or project type, and returns its path.
    /// </summary>
    public string WriteBasicPackage(string parentDirectory, string? itemHostJson = null)
    {
        string packageDirectory = Path.Combine(GetSourceDirectory(parentDirectory), "basic-templates");

        WriteTemplate(
            Path.Combine(packageDirectory, "item"),
            $$"""
            {
              "$schema": "http://json.schemastore.org/template",
              "author": "func-tests",
              "classifications": [ "Test" ],
              "identity": "{{ItemTemplateIdentity}}",
              "name": "Func Tests Item",
              "shortName": "{{ItemTemplateShortName}}",
              "tags": { "type": "item" },
              "sourceName": "ItemFunction"
            }
            """,
            ("ItemFunction.txt", "ItemFunction content"),
            ("func.host.json", itemHostJson ?? """
                {
                  "symbolInfo": {
                    "AuthorizationLevel": { "longName": "auth-level", "shortName": "a" }
                  },
                  "usageExamples": [ "func new --auth-level anonymous" ]
                }
                """),
            ("dotnetcli.host.json", """{"symbolInfo":{"AuthorizationLevel":{"longName":"dotnet-auth"}},"isHidden":true}"""));

        WriteTemplate(
            Path.Combine(packageDirectory, "project"),
            $$"""
            {
              "$schema": "http://json.schemastore.org/template",
              "author": "func-tests",
              "classifications": [ "Test" ],
              "identity": "{{ProjectTemplateIdentity}}",
              "name": "Func Tests Project",
              "shortName": "{{ProjectTemplateShortName}}",
              "tags": { "type": "project", "language": "python" },
              "sourceName": "FuncProject"
            }
            """,
            ("host.json", """{ "version": "2.0" }"""));

        WriteTemplate(
            Path.Combine(packageDirectory, "other-type"),
            $$"""
            {
              "identity": "{{OtherTypeTemplateIdentity}}",
              "name": "Func Tests Other Type",
              "shortName": "func-tests-other-type",
              "tags": { "type": "solution" }
            }
            """,
            ("OtherType.txt", "OtherType content"));

        WriteTemplate(
            Path.Combine(packageDirectory, "untyped"),
            $$"""
            {
              "identity": "{{UntypedTemplateIdentity}}",
              "name": "Func Tests Untyped",
              "shortName": "func-tests-untyped"
            }
            """,
            ("Untyped.txt", "Untyped content"));

        return packageDirectory;
    }

    public string WriteItemPackage(string parentDirectory, string identity, string name)
    {
        string packageDirectory = Path.Combine(GetSourceDirectory(parentDirectory), "item-template");
        WriteTemplate(
            packageDirectory,
            $$"""
            {
              "identity": "{{identity}}",
              "name": "{{name}}",
              "shortName": "func-tests-item",
              "tags": { "type": "item" }
            }
            """,
            ("Function.txt", "Function content"));

        return packageDirectory;
    }

    public string WriteInitProjectPackage(
        string parentDirectory,
        string shortName = InitProjectTemplateShortName,
        string language = "python",
        string alternateShortName = "func-python-alternative",
        string alternateIdentity = $"{InitProjectTemplateIdentity}.Alternative",
        string targetFrameworkAlias = "target-framework",
        string targetFrameworkShortName = "tfm",
        string? binding = null,
        Guid? postActionId = null,
        string? constraints = null,
        string? extraOutput = null,
        string target = "./")
    {
        string packageDirectory = Path.Combine(GetSourceDirectory(parentDirectory), "init-templates");
        string bindingSymbol = binding is null
            ? string.Empty
            : $$""", "Binding": { "type": "bind", "binding": "{{binding}}" }""";
        string postActions = postActionId is null
            ? string.Empty
            : $$"""
                , "postActions": [
                  {
                    "actionId": "{{postActionId}}",
                    "description": "Restore test dependencies",
                    "continueOnError": true,
                    "manualInstructions": [ { "text": "Restore dependencies manually." } ]
                  }
                ]
                """;
        string constraintsJson = constraints is null ? string.Empty : $"\n  \"constraints\": {constraints},";
        string templateDirectory = Path.Combine(packageDirectory, "project");
        WriteTemplate(
            Path.Combine(packageDirectory, "project-alternative"),
            $$"""
            {
              "identity": "{{alternateIdentity}}",
              "name": "Alternative Python Project",
              "shortName": "{{alternateShortName}}",
              "tags": { "type": "project", "language": "{{language}}" }
            }
            """,
            ("Alternative.txt", "Alternative project"));

        WriteTemplate(
            templateDirectory,
            $$"""
            {
              "$schema": "http://json.schemastore.org/template",
              "identity": "{{InitProjectTemplateIdentity}}",
              "name": "Func Tests Init Project",
              "shortName": "{{shortName}}",
              "sourceName": "FunctionsProject",
              "tags": { "type": "project", "language": "{{language}}" },{{constraintsJson}}
              "symbols": {
                "TargetFramework": {
                  "type": "parameter",
                  "datatype": "choice",
                  "defaultValue": "net10.0",
                  "replaces": "net10.0",
                  "choices": [ { "choice": "net10.0" }, { "choice": "net11.0" } ]
                },
                "NoHttp": {
                  "type": "parameter",
                  "datatype": "bool",
                  "defaultValue": "false"
                },
                "NoTelemetry": {
                  "type": "parameter",
                  "datatype": "bool",
                  "defaultValue": "false"
                }{{bindingSymbol}}
              },
              "sources": [
                {
                  "source": "./",
                  "target": {{JsonSerializer.Serialize(target)}},
                  "exclude": [ ".template.config/**" ],
                  "modifiers": [ { "condition": "NoHttp", "exclude": [ "Http.txt" ] } ]
                }
              ]{{postActions}}
            }
            """,
            ("FunctionsProject.txt", "net10.0"),
            ("func.host.json", $$"""
                {
                  "symbolInfo": {
                    "TargetFramework": {
                      "longName": "{{targetFrameworkAlias}}",
                      "shortName": "{{targetFrameworkShortName}}"
                    },
                    "NoHttp": { "longName": "no-http", "shortName": "x" },
                    "NoTelemetry": { "longName": "no-telemetry", "shortName": "y" },
                    "RemovedParameter": { "longName": "stale" }
                  }
                }
                """));
        SourceFileSystem.WriteAllText(Path.Combine(templateDirectory, "Http.txt"), "HTTP function");
        SourceFileSystem.WriteAllText(Path.Combine(templateDirectory, "Program.cs"), """
            var builder = FunctionsApplication.CreateBuilder(args);
            #if (!NoTelemetry)
            var telemetry = builder.Services.AddOpenTelemetry();
            #endif
            await builder.Build().RunAsync();
            """);
        if (extraOutput is not null)
        {
            string outputFile = Path.Combine(templateDirectory, extraOutput);
            SourceFileSystem.CreateDirectory(Path.GetDirectoryName(outputFile)!);
            SourceFileSystem.WriteAllText(outputFile, "{}");
        }

        return packageDirectory;
    }

    /// <summary>
    /// Installs a folder package into the template engine settings at <paramref name="settingsLocation"/>.
    /// </summary>
    public async Task InstallAsync(string packageDirectory, string settingsLocation)
    {
        TemplateEngineContext context = new(WorkingDirectory.FromExplicit(packageDirectory));
        using EngineEnvironmentSettings settings = CreateSettings(
            context, settingsLocation, new FuncTemplateComponentsProvider([], [], Substitute.For<IInteractionService>()).Get());
        using TemplatePackageManager packageManager = new(settings);

        IManagedTemplatePackageProvider provider = packageManager.GetBuiltInManagedProvider(InstallationScope.Global);
        IReadOnlyList<InstallResult> results = await provider.InstallAsync([new InstallRequest(packageDirectory)], CancellationToken.None);

        InstallResult result = results.Should().ContainSingle().Subject;
        result.Success.Should().BeTrue(result.ErrorMessage ?? string.Empty);
    }

    private string GetSourceDirectory(string parentDirectory)
    {
        string path = Path.GetFullPath(parentDirectory);
        if (!_sourceDirectories.TryGetValue(path, out string? sourceDirectory))
        {
            sourceDirectory = Path.Combine(_sourceRoot, _sourceDirectories.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _sourceDirectories.Add(path, sourceDirectory);
        }

        return sourceDirectory;
    }

    private void WriteTemplate(
        string templateDirectory,
        string templateJson,
        (string Name, string Content) contentFile,
        params (string Name, string Content)[] hostFiles)
    {
        string configDirectory = Path.Combine(templateDirectory, ".template.config");
        SourceFileSystem.CreateDirectory(configDirectory);

        SourceFileSystem.WriteAllText(Path.Combine(configDirectory, "template.json"), templateJson);
        foreach ((string name, string content) in hostFiles)
        {
            SourceFileSystem.WriteAllText(Path.Combine(configDirectory, name), content);
        }

        SourceFileSystem.WriteAllText(Path.Combine(templateDirectory, contentFile.Name), contentFile.Content);
    }

}
