# Azure Functions CLI – Python workload

This workload extends the Azure Functions CLI (`func`) with Python project
support: `func init --stack python` template selection, template-owned options,
and (via the workload model) any future Python-only commands.

## Install

```bash
func workload install Azure.Functions.Cli.Workloads.Python
# or by alias
func workload install python
```

## Status

Preview. Creation selects `Azure.Functions.Cli.Python.Project.Python` from
installed project templates. Adoption only persists CLI configuration.

## Item templates

Item templates name functions the way Core Tools v4 does. A valid `--name` is
the function name and, for HTTP triggers, the route. A valid name starts with a
letter, ends with a letter or digit, and has 2-128 letters, digits, or
underscores. Any other name uses the template's default name (for example
`http_trigger`) and prints "Function Name is not valid.". Like v4, the host
rejects the name `host` when it starts. The `function_` prefix belongs only to
the blueprint module filename (`functions/function_<name>.py`) used by project
discovery, not to function names or HTTP routes.

## Package managers

When creating a project, `func init --stack python` gives an explicit
`--package-manager pip` or `--package-manager uv` choice precedence over
project detection. It then preserves the package manager detected from an
existing uv- or pip-managed project. When there is no existing project choice
and no explicit choice, the fresh-project default is uv.
uv projects generate `pyproject.toml` and `.python-version` and restore dependencies with `uv sync`.
uv must already be installed.
If uv restore finds the app is a non-root workspace member, initialization fails
before `uv sync`; use an independent project or exclude the app from workspace
membership. Scaffolded files remain in the destination if restore fails.
The template pins Python 3.15 by default, which is supported on all platforms.
These are template-owned options, not initializer options.
Initialization refuses to overwrite existing files. To scaffold a fresh app,
use `--output` with a new or empty directory. Existing lock files can affect
restoration and later package-manager detection; reconcile them when switching
managers.

`func run` (or `func start`) detects uv projects from `uv.lock` or uv project
configuration and syncs them with `uv sync --project <project-directory>`
before starting the host. `[tool.uv] managed = false` opts out. uv project
settings take precedence over `poetry.lock`; `[tool.uv.pip]` and
`[[tool.uv.index]]` alone do not select uv. A requirements-only directory is
pip-managed even if it has a stale `uv.lock`. When both `uv.lock` and
`poetry.lock` exist, unambiguous project settings determine the manager;
otherwise, remove the unused lockfile.
`uv run func run` is also supported.
uv configuration and `UV_*` environment variables are honored, including
`UV_PROJECT_ENVIRONMENT`; an unrelated activated environment is not used.

After sync, func exports `requirements.txt` for pip-based builds without
overwriting user-authored files, including files created while export is
running. Exported dependency hashes are retained. If uv is unavailable, pip
fallback requires a fully hashed `requirements.txt` and runs pip with
`--require-hashes`; failed installs stop host startup. A failed uv sync or
export also stops startup. Missing pip can be bootstrapped only in a verified,
non-symlink project-local `.venv`.

Python 3.11 or later is required. Python versions are checked against the
installed worker payload for the current platform, with a built-in fallback
when the payload is unavailable; older versions in the payload are ignored.
Non-root uv workspace members and unreadable manifests fail before host
startup; use an independent project or exclude the app from workspace
membership.

On Windows, the Python 3.15 worker needs the base interpreter's
`python315.dll`. For each run, func adds the selected environment's base Python
folder (`sys.base_prefix`) to the front of the host's `PATH`, moving it there if
it's already listed later, so another Python's `python315.dll` can't be loaded
instead. uv-managed Python or Python installed without "Add to PATH" works
without manual `PATH` changes. Your shell
`PATH` is unchanged. If func warns that it could not find `python315.dll`,
check that `<environment>\Scripts\python.exe -c "import sys; print(sys.base_prefix)"`
prints a folder that contains `python315.dll`, or recreate the environment.

The Python 3.15 worker restarts itself as a native executable that doesn't see
the selected virtual environment. For each run, func adds the environment's
`site-packages` folder to the host's `PYTHONPATH`, ahead of any `PYTHONPATH`
set in `local.settings.json` or your shell, so packages installed with uv or
pip can be imported. Your shell `PYTHONPATH` is unchanged. Until the Python
worker supports virtual environments directly, two differences from earlier
Python versions remain on 3.15:

- Packages bundled with the worker, such as `azure-functions`, take precedence
  over the versions installed in your environment.
- `.pth` files in the environment, such as those created by editable installs,
  aren't processed.

On Windows, the Python worker can't load its files from a path longer than 259
characters. Before starting the host, func checks the installed worker for the
selected Python version: Python, extension module, and DLL files for 3.15.
Earlier versions can open long Python file paths only when Windows long paths
are enabled (`LongPathsEnabled`, off by default), so func checks their Python
files only when it's off, and always checks extension modules and DLLs. If one
is too long, func stops with an error naming the file and its length. Set
`FUNC_CLI_WORKLOADS_HOME` to a shorter folder, such as `C:\fwh`, reinstall the
workloads there, and try again. Deep project or virtual environment folders can
hit the same limit and aren't checked.

The stack's `IProjectStack.ReadProjectAttributesAsync` reports `packageManager` as `pip` or `uv`
when project manifests or lock files establish the manager, `uvWorkspace` as
`member` for a non-root workspace app, and `programmingModel` as `v2` when
the project has an unambiguous v2 entry point. Empty or nonexistent directories
have no detected attributes; template creation defaults to uv for a fresh
project, while runtime preparation defaults to pip when no manager is detected.
Template restore and host startup use the internal typed `GetProjectAttributesAsync`
method. `PythonProjectAttributes.ToEnumerable()` supplies
the template-facing attribute pairs through `IProjectStack`.

`func run --offline` stops before uv sync or pip dependency installation.
`func init --offline` controls workload resolution, not uv networking.
Full pip template restore is tracked in [#6074](https://github.com/Azure/azure-functions-core-tools/issues/6074).

## Template package references

A Python project or item template can opt into the standard add-reference
post action to declare an ordinary package without installing it. The action
does not add extras or dependency groups, including dev groups. See the
[template-authoring example](../../../../docs/building-a-workload.md#declaring-a-python-package)
for arguments and target selection.

- **pip — `requirements.txt`:** The action appends to an existing file,
  which can be empty. It preserves comments, line endings, and supported
  standalone pip settings such as index options. It won't edit a file with
  includes (`-r`), constraint files (`-c`), hash checking (including
  `--require-hashes` or hashed entries), unsupported pip options (including
  abbreviated inline options), or opaque entries such as bare URLs or local
  paths. Use UTF-8 and standard line endings.
- **uv — `pyproject.toml`:** The action edits the static `dependencies`
  string array in a conventional `[project]` table. It supports single-line,
  multiline, and empty arrays, and adds the array if the table exists and
  does not declare dependencies dynamically. It leaves comments, optional
  dependencies, groups, and unrelated settings alone. Malformed TOML,
  duplicate keys, dynamic dependencies, non-array values or non-string
  entries, and unsupported structures such as an inline `project` table
  require manual editing.

The action won't create a missing manifest or edit an inactive one. It won't
edit a uv-generated `requirements.txt` export, even when it is explicitly
targeted. If both manifests exist in a uv project, use `pyproject.toml`.
Targets must be regular files with the exact active manifest filename.
Targets outside the output tree or reached through a symlink or junction
below the output root, non-root uv workspace members, and manifests with
text encodings the action can't preserve are not supported. On Unix,
`pyproject.toml` files consulted to detect uv must also be regular files.

**Already declared?** Names are compared case-insensitively, with any run of
`.`, `_`, and `-` treated as a single `-`. If the package has exactly one
ordinary, unconditional declaration, a request with no version or the same
constraint text (ignoring insignificant whitespace) succeeds without an edit.
For example, a request to add `httpx>=0.27,<1` leaves an existing
`HTTPX>=0.27, <1` alone, but an existing unpinned `httpx` needs manual
reconciliation. Existing extras on an ordinary declaration are preserved.
An unversioned request also leaves valid existing wildcard, local-version,
and arbitrary-equality constraints unchanged, even though templates can't
request those constraints. Malformed constraints require a manual fix.
Different constraints, duplicate declarations, conditional entries, direct
references, or a matching uv source override also require manual reconciliation.
The action leaves the affected file unchanged: it does not upgrade an existing
declaration, reorder clauses, or decide whether a different range would
satisfy the request.

**If an edit fails:** On Unix, the action leaves the manifest unchanged if
it can't preserve its owner, group, or access metadata, such as a custom ACL.
On Windows, a failed replacement may report the path to a backup retained
when automatic recovery couldn't restore the original. Check the current
manifest and keep the backup until you've recovered what you need. If another
process is updating the manifest, wait for it to finish before retrying. If
the action detects that the manifest has changed since it was read, it won't
overwrite the newer contents. Review the latest manifest before retrying.

**Restore separately.** If you need to edit the manifest manually, follow the
template's instructions to add or reconcile the declaration. The declaration
action never resolves or installs packages and doesn't change lockfiles,
environments, or generated exports. A later uv restore (or a
manual `uv sync` from the project directory) owns lockfile and environment
updates; the existing run workflow owns export generation. For pip, install
from the updated `requirements.txt` using your normal pip workflow.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
