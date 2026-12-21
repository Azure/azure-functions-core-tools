# Azure Functions CLI – Extension Bundles workload (dev notes)

Repo-only notes for contributors. Not packaged into the nupkg.

## Version mapping

The workload package version maps directly to its bundle payload version.
The stable, preview, and experimental channel pins are defined in
`eng/build/Workloads/Workloads.ExtensionBundles.Version.props` (currently
`4.39.1`, `4.50.0`, and `4.8.0`). A non-stable package adds the channel and
revision as its prerelease suffix, for example `4.50.0-preview.1`.

## Build-time channel selection

The CDN bundle id used at pack time is driven by `$(BundleChannel)` in
`Directory.Version.props`:

```bash
dotnet pack ... /p:BundleChannel=preview
dotnet pack ... /p:BundleChannel=experimental
```

## Layout

The package places the bundle payload under `tools/any/<BundleVersion>/`
so the on-disk layout matches what the host's `ExtensionBundleManager`
expects to probe (`<downloadPath>/<version>/...`). After install:

```
<workload-home>/workloads/azure.functions.cli.workloads.extensionbundles/<version>/
  tools/any/
    <BundleVersion>/         ← extension bundle root (bin/, extensions.json, ...)
  workload.json
```

The CLI bundle resolver sets `downloadPath` to `<install>/tools/any/`
and the host walks the `<BundleVersion>/` child for the requested version.
`tools/any/` is the canonical content-workload payload path.
