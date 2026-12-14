# Templates Architecture

CLI v5 Templates Architecture describes the Template Engine for creating Functions projects with `func init` and adding functions with `func new`.

`func init [template-name] [--output <path>]` uses an installed project template's short name, or asks the selected `IProjectStack` for its default identity when no name is supplied. The output defaults to the current directory. For a fresh scaffold, use `func init --output my-app` with a new or empty directory. Dry runs validate parameters and conflicts before writes. Adoption and missing-language completion preserve existing files and use the stack's optional template; omit the template name for either operation. PowerShell creation requires a compatible template that is not yet shipped.

To find a template for `func init`, run `func templates list`, look for entries with Type `project`, and pass a value from the **Short names** column as `template-name`.

Template-driven project initialization and `func new` function generation are implemented but not release-qualified.
`func new --list` remains temporarily unavailable.

Use `--allow-scripts yes|no|prompt` with `func init` or `func new` to control template script post-actions. `yes` runs them without confirmation, `no` skips them and shows manual instructions, and `prompt` asks before each script (skipping when confirmation is unavailable). When omitted, the CLI prompts on interactive consoles and skips otherwise. Allowed scripts run with your full permissions; this is consent, not a sandbox. Skipping a script fails neither `func init` nor `func new`; both keep the files they created. `func new` never prompts with `--non-interactive` or `--format json`, so `prompt` skips there. This option does not control Stack scaffolding or setup.

The first generation command slice targets .NET 10 isolated/C# with the workload-provided project, HTTP trigger, and Timer trigger templates. Microsoft.TemplateEngine owns discovery and the persistent cache in the CLI hive. `func templates` lists installed templates and manages standalone packages independently of generation. Search uses a separate index and requires an explicitly configured URL until the Functions index is published.

- [Architecture](architecture.md) — current foundation, proposed design, and component responsibilities.
- [Implementation](implementation.md) — existing infrastructure, remaining work, and validation.
- [Template package management](package-management.md) — `func templates`
  search, list, install, update, and uninstall behavior, including the dedicated template
  feed and the search index format.

Earlier designs and investigations are preserved in the [archive](archive/). Their old command names, source-registration plans, helper inventories, and first-slice constraints are historical; use the current architecture and implementation pages rather than treating archived task lists as requirements.
