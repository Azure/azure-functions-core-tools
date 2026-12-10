### Azure Functions CLI Abstractions <version>

- Add `IFunctionsReporter.Output` and `IFunctionsReporter.Error`, writers that pass a child process's stdout and stderr through without a prefix or severity. `IFunctionsReporter` implementations must add both. (#6204)
