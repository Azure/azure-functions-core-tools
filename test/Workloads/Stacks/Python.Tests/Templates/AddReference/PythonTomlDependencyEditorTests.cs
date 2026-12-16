// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

namespace Azure.Functions.Cli.Workloads.Python.Tests.Templates.AddReference;

public class PythonTomlDependencyEditorTests
{
    [Theory]
    [InlineData("[]", "[\"httpx>=0.27,<1\"]")]
    [InlineData("['azure-functions' ]", "['azure-functions', \"httpx>=0.27,<1\" ]")]
    [InlineData("['azure-functions', ]", "['azure-functions', \"httpx>=0.27,<1\", ]")]
    [InlineData("[\n  'azure-functions' ]", "[\n  'azure-functions', \"httpx>=0.27,<1\" ]")]
    public void Adds_to_inline_array_without_rewriting_existing_text(string array, string expectedArray)
    {
        const string prefix = "# Python 🐍\n[\"proj\\u0065ct\"] # project metadata\n\"dependencies\" = ";
        const string suffix = "  # direct references";
        string content = prefix + array + suffix;
        PythonPackageReference reference = new("httpx", ">=0.27,<1");

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        updated.Should().Be(prefix + expectedArray + suffix);
    }

    [Theory]
    [InlineData("[\n  'azure-functions', # keep\n]", "[\n  'azure-functions', # keep\n  \"httpx\",\n]")]
    [InlineData("[\n  'azure-functions', 'numpy',\n]", "[\n  'azure-functions', 'numpy',\n  \"httpx\",\n]")]
    [InlineData("[  # begin\n# keep empty array comment\n]", "[  # begin\n# keep empty array comment\n    \"httpx\",\n]")]
    public void Preserves_trailing_comma_style_and_comments_in_multiline_arrays(string array, string expectedArray)
    {
        string content = "[project]\ndependencies = " + array;
        PythonPackageReference reference = new("httpx", string.Empty);

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        updated.Should().Be("[project]\ndependencies = " + expectedArray);
    }

    [Fact]
    public void Appends_multiline_entry_preserving_crlf_comments_and_other_tables()
    {
        const string content =
            "[project]\r\n" +
            "dependencies = [\r\n" +
            "\t'azure-functions'  # keep beside its package\r\n" +
            "\t# trailing note\r\n" +
            "] # closing comment\r\n" +
            "\r\n" +
            "[project.optional-dependencies]\r\n" +
            "http = ['httpx']\r\n" +
            "[dependency-groups]\r\n" +
            "dev = ['httpx']\r\n" +
            "[tool.uv.sources]\r\n" +
            "azure-functions = { path = '../azure-functions' }";
        const string expected =
            "[project]\r\n" +
            "dependencies = [\r\n" +
            "\t'azure-functions',  # keep beside its package\r\n" +
            "\t# trailing note\r\n" +
            "\t\"httpx==0.28.1\"\r\n" +
            "] # closing comment\r\n" +
            "\r\n" +
            "[project.optional-dependencies]\r\n" +
            "http = ['httpx']\r\n" +
            "[dependency-groups]\r\n" +
            "dev = ['httpx']\r\n" +
            "[tool.uv.sources]\r\n" +
            "azure-functions = { path = '../azure-functions' }";
        PythonPackageReference reference = new("httpx", "==0.28.1");

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        updated.Should().Be(expected);
    }

    [Theory]
    [InlineData("[project] # header", "[project] # header\ndependencies = [\"httpx\"]")]
    [InlineData("[project]\r\nname = 'app'", "[project]\r\nname = 'app'\r\ndependencies = [\"httpx\"]")]
    [InlineData(
        "[project]\r\nname = 'app' # name\r\ndynamic = ['version']\r\n\r\n# uv settings\r\n[tool.uv]\r\n",
        "[project]\r\nname = 'app' # name\r\ndynamic = ['version']\r\ndependencies = [\"httpx\"]\r\n\r\n# uv settings\r\n[tool.uv]\r\n")]
    public void Inserts_missing_dependencies_inside_project(string content, string expected)
    {
        PythonPackageReference reference = new("httpx", string.Empty);

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        updated.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(">=0.27,<1")]
    public void Already_declared_normalized_reference_returns_original_instance(string specifier)
    {
        const string content = "[project]\r\ndependencies = [\"Foo\\u002e_Bar[extra] >= 0.27, < 1\"] # keep";
        PythonPackageReference reference = new("foo-bar", specifier);

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        Assert.Same(content, updated);
    }

    [Theory]
    [InlineData("['Foo_Bar==2']")]
    [InlineData("['foo-bar==1', 'Foo.Bar==1']")]
    [InlineData("[\"foo-bar==1; python_version < '3.12'\"]")]
    [InlineData("['foo-bar @ https://example.test/pkg.whl']")]
    public void Refuses_to_reconcile_existing_ambiguous_dependency(string array)
    {
        string content = "[project]\ndependencies = " + array;
        PythonPackageReference reference = new("foo-bar", "==1");

        Action act = () => PythonTomlDependencyEditor.AddReference(content, reference);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage("*already declared*");
    }

    [Theory]
    [InlineData("[tool.uv.sources]\n\"Foo._Bar\" = { index = 'private' }\n")]
    [InlineData("[tool.uv]\nsources.\"Foo._Bar\" = { index = 'private' }\n")]
    [InlineData("[tool]\nuv.sources = { \"Foo._Bar\" = { index = 'private' } }\n")]
    [InlineData("tool = { uv = { sources = { \"Foo._Bar\" = { index = 'private' } } } }\n")]
    [InlineData("tool.uv.sources.\"Foo\\u002e_Bar\".index = 'private'\n")]
    [InlineData("[tool.uv.sources.\"Foo._Bar\"]\nindex = 'private'\n")]
    [InlineData("[[tool.uv.sources.\"Foo._Bar\"]]\nindex = 'private'\n")]
    public void Matching_source_override_refuses_edit_even_for_an_already_declared_reference(string source)
    {
        string content = source + "[project]\ndependencies = ['foo-bar']\n";
        PythonPackageReference reference = new("foo-bar", string.Empty);

        Action act = () => PythonTomlDependencyEditor.AddReference(content, reference);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage("*tool.uv.sources override*");
    }

    [Fact]
    public void Dots_inside_a_quoted_table_key_do_not_create_a_source_override()
    {
        const string content = "[project]\ndependencies = []\n[tool.\"uv.sources\"]\nhttpx = { index = 'private' }\n";
        PythonPackageReference reference = new("httpx", string.Empty);

        string updated = PythonTomlDependencyEditor.AddReference(content, reference);

        updated.Should().Be("[project]\ndependencies = [\"httpx\"]\n[tool.\"uv.sources\"]\nhttpx = { index = 'private' }\n");
    }

    [Theory]
    [InlineData("[project]\ndynamic = ['dependencies']\n", "*listed in project.dynamic*")]
    [InlineData("[project]\ndynamic = [\"dependen\\u0063ies\"]\ndependencies = []\n", "*listed in project.dynamic*")]
    [InlineData("[project]\ndynamic = 'dependencies'\n", "*project.dynamic*array of strings*")]
    [InlineData("[project]\ndynamic = ['version', 42]\n", "*project.dynamic*array of strings*")]
    [InlineData("[project]\ndependencies = 'httpx'\n", "*project.dependencies*array of strings*")]
    [InlineData("[project]\ndependencies = ['httpx', 42]\n", "*project.dependencies*array of strings*")]
    [InlineData("[project]\ndependencies = ['httpx>=not-a-version']\n", "*malformed version constraint*")]
    [InlineData("[project]\ndependencies.httpx = '*'\n", "*project.dependencies*array of strings*")]
    [InlineData("[project]\n[project.dependencies]\nhttpx = '*'\n", "*project.dependencies*not tables*")]
    [InlineData("[project]\n[[project.dependencies]]\nname = 'httpx'\n", "*project.dependencies*not tables*")]
    [InlineData("project = { dependencies = [] }\n", "*conventional [project] table*")]
    [InlineData("project.dependencies = []\n", "*conventional [project] table*")]
    [InlineData("[[project]]\ndependencies = []\n", "*conventional [project] table*")]
    [InlineData("[project.optional-dependencies]\ndev = ['pytest']\n", "*conventional [project] table*")]
    [InlineData("[project]\ndependencies = ['unterminated]\n", "*not valid TOML*")]
    [InlineData("[project]\ndependencies = []\ndependencies = ['httpx']\n", "*not valid TOML*")]
    public void Rejects_unsupported_dependency_structures(string content, string message)
    {
        PythonPackageReference reference = new("httpx", string.Empty);

        Action act = () => PythonTomlDependencyEditor.AddReference(content, reference);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage(message);
    }

    [Fact]
    public void Malformed_toml_error_does_not_echo_content_from_other_tables()
    {
        const string content = "[project]\ndependencies = []\n[tool.other]\nurl = 'https://fake-token@example.test/'\nurl = ''\n";
        PythonPackageReference reference = new("httpx", string.Empty);

        Action act = () => PythonTomlDependencyEditor.AddReference(content, reference);

        act.Should().Throw<PythonDependencyManifestException>().Which.Message.Should().NotContain("fake-token");
    }

    [Fact]
    public void Null_content_is_rejected()
    {
        PythonPackageReference reference = new("httpx", string.Empty);

        Action act = () => PythonTomlDependencyEditor.AddReference(null!, reference);

        act.Should().Throw<ArgumentNullException>().WithParameterName("content");
    }

    [Fact]
    public void Null_reference_is_rejected()
    {
        Action act = () => PythonTomlDependencyEditor.AddReference("[project]\n", null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("reference");
    }
}
