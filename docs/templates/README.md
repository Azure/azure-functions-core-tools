# Templates Architecture

CLI v5 Templates Architecture describes the Template Engine for creating Functions projects with `func init` and adding functions with `func new`.

`func init` filters installed project templates by type and language, selects the unique `func-{stack}` short name, and binds template options from `func.host.json` to native Template Engine parameters. It uses Template Engine dry-run results to validate parameters and detect overwrites before changing the target. If no applicable project templates are installed, it falls back to the existing Stack initializer; if templates exist without a unique default, it fails rather than silently falling back.

Template-driven project initialization is not release-qualified, and `func new` still reports that function generation and template listing are temporarily unavailable.

Use `func init <path> --allow-scripts yes|no|prompt` to control template script post-actions. `yes` runs them without confirmation, `no` skips them and shows manual instructions, and `prompt` asks before each script (skipping when confirmation is unavailable). When omitted, the CLI prompts on interactive consoles and skips otherwise. Allowed scripts run with your full permissions; this is consent, not a sandbox. Skipping a script does not fail initialization. This option does not control Stack scaffolding or setup.

The first generation command slice targets .NET 10 isolated/C# with the workload-provided project, HTTP trigger, and Timer trigger templates. Microsoft.TemplateEngine owns discovery and the persistent cache in the CLI hive. `func templates` lists installed templates and manages standalone packages independently of generation. Search uses a separate index and requires an explicitly configured URL until the Functions index is published.

- [Architecture](architecture.md) — current foundation, proposed design, and component responsibilities.
- [Implementation](implementation.md) — existing infrastructure, remaining work, and validation.
- [Template package management](package-management.md) — `func templates`
  search, list, install, update, and uninstall behavior, including the dedicated template
  feed and the search index format.

Earlier designs and investigations are preserved in the [archive](archive/). Their old command names, source-registration plans, helper inventories, and first-slice constraints are historical; use the current architecture and implementation pages rather than treating archived task lists as requirements.
