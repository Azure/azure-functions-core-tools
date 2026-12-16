// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchIndexTests
{
    // The Functions index shape contains package and template metadata; optional properties may be omitted.
    internal const string Index = """
        {
          "TemplatePackages": [
            {
              "Name": "Azure.Functions.Templates.Core",
              "Version": "2.0.1",
              "Templates": [
                {
                  "Identity": "Azure.Functions.Template.Timer",
                  "Name": "Timer trigger",
                  "ShortNameList": ["timer"],
                  "Author": "Microsoft",
                  "Description": "A function that runs on a schedule."
                }
              ]
            },
            {
              "Name": "Contoso.Templates.Web",
              "Version": "1.2.0",
              "Description": "Web templates for Contoso",
              "Templates": [
                {
                  "Identity": "Azure.Functions.Template.Http",
                  "Name": "HTTP trigger",
                  "ShortNameList": ["http", "http-trigger"],
                  "GroupIdentity": "Azure.Functions.Template.Http.Group",
                  "Precedence": 100,
                  "Author": "Microsoft",
                  "Description": "A function that runs when it receives an HTTP request.",
                  "Classifications": ["Azure Functions", "HTTP"],
                  "TagsCollection": { "language": "C#", "type": "item" },
                  "Parameters": [
                    {
                      "Name": "authLevel",
                      "DataType": "choice",
                      "Description": "The authorization level.",
                      "Choices": {
                        "anonymous": { "Description": "No key required", "DisplayName": "Anonymous" },
                        "function": { "Description": "Function key required", "DisplayName": "Function" }
                      }
                    }
                  ],
                  "Stacks": ["dotnet"]
                }
              ]
            }
          ]
        }
        """;

    [Fact]
    public async Task ReadAsync_MapsIndexedTemplatesToOwningPackages()
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.Search("trigger").Should().BeEquivalentTo(
            [
                new TemplateSearchResult(
                    "Contoso.Templates.Web", "1.2.0", "Azure.Functions.Template.Http", "HTTP trigger", ["http", "http-trigger"], "Microsoft",
                    "A function that runs when it receives an HTTP request.", ["Azure Functions", "HTTP"])
                {
                    PackageDescription = "Web templates for Contoso",
                    GroupIdentity = "Azure.Functions.Template.Http.Group",
                    Precedence = 100,
                    Tags = new Dictionary<string, string> { ["language"] = "C#", ["type"] = "item" },
                    Parameters =
                    [
                        new TemplateSearchParameter(
                            "authLevel", "choice", "The authorization level.",
                            [new("anonymous", "Anonymous", "No key required"), new("function", "Function", "Function key required")]),
                    ],
                    Stacks = ["dotnet"],
                },
                new TemplateSearchResult(
                    "Azure.Functions.Templates.Core", "2.0.1", "Azure.Functions.Template.Timer", "Timer trigger", ["timer"], "Microsoft",
                    "A function that runs on a schedule.", []),
            ],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task ReadAsync_BuildsCompleteIndexBeforeSearching()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Index));

        TemplateSearchIndex index = await TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);

        index.Templates.Should().HaveCount(2);
        index.Search("timer").Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        index.Search("http").Should().ContainSingle().Which.PackageId.Should().Be("Contoso.Templates.Web");
        index.Templates.Should().HaveCount(2);
    }

    [Fact]
    public async Task ReadAsync_ValidatesDuplicatePropertiesInUnknownMetadata()
    {
        const string json = """
            {
              "TemplatePackages": [
                {
                  "Name": "Example.Templates",
                  "Templates": [
                    {
                      "Identity": "Example.Other", "Name": "Other", "ShortNameList": ["other"],
                      "Ignored": { "name": 1, "NAME": 2 }
                    }
                  ]
                }
              ]
            }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        Func<Task> act = () => TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*duplicate property*");
    }

    [Fact]
    public async Task ReadAsync_AcceptsCaseInsensitivePropertiesAndOmittedOptionalMetadata()
    {
        const string json = """
            {
              "templatePackages": [
                {
                  "name": "Example.Templates",
                  "templates": [
                    { "identity": "Example.Timer", "name": "Timer trigger", "shortNameList": ["timer"], "extra": { "future": true } }
                  ]
                }
              ]
            }
            """;

        TemplateSearchIndex index = await ReadIndexAsync(json);

        index.Templates.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new TemplateSearchResult("Example.Templates", null, "Example.Timer", "Timer trigger", ["timer"], null, null, []));
    }

    [Theory]
    [InlineData("Identity", "null")]
    [InlineData("Name", "\" \"")]
    [InlineData("ShortNameList", "\"timer\"")]
    [InlineData("ShortNameList", "[]")]
    [InlineData("ShortNameList", "[\"timer\",null]")]
    [InlineData("ShortNameList", "[\"timer\",3]")]
    [InlineData("ShortNameList", "[\" \"]")]
    [InlineData("Precedence", "\"high\"")]
    [InlineData("Author", "3")]
    [InlineData("Description", "{}")]
    [InlineData("GroupIdentity", "[]")]
    [InlineData("Classifications", "null")]
    [InlineData("Classifications", "[\"HTTP\",null]")]
    [InlineData("Stacks", "\"dotnet\"")]
    [InlineData("Stacks", "[1]")]
    [InlineData("TagsCollection", "{\"language\":1}")]
    [InlineData("TagsCollection", "{\"language\":null}")]
    [InlineData("Parameters", "[null]")]
    [InlineData("Parameters", "[{}]")]
    [InlineData("Parameters", "[{\"Name\":\" \"}]")]
    [InlineData("Parameters", "[{\"Name\":\"p\",\"Choices\":{\"a\":null}}]")]
    [InlineData("Parameters", "[{\"Name\":\"p\",\"Choices\":{\"a\":3}}]")]
    [InlineData("Parameters", "[{\"Name\":\"p\",\"DataType\":3}]")]
    public async Task ReadAsync_RejectsMalformedMetadataEvenBesideValidTemplates(string property, string value)
    {
        string json = $$"""
            {
              "TemplatePackages": [{
                "Name": "Example.Templates",
                "Templates": [
                  { "Identity": "Valid", "Name": "Valid", "ShortNameList": ["valid"] },
                  { {{(property == "Identity" ? string.Empty : "\"Identity\":\"Other\",")}}
                    {{(property == "Name" ? string.Empty : "\"Name\":\"Other\",")}}
                    {{(property == "ShortNameList" ? string.Empty : "\"ShortNameList\":[\"other\"],")}}
                    "{{property}}": {{value}} }
                ]
              }]
            }
            """;

        Func<Task> act = () => ReadIndexAsync(json);

        await act.Should().ThrowAsync<InvalidDataException>();
    }

    [Theory]
    [InlineData("TIMER", "Timer trigger")]
    [InlineData("http-trig", "HTTP trigger")]
    [InlineData(" HTTP ", "HTTP trigger")]
    [InlineData("azure functions")]
    [InlineData("contoso")]
    [InlineData("c#")]
    [InlineData("DOTNET")]
    [InlineData("Microsoft")]
    [InlineData("Azure.Functions.Template.Http")]
    [InlineData("request")]
    [InlineData("trigger", "HTTP trigger", "Timer trigger")]
    [InlineData("item")]
    [InlineData("missing")]
    public async Task Search_MatchesOnlyNameOrShortNameIgnoringCase(string name, params string[] expected)
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.Search(name).Select(t => t.Name).Should().Equal(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Search_MissingOrBlankNameIsRejected(string? name)
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        Action act = () => index.Search(name!);

        act.Should().Throw<ArgumentException>().WithParameterName("name");
    }

    [Theory]
    [InlineData("""{}""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": {} }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": null }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": [null] }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": [{}] }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": [{"Name":"A","Templates":null}] }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": [{"Name":"A","Templates":[null]}] }""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": [{"Name":"A","Templates":[{}]}] }""", "invalid template metadata")]
    [InlineData("""[]""", "invalid template metadata")]
    [InlineData("""{ "TemplatePackages": """, "not valid JSON")]
    [InlineData("""{ "Metadata": "one", "metadata": "two", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "Metadata\uD800": 1, "TemplatePackages": [] }""", "not valid JSON")]
    [InlineData("""{ "Metadata": "one", "Metadata": "two", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Name": "A", "name": "B", "Templates": [] } ] }""", "duplicate property")]
    [InlineData(
        """{ "TemplatePackages": [ { "Name": "A", "Templates": [ { "Identity": "T", "identity": "U", "Name": "T", "ShortNameList": "t" } ] } ] }""",
        "duplicate property")]
    [InlineData("""{ "TemplatePackages": [], "Metadata": { "x": 1, "X": 2 } }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Name": "A", "Templates": [], "Extra": [ { "y": 1, "Y": 2 } ] } ] }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Templates": [ { "z": 1, "Z": 2 } ] } ] }""", "duplicate property")]
    public async Task ReadAsync_RejectsMalformedIndex(string json, string message)
    {
        Func<Task> act = () => ReadIndexAsync(json);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage($"*{message}*");
    }

    [Fact]
    public async Task ReadAsync_RejectsInvalidEscapedSurrogateAsInvalidData()
    {
        const string json = """
            {
              "TemplatePackages": [
                {
                  "Name": "Example.Templates",
                  "Templates": [
                    { "Identity": "Example.Timer", "Name": "Timer \uD800", "ShortNameList": ["timer"] }
                  ]
                }
              ]
            }
            """;

        Func<Task> act = () => ReadIndexAsync(json);

        (await act.Should().ThrowAsync<InvalidDataException>()).Which.InnerException.Should().BeOfType<System.Text.Json.JsonException>();
    }

    [Fact]
    public async Task ReadAsync_AcceptsRepositoryIndex()
    {
        using var stream = typeof(TemplateSearchIndexTests).Assembly.GetManifestResourceStream("Azure.Functions.Cli.Tests.Templates.search-index.json")!;

        var index = await TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);

        index.Templates.Should().NotBeEmpty();
        index.Search("Go").Should().NotBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_NullStreamIsRejected()
    {
        Func<Task> act = () => TemplateSearchIndex.ReadAsync(null!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("stream");
    }

    [Fact]
    public async Task ReadAsync_CancellationPropagates()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Index));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Func<Task> act = () => TemplateSearchIndex.ReadAsync(stream, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<TemplateSearchIndex> ReadIndexAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);
    }

}
