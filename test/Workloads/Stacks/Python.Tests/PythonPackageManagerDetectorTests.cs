// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonPackageManagerDetectorTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "func-py-detect-" + Guid.NewGuid().ToString("N")));

    public void Dispose()
    {
        try
        {
            _dir.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Ambiguous_conflicting_lockfiles_are_rejected()
    {
        Write("uv.lock", "version = 1");
        Write("poetry.lock", "");
        Write("requirements.txt", "azure-functions");
        Write("pyproject.toml", "[project]\nname = \"app\"\n");

        ProjectAttributeResolutionException exception = FluentActions.Invoking(Detect)
            .Should().Throw<ProjectAttributeResolutionException>().Which;

        exception.Message.Should().Contain("uv.lock").And.Contain("poetry.lock");
    }

    [Fact]
    public void ToolUv_with_requirements_is_uv()
    {
        Write("pyproject.toml", "[project]\nname = \"app\"\n\n[tool.uv]\ndev-dependencies = []\n");
        Write("requirements.txt", "azure-functions");

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Fact]
    public void ToolUv_subtable_is_uv()
    {
        Write("pyproject.toml", "[tool.uv.sources]  # local\nfoo = { path = \"../foo\" }\n");
        Write("requirements.txt", "azure-functions");

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Fact]
    public void Project_without_uv_markers_is_pip_even_without_requirements()
    {
        Write("pyproject.toml", "[project]\nname = \"app\"\n");

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Fact]
    public void Project_with_requirements_is_pip()
    {
        Write("pyproject.toml", "[project]\nname = \"app\"\n");
        Write("requirements.txt", "azure-functions");

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UvProjectSettings_take_precedence_over_poetry_lock(bool hasUvLock)
    {
        Write("pyproject.toml", "[project]\nname = \"app\"\n\n[tool.uv]\n");
        Write("poetry.lock", "");
        if (hasUvLock)
        {
            Write("uv.lock", "version = 1");
        }

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UvLock_with_requirements_only_is_pip(bool hasPoetryLock)
    {
        Write("uv.lock", "version = 1");
        Write("requirements.txt", "azure-functions");
        if (hasPoetryLock)
        {
            Write("poetry.lock", "");
        }

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Fact]
    public void Commented_out_tool_uv_is_pip()
    {
        Write("pyproject.toml", "# [tool.uv]\n[tool.black]\nline-length = 100\n");

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unmanaged_tool_uv_is_pip_even_with_uv_lock(bool hasUvLock)
    {
        Write("pyproject.toml", "[project]\nname = \"app\"\n\n[tool.uv]\nmanaged = false  # opt out\n");
        if (hasUvLock)
        {
            Write("uv.lock", "version = 1");
        }

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Fact]
    public void Managed_true_is_uv()
    {
        Write("pyproject.toml", "[tool.uv]\nmanaged = true\n");

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Theory]
    [InlineData("[tool]\nuv.managed = true\n")]
    [InlineData("[tool]\nuv = { managed = true }\n")]
    public void Project_directed_uv_assignments_select_uv(string manifest)
    {
        Write("pyproject.toml", manifest);

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Fact]
    public void Managed_false_outside_tool_uv_table_is_ignored()
    {
        Write("pyproject.toml", "[tool.uv]\n\n[tool.other]\nmanaged = false\n");

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Theory]
    [InlineData("[tool.uv.pip]\nindex-url = \"https://example.test/simple\"\n")]
    [InlineData("[tool.uv.pip.extra]\nkey = 1\n")]
    public void Pip_interface_settings_are_pip(string pyProject)
    {
        Write("pyproject.toml", pyProject);

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Index_array_table_alone_does_not_select_uv(bool hasUvLock)
    {
        Write("pyproject.toml", "[[tool.uv.index]]\nname = \"private\"\nurl = \"https://example.test/simple\"\n");
        Write("requirements.txt", "azure-functions");
        if (hasUvLock)
        {
            Write("uv.lock", "version = 1");
        }

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Theory]
    [InlineData("[tool]\nuv.pip.index-url = \"https://example.test/simple\"\n")]
    [InlineData("[tool]\nuv.index = { name = \"private\", url = \"https://example.test/simple\" }\n")]
    public void Dotted_pip_or_index_settings_alone_do_not_select_uv(string manifest)
    {
        Write("pyproject.toml", manifest);

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Fact]
    public void No_manifests_has_no_detected_package_manager()
    {
        Detect().Should().BeNull();
    }

    [Theory]
    [InlineData("\"\"\"")]
    [InlineData("'''")]
    public void Fake_uv_header_inside_multiline_string_does_not_select_uv(string delimiter)
    {
        Write("pyproject.toml", $"[project]\ndescription = {delimiter}# text, not a comment\n[tool.uv]\n{delimiter} # end\n");

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    [Theory]
    [InlineData("\"\"\"")]
    [InlineData("'''")]
    public void Opt_out_inside_multiline_string_does_not_override_uv_lock(string delimiter)
    {
        Write("uv.lock", "version = 1");
        Write("pyproject.toml", $"[tool.uv]\ntext = {delimiter}\n[tool.uv]\nmanaged = false\n{delimiter}\n");

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Theory]
    [InlineData("\"\"\"inline\"\"\" # \"\"\"", true)]
    [InlineData("'''inline''' # '''", true)]
    [InlineData("\"\"\"\ninline\"\"\"\" # trailing literal quote", true)]
    [InlineData("'''\ninline''''' # two trailing literal quotes", true)]
    [InlineData("\"\"\"\ninline\\\\\"\"\" # escaped backslash, then closing delimiter", true)]
    [InlineData("\"\"\"\n  \\\"\"\"\n[tool.uv]\nmanaged = false\n\"\"\"", false)]
    [InlineData("\"\"\"line continuation\\   \n \n [tool.uv]\nmanaged = false\n\"\"\"", false)]
    [InlineData("'''line with backslash\\'''\n", true)]
    [InlineData("\"# \\\"\\\"\\\"\" # \"\"\"", true)]
    [InlineData("'# \"\"\"' # '''", true)]
    public void Real_settings_after_string_are_recognized(string value, bool hasOptOutAfterString)
    {
        Write("uv.lock", "version = 1");
        string settings = hasOptOutAfterString ? "[ tool . 'uv' ] # real table\n\"managed\" = false" : "[project]\nname = 'app'";
        Write("pyproject.toml", $"[other]\nvalue = {value}\n{settings}\n");

        Detect().Should().Be(hasOptOutAfterString ? PythonPackageManager.Pip : PythonPackageManager.Uv);
    }

    [Fact]
    public void Real_uv_header_after_multiline_array_string_selects_uv()
    {
        Write("pyproject.toml", """
            [project]
            classifiers = [
              '''
              [tool.uv.pip]
              ''', # comment
            ]
            [tool.uv.workspace]
            """);

        Detect().Should().Be(PythonPackageManager.Uv);
    }

    [Theory]
    [InlineData("[tool]\nuv.managed = false")]
    [InlineData("[tool]\nuv = { managed = false }")]
    public void Dotted_or_inline_unmanaged_assignment_is_pip_even_with_uv_lock(string manifest)
    {
        Write("uv.lock", "version = 1");
        Write("pyproject.toml", manifest);

        Detect().Should().Be(PythonPackageManager.Pip);
    }

    private PythonPackageManager? Detect() => new PythonPackageManagerDetector().Inspect(new SystemFileSystem().GetDirectory(_dir.FullName)).Manager;

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_dir.FullName, name), content);
}
