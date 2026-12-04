#!/usr/bin/env pwsh
#Requires -Version 7.0

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$scriptPath = Join-Path $PSScriptRoot '../../eng/scripts/mark-api-shipped.ps1'
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) "func-api-promotion-$([Guid]::NewGuid().ToString('N'))"
$header = '#nullable enable'

function New-Baseline {
    param(
        [string] $Name,
        [string[]] $Shipped = @($header),
        [string[]] $Unshipped = @($header)
    )

    $directory = Join-Path $testRoot $Name
    [void] [System.IO.Directory]::CreateDirectory($directory)
    Set-Content -LiteralPath (Join-Path $directory 'PublicAPI.Shipped.txt') -Value $Shipped -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $directory 'PublicAPI.Unshipped.txt') -Value $Unshipped -Encoding utf8NoBOM
    return $directory
}

function Assert-Baseline {
    param([string] $Directory, [string[]] $Shipped, [string[]] $Unshipped = @($header))

    foreach ($baseline in @(
        @{ Name = 'Shipped'; Expected = $Shipped },
        @{ Name = 'Unshipped'; Expected = $Unshipped }
    )) {
        $path = Join-Path $Directory "PublicAPI.$($baseline.Name).txt"
        $expected = ($baseline.Expected -join [Environment]::NewLine) + [Environment]::NewLine
        $actual = [System.IO.File]::ReadAllText($path)
        if ($actual -cne $expected) {
            throw "$path did not match the expected baseline.`nExpected:`n$expected`nActual:`n$actual"
        }

        $bytes = [System.IO.File]::ReadAllBytes($path)
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
            throw "$path contains an unexpected UTF-8 BOM."
        }
    }
}

function Assert-PromotionFails {
    param([string] $Directory, [string] $ExpectedMessage)

    $before = @{}
    foreach ($file in Get-ChildItem -LiteralPath $Directory -File) {
        $before[$file.FullName] = [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($file.FullName))
    }

    $failure = $null
    try {
        & $scriptPath -ProjectDirectory $Directory
    } catch {
        $failure = $_
    }

    if ($null -eq $failure -or -not $failure.Exception.Message.Contains($ExpectedMessage)) {
        throw "Expected promotion to fail with '$ExpectedMessage', but got '$failure'."
    }

    foreach ($path in $before.Keys) {
        if ([Convert]::ToBase64String([System.IO.File]::ReadAllBytes($path)) -cne $before[$path]) {
            throw "Failed promotion changed '$path'."
        }
    }
}

try {
    # Case-distinct APIs must survive deduplication and removal independently.
    $unicodeApi = "Example.$([char] 0x00C9)clair"
    $directory = New-Baseline -Name 'merge [literal path]' `
        -Shipped @($header, 'Example.Zebra', 'Example.Old', 'Example.Case', 'Example.case', '') `
        -Unshipped @($header, 'Example.Beta', '*REMOVED*Example.Old', 'Example.Alpha', 'Example.Zebra',
            '*REMOVED*Example.Case', '*REMOVED*Example.Transient', 'Example.Transient', $unicodeApi, '', ' ')
    $expected = @($header, 'Example.Alpha', 'Example.Beta', 'Example.Zebra', 'Example.case', $unicodeApi)
    & $scriptPath -ProjectDirectory $directory
    Assert-Baseline -Directory $directory -Shipped $expected

    & $scriptPath -ProjectDirectory $directory
    Assert-Baseline -Directory $directory -Shipped $expected

    $directory = New-Baseline -Name 'first-release' -Unshipped @($header, 'Example.Zebra', 'Example.Alpha')
    & $scriptPath -ProjectDirectory $directory
    Assert-Baseline -Directory $directory -Shipped @($header, 'Example.Alpha', 'Example.Zebra')

    $directory = New-Baseline -Name 'remove-last-entry' -Shipped @($header, 'Example.Old') `
        -Unshipped @($header, '*REMOVED*Example.Old')
    & $scriptPath -ProjectDirectory $directory
    Assert-Baseline -Directory $directory -Shipped @($header)

    $directory = New-Baseline -Name 'empty'
    & $scriptPath -ProjectDirectory $directory
    Assert-Baseline -Directory $directory -Shipped @($header)

    $directory = New-Baseline -Name (Join-Path 'default-project' 'src/Abstractions') -Unshipped @($header, 'Example.New')
    $scriptsDirectory = Join-Path $testRoot 'default-project/eng/scripts'
    [void] [System.IO.Directory]::CreateDirectory($scriptsDirectory)
    $isolatedScript = Join-Path $scriptsDirectory 'mark-api-shipped.ps1'
    Copy-Item -LiteralPath $scriptPath -Destination $isolatedScript
    Push-Location $testRoot
    try {
        & $isolatedScript
    } finally {
        Pop-Location
    }
    Assert-Baseline -Directory $directory -Shipped @($header, 'Example.New')

    $pending = @($header, 'Example.New')
    $directory = New-Baseline -Name 'what-if' -Unshipped $pending
    & $scriptPath -ProjectDirectory $directory -WhatIf
    Assert-Baseline -Directory $directory -Shipped @($header) -Unshipped $pending

    $directory = New-Baseline -Name 'missing-file' -Shipped @($header, 'Example.Existing')
    Remove-Item -LiteralPath (Join-Path $directory 'PublicAPI.Unshipped.txt')
    Assert-PromotionFails -Directory $directory -ExpectedMessage 'PublicAPI.Unshipped.txt'
    if (Test-Path -LiteralPath (Join-Path $directory 'PublicAPI.Unshipped.txt')) {
        throw 'Promotion unexpectedly created the missing baseline.'
    }

    $directory = New-Baseline -Name 'invalid-unshipped-header' -Unshipped @('Example.New')
    Assert-PromotionFails -Directory $directory -ExpectedMessage "Expected '$header'"

    $directory = New-Baseline -Name 'invalid-shipped-header' -Shipped @('#nullable disable')
    Assert-PromotionFails -Directory $directory -ExpectedMessage "Expected '$header'"

    $directory = New-Baseline -Name 'empty-unshipped-file' -Unshipped @()
    Assert-PromotionFails -Directory $directory -ExpectedMessage "Expected '$header'"

    Write-Host 'Public API promotion tests passed.'
} finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
