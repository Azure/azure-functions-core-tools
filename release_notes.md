# Azure Functions CLI

#### Host Version

- Host Runtime Version: 4.1055.300
- In-Proc CLI:
  - CLI Version: 4.9.0
  - Host Runtime Version: 4.52.200 (includes 4.852.200, 4.652.200)

#### Breaking Changes

- **Python 3.9 is no longer supported.** This version has reached end-of-life. Please upgrade to Python 3.10 or later to continue using Azure Functions Core Tools.

#### Changes
- Logic Apps Standard apps (`APP_KIND=workflowapp`) can use the default out-of-process host while retaining `FUNCTIONS_WORKER_RUNTIME=dotnet`, including with `--runtime default`. Automatic selection uses the default host when `LOGICAPP_INPROC_REDIRECT` is absent or `0`; set it to `1` to retain legacy in-process routing. Ordinary Functions host selection is unchanged.
- Fixed `func kubernetes deploy` not completing for LoadBalancer services whose ingress reports only a hostname (such as Docker Desktop). The command now falls back to the ingress hostname when no IP is set, and keeps polling until an ingress entry has an address. (#3215)
