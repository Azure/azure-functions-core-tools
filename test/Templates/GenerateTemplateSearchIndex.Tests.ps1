#!/usr/bin/env pwsh
#Requires -Version 7

$ErrorActionPreference = 'Stop'
$generator = Join-Path $PSScriptRoot '../../eng/scripts/generate-template-search-index.ps1'
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) "func-template-index-$([Guid]::NewGuid().ToString('N'))"
$requestedUris = [System.Collections.Generic.List[string]]::new()

$stream = [System.IO.MemoryStream]::new()
$archive = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
$writer = [System.IO.StreamWriter]::new($archive.CreateEntry('.template.config/template.json').Open())
$writer.Write('{"identity":"test.template","name":"Test","shortName":"test","tags":{"stack":"dotnet"}}')
$writer.Dispose()
$archive.Dispose()
$nupkgBytes = $stream.ToArray()
$stream.Dispose()

function Invoke-RestMethod {
    param([string] $Uri)

    if ($Uri -eq 'https://feed.example/v3/index.json') {
        return [pscustomobject]@{
            resources = @(
                [pscustomobject]@{ '@type' = 'SearchQueryService/3.0.0-beta'; '@id' = 'https://feed.example/search' }
                [pscustomobject]@{ '@type' = 'PackageBaseAddress/3.0.0'; '@id' = 'https://feed.example/flat' }
            )
        }
    }

    if ($Uri.StartsWith('https://feed.example/search/?')) {
        return [pscustomobject]@{
            data = @(
                [pscustomobject]@{
                    id = 'Hyphen.Metadata'
                    versions = @(
                        [pscustomobject]@{ version = '1.2.2' }
                        [pscustomobject]@{ version = '1.2.3+build-42' }
                        [pscustomobject]@{ version = '1.3.0-rc.1+build-50' }
                    )
                }
                [pscustomobject]@{
                    id = 'Plain.Metadata'
                    versions = @(
                        [pscustomobject]@{ version = '2.3.3' }
                        [pscustomobject]@{ version = '2.3.4+build42' }
                        [pscustomobject]@{ version = '2.4.0-rc.1+build42' }
                    )
                }
                [pscustomobject]@{
                    id = 'Plain.Stable'
                    versions = @(
                        [pscustomobject]@{ version = '3.1.0' }
                        [pscustomobject]@{ version = '3.2.0-preview' }
                    )
                }
                [pscustomobject]@{
                    id = 'Prerelease.Only'
                    versions = @([pscustomobject]@{ version = '4.0.0-preview' })
                }
            )
        }
    }

    throw "Unexpected feed request: $Uri"
}

function Invoke-WebRequest {
    param([string] $Uri)

    $requestedUris.Add($Uri)
    switch ($Uri) {
        'https://feed.example/flat/hyphen.metadata/1.2.3/hyphen.metadata.nuspec' {
            return [pscustomobject]@{ Content = '<package><metadata><id>Hyphen.Metadata</id><version>1.2.3+build-42</version><packageTypes><packageType name="FuncTemplate" /></packageTypes></metadata></package>' }
        }
        'https://feed.example/flat/plain.metadata/2.3.4/plain.metadata.nuspec' {
            return [pscustomobject]@{ Content = '<package><metadata><id>Plain.Metadata</id><version>2.3.4+build42</version><packageTypes><packageType name="FuncTemplate" /></packageTypes></metadata></package>' }
        }
        'https://feed.example/flat/plain.stable/3.1.0/plain.stable.nuspec' {
            return [pscustomobject]@{ Content = '<package><metadata><id>Plain.Stable</id><version>3.1.0</version><packageTypes><packageType name="FuncTemplate" /></packageTypes></metadata></package>' }
        }
        { $_ -in @(
            'https://feed.example/flat/hyphen.metadata/1.2.3/hyphen.metadata.1.2.3.nupkg'
            'https://feed.example/flat/plain.metadata/2.3.4/plain.metadata.2.3.4.nupkg'
            'https://feed.example/flat/plain.stable/3.1.0/plain.stable.3.1.0.nupkg'
        ) } {
            return [pscustomobject]@{ Content = $nupkgBytes }
        }
        default { throw "Unexpected package request: $Uri" }
    }
}

New-Item -ItemType Directory -Path $testRoot | Out-Null
Push-Location $testRoot
try {
    & $generator -Source 'https://feed.example/v3/index.json' -OutputPath 'search-index.json'

    $outputPath = Join-Path $testRoot 'search-index.json'
    if (-not (Test-Path -LiteralPath $outputPath -PathType Leaf)) {
        throw 'The index was not written relative to the PowerShell working directory.'
    }

    $index = Get-Content -LiteralPath $outputPath -Raw | ConvertFrom-Json
    if ($index.TemplatePackages.Count -ne 3 -or
        $index.TemplatePackages[0].Version -ne '1.2.3+build-42' -or
        $index.TemplatePackages[1].Version -ne '2.3.4+build42' -or
        $index.TemplatePackages[2].Version -ne '3.1.0') {
        throw 'The index did not select the latest stable versions.'
    }
    if ($requestedUris.Count -ne 6) {
        throw "Expected six normalized package requests; got $($requestedUris.Count)."
    }

    $nestedOutputPath = Join-Path $testRoot 'nested/index.json'
    & $generator -Source 'https://feed.example/v3/index.json' -OutputPath $nestedOutputPath
    if (-not (Test-Path -LiteralPath $nestedOutputPath -PathType Leaf)) {
        throw 'The index was not written to the absolute nested output path.'
    }
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $testRoot -Recurse -Force
}

Write-Host 'Template search index generator tests passed.'
