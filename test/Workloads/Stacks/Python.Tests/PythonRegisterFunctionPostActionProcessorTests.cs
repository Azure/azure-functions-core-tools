// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.PostActions;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public sealed class PythonRegisterFunctionPostActionProcessorTests : IDisposable
{
    private const string V5EntryPoint = """
        app = func.FunctionApp()
        for module_path in sorted((Path(__file__).parent / "functions").glob("function_*.py")):
            module = import_module(f"functions.{module_path.stem}")
            app.register_functions(module.bp)
        """;

    private const string V4EntryPoint = """
        import azure.functions as func
        app = func.FunctionApp()

        @app.route(route="existing")
        def existing(req): ...
        """;

    private readonly IFunctionsReporter _reporter = Substitute.For<IFunctionsReporter>();
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("func-python-register-");

    public void Dispose() => _project.Delete(recursive: true);

    [Theory]
    [InlineData("python", "Python", true)]
    [InlineData("PYTHON", "py", true)]
    [InlineData("node", "Python", false)]
    [InlineData("python", "JavaScript", false)]
    public void CanProcess_TemplateTags_SelectsPython(string stack, string language, bool expected)
    {
        new PythonRegisterFunctionPostActionProcessor(PythonWorkloadTests.Stack).CanProcess(new(stack, language)).Should().Be(expected);
    }

    [Fact]
    public async Task ProcessAsync_EntryPointWithoutRegistration_WarnsWithLinesToAdd()
    {
        File.WriteAllText(Path.Combine(_project.FullName, "function_app.py"), V4EntryPoint);

        bool result = await ProcessAsync();

        result.Should().BeTrue();
        string hint = "If your app doesn't already register functions/function_HttpFn.py, add these lines to function_app.py after creating app:"
            + $"{Environment.NewLine}from functions import function_HttpFn{Environment.NewLine}app.register_functions(function_HttpFn.bp)";
        _reporter.Received(1).WriteLog(hint, FunctionsReportSeverity.Warning);
        File.ReadAllText(Path.Combine(_project.FullName, "function_app.py")).Should().Be(V4EntryPoint);
    }

    [Theory]
    [InlineData(V5EntryPoint)]
    [InlineData(V4EntryPoint + "\nfrom functions import function_Other, function_HttpFn\napp.register_functions(function_HttpFn.bp)\n")]
    [InlineData(V4EntryPoint + "\nimport functions.function_HttpFn\napp.register_functions(functions.function_HttpFn.bp)\n")]
    public async Task ProcessAsync_EntryPointRegistersModule_ReportsNothing(string entryPoint)
    {
        File.WriteAllText(Path.Combine(_project.FullName, "function_app.py"), entryPoint);

        bool result = await ProcessAsync();

        result.Should().BeTrue();
        _reporter.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("from functions import function_HttpFn")]
    [InlineData("from functions import function_HttpFn2\napp.register_functions(function_HttpFn2.bp)")]
    [InlineData("# app.register_functions(function_HttpFn.bp)")]
    [InlineData("files = Path('functions').glob('function_*.py')")]
    public async Task ProcessAsync_ModuleNotRegistered_Warns(string code)
    {
        File.WriteAllText(Path.Combine(_project.FullName, "function_app.py"), V4EntryPoint + "\n" + code);

        await ProcessAsync();

        _reporter.Received(1).WriteLog(Arg.Is<string>(line => line.Contains("from functions import function_HttpFn" + Environment.NewLine)), FunctionsReportSeverity.Warning);
    }

    [Fact]
    public async Task ProcessAsync_NoEntryPoint_ReportsNothing()
    {
        bool result = await ProcessAsync();

        result.Should().BeTrue();
        _reporter.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_UnreadableEntryPoint_ExplainsWhyRegistrationCouldNotBeChecked()
    {
        bool result = await ProcessAsync(new UnreadableEntryPointProcessor());

        result.Should().BeTrue();
        _reporter.Received(1).WriteLog(Arg.Is<string>(line => line.Contains("Could not read function_app.py: Access denied") && line.Contains("app.register_functions(function_HttpFn.bp)")), FunctionsReportSeverity.Warning);
    }

    private Task<bool> ProcessAsync(PythonRegisterFunctionPostActionProcessor? processor = null)
    {
        PostActionContext context = new(
            PythonRegisterFunctionPostActionProcessor.ActionId, new Dictionary<string, string>(), null, null, true, _project.FullName,
            ["functions/function_HttpFn.py"], [], _reporter);
        processor ??= new PythonRegisterFunctionPostActionProcessor(PythonWorkloadTests.Stack);
        return processor.ProcessAsync(context, TestContext.Current.CancellationToken);
    }

    private sealed class UnreadableEntryPointProcessor() : PythonRegisterFunctionPostActionProcessor(PythonWorkloadTests.Stack)
    {
        internal override Task<string> ReadEntryPointAsync(string path, CancellationToken cancellationToken) => throw new UnauthorizedAccessException("Access denied");
    }
}
