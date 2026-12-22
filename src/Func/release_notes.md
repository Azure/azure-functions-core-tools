### Azure Functions CLI <version>

- Mark startup warnings in compact and plain output, and retain compact warnings if a later initialization step fails. (#6356)
- Numbers and booleans in `local.settings.json` `Values` are now passed to the app as strings. Previously they were dropped. (#6034)
- `azfunc run` now warns about an unreadable `local.settings.json`, unsupported values and Key Vault references. `azfunc publish` now links to publishing guidance. (#6034)
