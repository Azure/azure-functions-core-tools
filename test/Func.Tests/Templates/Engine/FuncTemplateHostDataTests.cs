// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Templates.Engine;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class FuncTemplateHostDataTests
{
    [Fact]
    public void Parse_NullJson_Throws()
    {
        Action act = () => FuncTemplateHostData.Parse(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("json");
    }

    [Theory]
    [InlineData("""{"guidance":"Use letters."}""")]
    [InlineData("""{"pattern":"[a-z]+","guidance":" "}""")]
    [InlineData("""{"pattern":"[","guidance":"Use letters."}""")]
    [InlineData("""{"pattern":"(?!a)b","guidance":"Use letters."}""")]
    public void Parse_InvalidFunctionNameValidation_Throws(string rule)
    {
        Action act = () => FuncTemplateHostData.Parse($$"""{"functionNameValidation":{{rule}}}""");

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void ShippedPythonItems_DeclareNameValidationCompatibleWithTemplateFallback()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "test-templates", "python");
        List<string> itemDefaults = [];
        foreach (string config in Directory.EnumerateFiles(root, "template.json", SearchOption.AllDirectories))
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(config));
            JsonElement template = manifest.RootElement;
            if (template.GetProperty("tags").GetProperty("type").GetString() != "item")
            {
                continue;
            }

            var hostData = FuncTemplateHostData.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(config)!, "func.host.json")));
            var validation = Assert.IsType<FuncTemplateNameValidation>(hostData.FunctionNameValidation);
            string defaultName = template.GetProperty("defaultName").GetString()!;
            itemDefaults.Add(defaultName);
            validation.IsValid(defaultName).Should().BeTrue(config);
            $"^{validation.Pattern}$".Should().Be(
                template.GetProperty("symbols").GetProperty("FunctionNameIsValid").GetProperty("parameters")
                    .GetProperty("pattern").GetString(),
                config);
            validation.IsValid("A").Should().BeFalse(config);
            validation.IsValid("A1").Should().BeTrue(config);
            validation.IsValid("A_").Should().BeFalse(config);
            validation.IsValid(new string('A', 128)).Should().BeTrue(config);
            validation.IsValid(new string('A', 129)).Should().BeFalse(config);
        }

        itemDefaults.Should().NotBeEmpty();
    }
}
