# Azure.Functions.Cli.Workloads.Python

## 1.0.0-preview.3

- Retarget the stack workload to `net11.0` for the .NET 11-based Azure Functions CLI; generated Python applications are unchanged.
- Reject Python 3.9 virtual environments when running a Functions app. (#5959)
- Add a workload template root with placeholder scaffolding for future Python templates. (#5960)
- Bundle Python v2 project, HTTP trigger, and timer trigger templates in the stack workload. (#5996)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.7 or later for the .NET 11 runtime and contracts.
- Add uv support for Python function apps. The legacy `func init --stack python` initializer scaffolds `pyproject.toml` and `.python-version` when uv is available; `--package-manager uv|pip` overrides detection.
- `func run` detects uv projects from `uv.lock` or `[tool.uv]` tables (with `poetry.lock` taking precedence when no `uv.lock` exists; `[tool.uv.pip]` settings are ignored and `[tool.uv] managed = false` opts out), runs `uv sync`, and exports `requirements.txt` with packaged roots retained non-editably. When uv is unavailable, it warns and falls back to pip if `requirements.txt` exists; otherwise it fails with install guidance. The fallback can bootstrap missing pip with `ensurepip` in a verified, non-symlink local `.venv`.
- `uv run func run` is supported; func uses the same uv project environment.
- Clear errors for missing uv, failed `uv sync`, missing interpreters, and unsupported Python versions.
- Python versions are validated per platform against the installed worker payload, and the scaffolded `.python-version` pin is platform-aware (3.15 on `win-arm64`, 3.13 elsewhere).
- Non-root uv workspace-member apps are rejected before dependency preparation; use an independent project outside the workspace or explicitly exclude the app from membership. This does not add full workspace support.
- If an existing `pyproject.toml` or required workspace metadata is unreadable, `func run` stops before dependency preparation or host startup with an actionable access error instead of choosing a package manager from partial settings.
- If worker-payload enumeration is unavailable or fails with an I/O/access error, Python version validation uses the complete per-RID fallback table rather than partial payload results.
- `func run --offline` fails before uv sync, or before pip installation when `requirements.txt` exists, instead of accessing the network.

### Template support

- The Python project template accepts `--package-manager uv|pip`, choosing uv by default when found and pip otherwise. Template-based init runs `uv sync` for uv projects and fails with install guidance when uv is explicitly selected but missing.
- Full pip template restore remains a follow-up: [#6074](https://github.com/Azure/azure-functions-core-tools/issues/6074).
- Add uv support for Python function apps. `func init --stack python` scaffolds `pyproject.toml` and `.python-version` when uv is on PATH; `--package-manager uv|pip` overrides detection.
- `func run` detects uv projects from `uv.lock` or `[tool.uv]` tables (with `poetry.lock` taking precedence when no `uv.lock` exists; `[tool.uv.pip]` settings are ignored and `[tool.uv] managed = false` opts out), runs `uv sync`, and exports `requirements.txt` with packaged roots retained non-editably. Falls back to pip with a warning when uv is not installed.
- `uv run func run` is supported; func uses the same uv project environment.
- Clear errors for missing uv, failed `uv sync`, missing interpreters, and unsupported Python versions.
- Python versions are validated per platform against the installed worker payload, and the scaffolded `.python-version` pin is platform-aware (3.15 on `win-arm64`, 3.13 elsewhere).

## 1.0.0-preview.2

- Register shared stack and language metadata through `IProjectStack`, keeping existing `func init` scaffolding and options unchanged. (#5707)
- Package through the shared workload SDK with a generated manifest instead of a checked-in manifest. (#5523)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.4 or later for the new `IProjectStack` contract; older CLIs cannot safely load this binary.
