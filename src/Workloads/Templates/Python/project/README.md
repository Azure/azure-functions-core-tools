# Python Functions project

This project uses the Python v2 programming model. Files named `function_*.py`
in the `functions` directory are imported at startup, and their `bp` blueprints
are registered with the app. Add functions directly to `function_app.py` or
add blueprint modules to that directory.

To use an item template in an existing project without this discovery setup,
import its `bp` from the generated module and call `app.register_functions(bp)`
in `function_app.py`. Register each blueprint separately.

See the [Python developer reference](https://learn.microsoft.com/en-us/azure/azure-functions/functions-reference-python?pivots=python-mode-decorators)
for more information.

For a uv project, run `uv sync`; for a pip project, create a Python virtual
environment and install `requirements.txt`. Then run `func run`.
`func run --offline` stops before uv sync, or pip installation when
`requirements.txt` exists; remove `--offline` to allow it. `uv run` may access
the network before func starts, even if `--offline` is passed to func.
Running this app as a non-root member of a uv workspace is not supported; use
an independent project outside the workspace or explicitly exclude the app from
workspace membership. If `pyproject.toml` or required workspace metadata cannot
be read, `func run` stops before dependency preparation or host startup; restore
access and retry.
Timer triggers require `AzureWebJobsStorage`; the local setting uses
Azurite by default. Keep `local.settings.json` out of source control.
