# Python workload (developer notes)

Repository-only implementation notes.

`IProjectStack.ReadProjectAttributesAsync` reports `packageManager` as `pip` or
`uv` when manifests or lock files establish the manager, `uvWorkspace` as
`member` for a non-root workspace app, and `programmingModel` as `v2` when the
project has an unambiguous v2 entry point. Empty or nonexistent directories
have no detected attributes. Template creation defaults to uv for a fresh
project, while runtime preparation defaults to pip when no manager is detected.

Template restore and host startup use the internal typed
`GetProjectAttributesAsync` method. `PythonProjectAttributes.ToEnumerable()`
supplies template-facing attribute pairs through `IProjectStack`.
