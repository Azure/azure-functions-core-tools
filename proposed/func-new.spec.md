# `azfunc new`

Navigation gateway, not a competing specification. Start with [Templates Architecture](../docs/templates/README.md), then the [proposed behavior contract](../docs/templates/architecture.md) and [implementation baseline and authorization gates](../docs/templates/implementation.md).

For the [current command](../docs/templates/architecture.md#azfunc-new), use `azfunc new app` to initialize a project,
`azfunc new list` to browse templates, and `azfunc new <template>` to create a project or add a function.

## Earlier proposal

[NewCommand](../src/Func/Commands/New/NewCommand.cs) takes positional `[template]`, `--output` / `-o`, `--name` / `-n`, `--force`,
`--non-interactive`, `--allow-scripts`, `--list` / `-l`, and `--format`, plus inherited/global options. It has no `--template` / `-t`
(templates may define those), `--path`, positional path or public dry-run. As in `azfunc new app`, `--output` names the
directory and defaults to the current directory; for `azfunc new` it must be an existing project. It creates functions
from installed item templates in an initialized project; `--list` remains unavailable.

`azfunc new` skips first-run setup. Unrecognized projects fail without running setup or modifying the target.

The existing [Templater](../src/Func/Templates/Engine/Templater.cs) lists installed templates, including those exposed
from workload `templateRoot` paths. `azfunc new` filters by item type and effective project language before matching
identities or short names, binds selected-template options, performs native preflight, creates files, and dispatches
merged post actions in plain and JSON modes. Output format is validated before writes. `--list` reports unavailable
before the initialization check. Public dry-run, package lifecycle, and grammar changes remain out of scope; historical
specifications and checkboxes are evidence only.

JSON stdout is exactly one document with snake_case keys and lowercase status values, matching `azfunc setup`. After
creation it includes `success`, `exit_code`, `error` (failures only), `template`, `name`, `language`, `output_path`,
`files`, and a single `post_action_status`: `success`, `failure` (any action failed, was unsupported, or threw), or
`cancelled`. Anything but `success` returns `success: false` and exit code 1 while retaining the created files.
Pre-creation failures contain only `success: false`, `exit_code`, and `error`. In JSON mode, dispatcher diagnostics
and output reported by workload post-actions go to stderr. The current command does not implement this JSON contract.
See [post-action follow-ups](../docs/templates/implementation.md#azfunc-new-post-action-follow-ups).
