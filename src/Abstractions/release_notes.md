### Azure Functions CLI Abstractions 5.0.0-rc.2

- **Breaking:** Rebuild `IStartHostOptionContributor` implementations with `Options` and `Configure(IFuncCommandOptionValues)` instead of `GetStartOptions(StartOptionRegistry)` and `Configure(ParseResult)`. Global option names and aliases such as `--verbose` and `-h` are reserved. Declare run options without defaults and apply stack-specific defaults in `Configure`. Abstractions no longer depends on `System.CommandLine`; workloads that use it privately must reference it directly.
- **Compatibility:** `GetValue` now returns `null` instead of an empty array for omitted array options with no default or an explicit `null` default.
- **Compatibility:** Project and template post-action contexts now use the public `IDirectory` and `IFile` filesystem abstractions. Workloads built against earlier RCs must be updated and rebuilt. (#6175, #6176, #6178)
