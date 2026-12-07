#Requires -Version 7
<#
.SYNOPSIS
    Generates the temporary `func templates search` index from an anonymous NuGet V3 feed.

.DESCRIPTION
    Stand-in for the Functions template index producer until the CDN index is published.
    Enumerates the feed's listed packages, keeps the latest stable version of every package whose nuspec
    package types are exactly FuncTemplate (the same rule `func templates install` enforces), and writes one
    entry per non-hidden `.template.config/template.json` in the version 2.0 `dotnet new search` cache format.
    Template `Stacks` are taken from the template's `tags.stack`.

.EXAMPLE
    pwsh ./eng/scripts/generate-template-search-index.ps1
#>
[CmdletBinding()]
param(
    [string] $Source = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/pre-release/nuget/v3/index.json',
    [string] $OutputPath = (Join-Path $PSScriptRoot '..' 'templates' 'search-index.json')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression

$PackageType = 'FuncTemplate'
$PageSize = 1000

function Get-Resource([object] $ServiceIndex, [string] $Type) {
    $resource = $ServiceIndex.resources | Where-Object { $_.'@type' -eq $Type } | Select-Object -First 1
    if (-not $resource) { throw "The feed does not expose a '$Type' resource." }
    return $resource.'@id'.TrimEnd('/') + '/'
}

function Get-LatestStableVersion([string[]] $Versions) {
    $Versions |
        Where-Object { ($_ -split '\+', 2)[0] -notmatch '-' } |
        Sort-Object -Property { [version](($_ -split '\+')[0]) } -Descending |
        Select-Object -First 1
}

function Test-FuncTemplatePackage([xml] $Nuspec) {
    $namespace = [System.Xml.XmlNamespaceManager]::new($Nuspec.NameTable)
    $namespace.AddNamespace('n', $Nuspec.DocumentElement.NamespaceURI)
    $types = @($Nuspec.SelectNodes('/n:package/n:metadata/n:packageTypes/n:packageType', $namespace) | ForEach-Object { $_.GetAttribute('name') })
    return $types.Count -gt 0 -and -not ($types | Where-Object { $_ -ne $PackageType })
}

function Get-Property([object] $Object, [string] $Name) {
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($property) { return $property.Value }
    return $null
}

function Read-ZipText([System.IO.Compression.ZipArchive] $Archive, [string] $Path) {
    $entry = $Archive.GetEntry($Path)
    if (-not $entry) { return $null }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function ConvertTo-IndexTemplate([object] $Template) {
    $shortNames = @(Get-Property $Template 'shortName' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $tags = [ordered]@{}
    $tagObject = Get-Property $Template 'tags'
    if ($tagObject) {
        foreach ($tag in $tagObject.PSObject.Properties | Sort-Object Name) {
            if ($tag.Value -is [string] -and $tag.Value) { $tags[$tag.Name] = $tag.Value }
        }
    }

    $parameters = @()
    $symbols = Get-Property $Template 'symbols'
    if ($symbols) {
        foreach ($symbol in $symbols.PSObject.Properties) {
            if ((Get-Property $symbol.Value 'type') -ne 'parameter') { continue }
            $parameter = [ordered]@{ Name = $symbol.Name }
            if ($dataType = Get-Property $symbol.Value 'datatype') { $parameter.DataType = $dataType }
            if ($description = Get-Property $symbol.Value 'description') { $parameter.Description = $description }
            if ($choiceList = Get-Property $symbol.Value 'choices') {
                $choices = [ordered]@{}
                foreach ($choice in $choiceList) {
                    $entry = [ordered]@{}
                    if ($displayName = Get-Property $choice 'displayName') { $entry.DisplayName = $displayName }
                    if ($choiceDescription = Get-Property $choice 'description') { $entry.Description = $choiceDescription }
                    $choices[$choice.choice] = $entry
                }
                $parameter.Choices = $choices
            }
            $parameters += $parameter
        }
    }

    $result = [ordered]@{
        Identity      = Get-Property $Template 'identity'
        Name          = Get-Property $Template 'name'
        ShortNameList = $shortNames
    }
    if ($groupIdentity = Get-Property $Template 'groupIdentity') { $result.GroupIdentity = $groupIdentity }
    if ($null -ne ($precedence = Get-Property $Template 'precedence')) { $result.Precedence = [int]$precedence }
    if ($author = Get-Property $Template 'author') { $result.Author = $author }
    if ($description = Get-Property $Template 'description') { $result.Description = $description }
    if ($classifications = @(Get-Property $Template 'classifications')) { $result.Classifications = $classifications }
    if ($tags.Count) { $result.TagsCollection = $tags }
    if ($parameters.Count) { $result.Parameters = $parameters }
    $result.Stacks = @($tags['stack'] | Where-Object { $_ })
    return $result
}

$serviceIndex = Invoke-RestMethod -Uri $Source
$searchUrl = Get-Resource $serviceIndex 'SearchQueryService/3.0.0-beta'
$baseUrl = Get-Resource $serviceIndex 'PackageBaseAddress/3.0.0'

$listed = @()
for ($skip = 0; ; $skip += $PageSize) {
    $page = Invoke-RestMethod -Uri "$($searchUrl)?q=&prerelease=false&semVerLevel=2.0.0&take=$PageSize&skip=$skip"
    $listed += @($page.data)
    if (@($page.data).Count -lt $PageSize) { break }
}

$packages = @()
foreach ($candidate in $listed | Sort-Object id) {
    $version = Get-LatestStableVersion @($candidate.versions.version)
    if (-not $version) { continue }
    $id = $candidate.id.ToLowerInvariant()
    $normalizedVersion = ($version -split '\+', 2)[0].ToLowerInvariant()
    [xml] $nuspec = (Invoke-WebRequest -Uri "$baseUrl$id/$normalizedVersion/$id.nuspec").Content.TrimStart([char]0xFEFF)
    if (-not (Test-FuncTemplatePackage $nuspec)) {
        Write-Verbose "Skipping $($candidate.id) $version (not a $PackageType package)."
        continue
    }

    $response = Invoke-WebRequest -Uri "$baseUrl$id/$normalizedVersion/$id.$normalizedVersion.nupkg"
    $archive = [System.IO.Compression.ZipArchive]::new([System.IO.MemoryStream]::new($response.Content))
    try {
        $templates = @()
        foreach ($entry in $archive.Entries | Where-Object { $_.FullName -match '(^|/)\.template\.config/template\.json$' } | Sort-Object FullName) {
            $template = Read-ZipText $archive $entry.FullName | ConvertFrom-Json -Depth 64
            $hostJson = Read-ZipText $archive ($entry.FullName -replace 'template\.json$', 'func.host.json')
            if ($hostJson -and (Get-Property ($hostJson | ConvertFrom-Json -Depth 64) 'isHidden') -eq $true) {
                Write-Verbose "Skipping hidden template $($entry.FullName) in $($candidate.id)."
                continue
            }
            $templates += ConvertTo-IndexTemplate $template
        }
    }
    finally {
        $archive.Dispose()
    }

    if (-not $templates.Count) {
        Write-Warning "$($candidate.id) $version has no visible templates; skipping."
        continue
    }

    $metadata = $nuspec.package.metadata
    $package = [ordered]@{
        Name    = $metadata['id'].InnerText
        Version = $metadata['version'].InnerText
    }
    if ($packageDescription = $metadata['description']?.InnerText) { $package.Description = $packageDescription }
    $package.Templates = @($templates | Sort-Object { $_.Identity })
    $packages += $package
    Write-Host "Indexed $($package.Name) $($package.Version) ($($templates.Count) template(s))."
}

$index = [ordered]@{
    Version          = '2.0'
    TemplatePackages = $packages
}

$json = ($index | ConvertTo-Json -Depth 32) -replace "`r`n", "`n"
$resolvedOutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path $resolvedOutputPath) | Out-Null
[System.IO.File]::WriteAllText($resolvedOutputPath, "$json`n", [System.Text.UTF8Encoding]::new($false))
Write-Host "Wrote $($packages.Count) package(s) to $OutputPath."
