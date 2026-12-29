#!/usr/bin/env pwsh
#Requires -Version 7.2
<#
.SYNOPSIS
    Promotes the public API baseline for a release.

.DESCRIPTION
    Merges Unshipped into Shipped in ordinal order, removes duplicates, and
    applies *REMOVED* entries. Both files retain their #nullable enable header;
    Unshipped is reset to that header. Prints the number of API additions and
    removals, including under -WhatIf. Run at GA and each subsequent release,
    not during preview development.

.PARAMETER ProjectDirectory
    Directory containing PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt.
    Defaults to src/Abstractions, independently of the current directory.

.EXAMPLE
    ./eng/scripts/mark-api-shipped.ps1 -WhatIf

.EXAMPLE
    ./eng/scripts/mark-api-shipped.ps1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $ProjectDirectory = (Join-Path $PSScriptRoot '../../src/Abstractions')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$nullableHeader = '#nullable enable'
$removedPrefix = '*REMOVED*'
$projectPath = (Resolve-Path -LiteralPath $ProjectDirectory).Path
$shippedPath = Join-Path $projectPath 'PublicAPI.Shipped.txt'
$unshippedPath = Join-Path $projectPath 'PublicAPI.Unshipped.txt'

function Read-ApiEntries {
    param([Parameter(Mandatory)] [string] $Path)

    $lines = @(Get-Content -LiteralPath $Path -Encoding utf8)
    if ($lines.Count -eq 0 -or $lines[0] -cne $nullableHeader) {
        throw "Expected '$nullableHeader' as the first line of '$Path'. No API files have been changed."
    }

    $lines | Select-Object -Skip 1 | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
}

# Read and validate both baselines before writing either one.
$shipped = @(Read-ApiEntries -Path $shippedPath)
$unshipped = @(Read-ApiEntries -Path $unshippedPath)
$entries = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
$removed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

foreach ($entry in $shipped) {
    [void] $entries.Add($entry)
}

foreach ($entry in $unshipped) {
    if ($entry.StartsWith($removedPrefix, [StringComparison]::Ordinal)) {
        [void] $removed.Add($entry.Substring($removedPrefix.Length))
    } else {
        [void] $entries.Add($entry)
    }
}

$entries.ExceptWith($removed)

$shippedSet = [System.Collections.Generic.HashSet[string]]::new([string[]] $shipped, [StringComparer]::Ordinal)
$additions = @($entries | Where-Object { -not $shippedSet.Contains($_) }).Count
$removals = @($shippedSet | Where-Object { -not $entries.Contains($_) }).Count
$removalText = "$removals removal(s)"
if ($removals -gt 0) {
    $removalText = "$($PSStyle.Bold)$($PSStyle.Foreground.Red)$removalText$($PSStyle.Reset)"
}

Write-Host "Public API promotion for '$projectPath': $additions addition(s), $removalText."

if ($PSCmdlet.ShouldProcess($projectPath, 'Promote public API entries to Shipped and reset Unshipped')) {
    $encoding = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllLines($shippedPath, [string[]] (@($nullableHeader) + @($entries)), $encoding)
    [System.IO.File]::WriteAllLines($unshippedPath, [string[]] @($nullableHeader), $encoding)
}
