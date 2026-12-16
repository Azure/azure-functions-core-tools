### Azure Functions CLI Abstractions 5.0.0-rc.2

- **Breaking:** Rebuild `IStartHostOptionContributor` implementations with `Options` and `Configure(IFuncCommandOptionValues)` instead of `GetStartOptions(StartOptionRegistry)` and `Configure(ParseResult)`. Abstractions no longer depends on `System.CommandLine`; workloads that use it privately must reference it directly.
- **Compatibility:** Project and template post-action contexts now use the public `IDirectory` and `IFile` filesystem abstractions. Workloads built against earlier RCs must be updated and rebuilt. (#6175, #6176, #6178)
