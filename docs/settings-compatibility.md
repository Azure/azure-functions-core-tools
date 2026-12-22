# Local settings compatibility

Azure Functions CLI v5 does not decrypt encrypted `local.settings.json` values.
An explicit `IsEncrypted: true` marker (including the string `"true"`) identifies
an encrypted file. The CLI does not expose its application values through the
local-settings snapshot.

- Plaintext values (`IsEncrypted: false`) and the existing missing-marker
  behavior are unchanged.
- Encrypted values cannot supply a worker-runtime fallback or be projected into
  CLI project metadata or ordinary Host application configuration.
- Reading configuration does not fail just because an encrypted file exists.
  Other safe configuration sources remain available.
- Startup rejects an encrypted file before project preparation, even when its
  values are empty or another source could replace them. The marker indicates
  that the user intends to use encrypted settings; overrides do not bypass the
  unsupported encryption boundary.
- The separate `Host` metadata projection is unchanged.

The startup diagnostic is fixed and does not include setting names or values:

> Azure Functions CLI cannot start the Functions Host while local.settings.json is encrypted. Decrypt the file before trying again, or remove it if it is no longer needed.

Use independently supported tooling to decrypt the file before startup, or
remove it if it is no longer needed. This guard does not decrypt, migrate,
rewrite, or remove local settings, access key stores, or write project
configuration. Encryption management and broader settings compatibility remain
separate work.

## Other differences from v4

- **Malformed files:** if `local.settings.json` cannot be read, is not valid
  JSON, or its root is not a JSON object, `azfunc run` warns, ignores the file,
  and continues. The warning includes the parser's line and position. Projects
  without `.func/config.json` instead stop with an error, because their stack
  is read from `FUNCTIONS_WORKER_RUNTIME` in that file.
- **Non-object `Values`:** if `Values` is an array, string, or `null`,
  `azfunc run` warns and starts without any values from the file. Projects
  without `.func/config.json` instead stop with an error, because their stack
  is read from `FUNCTIONS_WORKER_RUNTIME` in `Values`.
- **Unsupported values:** `Values` entries become environment variables.
  Numbers and booleans are converted to strings as written in the file (`7071`,
  `true`). Nested objects, arrays, and `null` are skipped with a single warning
  that lists their keys; store each nested value as its own setting. v4 also
  converted numbers and booleans, and failed to load the whole file on nested
  values.
  The strings your app sees can differ from v4: v4 converted `true` to `"True"`
  and `1e3` to `"1000"`, while v5 passes `"true"` and `"1e3"`. Check any code
  that compares these environment variables as strings.
- **Key Vault references:** values such as
  `@Microsoft.KeyVault(SecretUri=...)` are not resolved. `azfunc run` warns and
  passes the reference text to the app unchanged. v4 resolved them with the
  signed-in Azure identity.
- **`ConnectionStrings`:** not loaded. v4 exposed each entry to the host as
  `ConnectionStrings:<name>`; v5 reads only `Values` and `Host`, so code that
  calls `GetConnectionString` gets nothing locally. Until
  [#5804](https://github.com/Azure/azure-functions-core-tools/issues/5804) is
  resolved, set each one as `ConnectionStrings__<name>` in `Values` or the
  environment, which .NET configuration reads as `ConnectionStrings:<name>`.
- **File location:** `azfunc run` reads `local.settings.json` only from the
  project folder. v4 searched parent folders; v5 does not, and the project
  itself is not resolved from a subfolder. Run `azfunc run` from the project
  root or pass its path.
- **Missing settings:** `azfunc run` reads `AzureWebJobsStorage` only to decide
  whether to start Azurite. v4 also checked that the storage setting and each
  binding's connection setting existed before starting the host; v5 leaves
  those errors to the host.
- **`--language-worker`:** not available. Set
  `languageWorkers__<runtime>__arguments` in `Values` or the environment
  instead, for example `"languageWorkers__node__arguments": "--inspect=9229"`
  to attach a Node.js debugger.

## Removed v4 settings commands

v5 does not include the v4 commands that managed `local.settings.json` or synced
app settings with Azure. Use these replacements instead.

| v4 command | v5 replacement |
| --- | --- |
| `func settings add`, `delete`, `list` | Edit `local.settings.json` directly. |
| `func settings encrypt` | Not supported. Keep secrets out of the file by setting them as environment variables. |
| `func settings decrypt` | Run it with v4 Core Tools before using v5, since v5 cannot start with an encrypted file. |
| `func azure functionapp fetch-app-settings` (`fetch`) | `az functionapp config appsettings list -g <resource-group> -n <app-name>` |
| `func azure functionapp publish --publish-local-settings` (`-i`) or `--publish-settings-only` (`-o`) | See [Configure function app settings](https://learn.microsoft.com/azure/azure-functions/functions-how-to-use-azure-function-app-settings). |
| `func azure storage fetch-connection-string` | `az storage account show-connection-string -g <resource-group> -n <account-name>` |

> [!WARNING]
> Unlike the v4 fetch commands, the two `az` commands above don't save anything
> locally. They print app settings and a storage connection string to stdout, so
> running them in CI can put secrets in your build logs.
