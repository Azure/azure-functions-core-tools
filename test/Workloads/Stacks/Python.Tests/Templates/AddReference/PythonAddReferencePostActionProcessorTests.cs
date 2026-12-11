// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;

namespace Azure.Functions.Cli.Workloads.Python.Tests.Templates.AddReference;

public sealed class PythonAddReferencePostActionProcessorTests : IDisposable
{
    private const string UvProject = "[project]\nname = 'app'\ndependencies = ['azure-functions']\n[tool.uv]\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "python-reference-" + Guid.NewGuid().ToString("N"));
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly IPythonDependencyManifestEditor _editor = Substitute.For<IPythonDependencyManifestEditor>();
    private readonly IFunctionsReporter _reporter = Substitute.For<IFunctionsReporter>();

    public PythonAddReferencePostActionProcessorTests()
    {
        Directory.CreateDirectory(_root);
        _fileSystem.GetDirectory(Arg.Any<string>()).Returns(call => GetDirectory(call.Arg<string>()));
        _fileSystem.GetFile(Arg.Any<string>()).Returns(call => GetFile(call.Arg<string>()));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("python", "Python", true)]
    [InlineData("PYTHON", "py", true)]
    [InlineData("dotnet", "C#", false)]
    [InlineData("python", "C#", false)]
    public void CanProcess_UsesThePythonStackAndLanguage(string stack, string language, bool expected)
        => CreateProcessor().CanProcess(new(stack, language)).Should().Be(expected);

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" \t", "")]
    [InlineData(" 0.28.1 ", "==0.28.1")]
    [InlineData("1!2.0rc1.post2.dev3", "==1!2.0rc1.post2.dev3")]
    [InlineData(">= 0.27, <1", ">=0.27,<1")]
    [InlineData("~=2.1,!=2.1.1", "~=2.1,!=2.1.1")]
    public async Task ProcessAsync_ValidVersion_ForwardsPackage(string? version, string expected)
    {
        WriteFile("requirements.txt", string.Empty);
        CancellationToken token = TestContext.Current.CancellationToken;

        bool result = await CreateProcessor().ProcessAsync(Context(version: version), token);

        result.Should().BeTrue();
        await _editor.Received(1).AddReferenceAsync(
            _root, Arg.Is<IFile>(file => file.Name == "requirements.txt"),
            Arg.Is<PythonPackageReference>(reference => reference.Name == "Httpx" && reference.Specifier == expected),
            token);
    }

    [Theory]
    [InlineData("httpx[http2]", null)]
    [InlineData("httpx; python_version < '3.12'", null)]
    [InlineData("httpx\n", null)]
    [InlineData("../httpx", null)]
    [InlineData("httpx @ https://example.invalid", null)]
    [InlineData("httpx", "\n")]
    [InlineData("httpx", "==1.*")]
    [InlineData("httpx", "==1+local")]
    [InlineData("httpx", "===1")]
    [InlineData("httpx", "~=1")]
    [InlineData("httpx", ">=1,")]
    [InlineData("httpx", "=>1")]
    public async Task ProcessAsync_InvalidRequest_RejectsBeforeEditing(string name, string? version)
    {
        WriteFile("requirements.txt", string.Empty);
        CancellationToken token = TestContext.Current.CancellationToken;

        bool result = await CreateProcessor().ProcessAsync(Context(name: name, version: version), token);

        result.Should().BeFalse();
        await _editor.DidNotReceiveWithAnyArgs().AddReferenceAsync(default!, default!, default!, token);
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("package name")), FunctionsReportSeverity.Error);
    }

    [Theory]
    [InlineData("devPackage", "referenceType")]
    [InlineData("package", "group")]
    [InlineData("package", "source")]
    [InlineData("package", "TargetFiles")]
    public async Task ProcessAsync_UnsupportedArgument_Fails(string type, string argument)
    {
        WriteFile("requirements.txt", string.Empty);
        Dictionary<string, string> extra = argument == "referenceType" ? [] : new() { [argument] = "dev" };

        bool result = await CreateProcessor().ProcessAsync(Context(type: type, extra: extra), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("support")), FunctionsReportSeverity.Error);
    }

    [Theory]
    [InlineData(false, null, "requirements.txt")]
    [InlineData(true, null, "pyproject.toml")]
    [InlineData(true, "requirements.txt", null)]
    [InlineData(true, "pyproject.toml", "pyproject.toml")]
    [InlineData(false, "not-generated", null)]
    public async Task ProcessAsync_UsesActiveManifestOrReportsExplicitTargetFailure(bool uv, string? match, string? edited)
    {
        WriteFile("requirements.txt", "# existing");
        WriteFile("pyproject.toml", uv ? UvProject : "[project]\n[tool.uv]\nmanaged = false\n");
        IPostActionFileMatcher? matcher = match is null ? null : Matcher(match == "not-generated" ? [] : [match]);
        CancellationToken token = TestContext.Current.CancellationToken;

        bool result = await CreateProcessor().ProcessAsync(Context(matcher: matcher), token);

        result.Should().Be(edited is not null);
        if (edited is null)
        {
            await _editor.DidNotReceiveWithAnyArgs().AddReferenceAsync(default!, default!, default!, token);
        }
        else
        {
            await _editor.Received(1).AddReferenceAsync(
                _root, Arg.Is<IFile>(file => file.Name == edited), Arg.Any<PythonPackageReference>(), token);
        }
    }

    [Fact]
    public async Task ProcessAsync_UsesEachUniqueRenamedGeneratedTarget()
    {
        string first = WriteFile(Path.Combine("first", "requirements.txt"), string.Empty);
        string second = WriteFile(Path.Combine("second", "pyproject.toml"), UvProject);
        IPostActionFileMatcher matcher = Matcher(
            "first/requirements.txt", "second/pyproject.toml", "first/requirements.txt");
        CancellationToken token = TestContext.Current.CancellationToken;

        bool result = await CreateProcessor().ProcessAsync(Context(matcher: matcher), token);

        result.Should().BeTrue();
        _editor.ReceivedCalls().Select(call => ((IFile)call.GetArguments()[1]!).FullName).Should().Equal(first, second);
    }

    [Fact]
    public async Task ProcessAsync_DoesNotDiscoverAManifestInAChildProject()
    {
        WriteFile(Path.Combine("child", "requirements.txt"), string.Empty);

        bool result = await CreateProcessor().ProcessAsync(Context(), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("Could not find 'requirements.txt'")), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_RejectsWorkspaceMember()
    {
        WriteFile("pyproject.toml", "[tool.uv.workspace]\nmembers = ['app']\n");
        WriteFile(Path.Combine("app", "pyproject.toml"), UvProject);

        bool result = await CreateProcessor().ProcessAsync(Context(matcher: Matcher("app/pyproject.toml")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("non-root member")), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_RejectsDirectoryLinkBelowOutputBeforeSelectingManifest()
    {
        string directoryPath = Path.GetDirectoryName(WriteFile(Path.Combine("app", "requirements.txt"), string.Empty))!;
        IDirectory directory = GetDirectory(directoryPath);
        directory.Attributes.Returns(FileAttributes.ReparsePoint | FileAttributes.Directory);
        _fileSystem.Configure().GetDirectory(directoryPath).Returns(directory);

        bool result = await CreateProcessor().ProcessAsync(Context(matcher: Matcher("app/requirements.txt")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("symbolic link or junction")), FunctionsReportSeverity.Error);
    }

    [Fact]
    public void Select_RejectsCaseDistinctSiblingBeforeAccessingIt()
    {
        string parent = Path.GetDirectoryName(_root)!;
        string targetPath = Path.Combine(parent, Path.GetFileName(_root).ToUpperInvariant(), "requirements.txt");
        IFile target = GetFile(targetPath);
        _fileSystem.Configure().GetFile(targetPath).Returns(target);
        PythonDependencyManifestTargets targets = new(_fileSystem, new());

        Action act = () => targets.Select(_root, targetPath);

        act.Should().Throw<PythonDependencyManifestException>().WithMessage("*outside the template output directory*");
        _ = target.DidNotReceive().Attributes;
    }

    [Fact]
    public async Task ProcessAsync_EditIoFailure_ReportsTargetAndCorrectiveAction()
    {
        string file = WriteFile("requirements.txt", string.Empty);
        CancellationToken token = TestContext.Current.CancellationToken;
        _editor.AddReferenceAsync(_root, Arg.Any<IFile>(), Arg.Any<PythonPackageReference>(), token)
            .ThrowsAsync(new IOException("The manifest is locked."));

        bool result = await CreateProcessor().ProcessAsync(Context(), token);

        result.Should().BeFalse();
        _reporter.Received().WriteLog(
            Arg.Is<string>(message => message.Contains(file) && message.Contains("add the dependency manually")),
            FunctionsReportSeverity.Error);
        File.ReadAllText(file).Should().BeEmpty();
    }

    private static IPostActionFileMatcher Matcher(params string[] outputPaths)
    {
        IPostActionFileMatcher matcher = Substitute.For<IPostActionFileMatcher>();
        matcher.MatchTargetPaths("manifest.source").Returns(outputPaths);
        return matcher;
    }

    private PythonAddReferencePostActionProcessor CreateProcessor()
        => new(PythonWorkloadTests.Stack, new(_fileSystem, new()), _editor);

    private PostActionContext Context(string name = "Httpx", string? version = null, string type = "package",
        IPostActionFileMatcher? matcher = null, IReadOnlyDictionary<string, string>? extra = null)
    {
        Dictionary<string, string> arguments = new(extra ?? new Dictionary<string, string>())
        {
            ["reference"] = name,
            ["referenceType"] = type,
        };
        if (version is not null)
        {
            arguments["version"] = version;
        }

        if (matcher is not null)
        {
            arguments["targetFiles"] = "manifest.source";
        }

        return new(CreateProcessor().Id, arguments, null, "Add this package manually.", false, _root, [], [], _reporter, matcher);
    }

    private string WriteFile(string relativePath, string content)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private IFile GetFile(string path)
    {
        IFile file = Substitute.For<IFile>();
        file.FileSystem.Returns(_fileSystem);
        file.FullName.Returns(path);
        file.Name.Returns(Path.GetFileName(path));
        file.Directory.Returns(_ => _fileSystem.GetDirectory(Path.GetDirectoryName(path)!));
        file.Attributes.Returns(_ => File.GetAttributes(path));
        file.Exists.Returns(_ => File.Exists(path));
        return file;
    }

    private IDirectory GetDirectory(string path)
    {
        IDirectory directory = Substitute.For<IDirectory>();
        directory.FileSystem.Returns(_fileSystem);
        directory.FullName.Returns(path);
        directory.Attributes.Returns(_ => File.GetAttributes(path));
        directory.GetFile(Arg.Any<string>()).Returns(call => _fileSystem.GetFile(Path.Combine(path, call.Arg<string>())));
        directory.GetDirectory(Arg.Any<string>()).Returns(call => _fileSystem.GetDirectory(Path.Combine(path, call.Arg<string>())));
        return directory;
    }
}
