# Templates Architecture

CLI v5 Templates Architecture describes the Template Engine for creating Functions projects with `func init` and adding functions with `func new`.

`func init [template-name] [--output <path>]` uses an installed project template's short name, or asks the selected `IProjectStack` for its default identity when no name is supplied. The output defaults to the current directory. Dry runs validate parameters and conflicts before writes. Adoption and missing-language completion use the stack's optional template and preserve existing files; an explicit template requires `--force` for an existing project. PowerShell creation requires a compatible template that is not yet shipped.

Template-driven project initialization and `func new` function generation are implemented but not release-qualified.
`func new --list` lists the function templates available for the project.

Use `--allow-scripts yes|no|prompt` with `func init` or `func new` to control template script post-actions. `yes` runs them without confirmation, `no` skips them and shows manual instructions, and `prompt` asks before each script (skipping when confirmation is unavailable). When omitted, the CLI prompts on interactive consoles and skips otherwise. Allowed scripts run with your full permissions; this is consent, not a sandbox. Skipping a script does not fail initialization; `func new` keeps the created function but exits with code 1. `func new` never prompts with `--non-interactive` or `--format json`, so `prompt` skips there. This option does not control Stack scaffolding or setup.

The first generation command slice targets .NET 10 isolated/C# with the workload-provided project, HTTP trigger, and Timer trigger templates. Microsoft.TemplateEngine owns discovery and the persistent cache in the CLI hive. Custom constraints remain a separate increment. Standalone package install and uninstall are available through `func templates`, independently of generation. Search awaits the separate CDN-backed index and client.

- [Architecture](architecture.md) — current foundation, proposed design, and component responsibilities.
- [Implementation](implementation.md) — existing infrastructure, remaining work, and validation.
- [Template package management](package-management.md) — `func templates`
  install and uninstall behavior, including the dedicated template feed, and the
  future CDN-backed search design.

Earlier designs and investigations are preserved in the [archive](archive/). Their old command names, source-registration plans, helper inventories, and first-slice constraints are historical; use the current architecture and implementation pages rather than treating archived task lists as requirements.
