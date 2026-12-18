<#
.SYNOPSIS
Selects which CLI runtimes a CI build publishes.

.DESCRIPTION
Pull requests whose changes cannot affect runtime-specific publishing publish only the agent's host runtime
as a smoke test. Every other build, and any pull request whose changes cannot be classified, publishes all
runtimes. The selection is written to an Azure Pipelines variable as a complete AllRuntimesPublishRids
MSBuild switch for PublishAllRids, where an empty property value means all runtimes. The switch itself is
never empty, so the pipeline macro always expands.

.PARAMETER VariableName
The Azure Pipelines variable that receives the MSBuild switch.

.PARAMETER BuildReason
The Azure Pipelines build reason. Defaults to the BUILD_REASON environment variable.
#>
[CmdletBinding()]
param(
    [string] $VariableName = 'publish_rids_arg',
    [string] $BuildReason = $env:BUILD_REASON
)

$ErrorActionPreference = 'Stop'

# Changes to these paths can affect runtime-specific publish output or the published layout.
$fullPublishPatterns = @(
    '^eng/(build|ci|res)/'
    '^(Directory\.(Build|Packages|Solution)\.(props|targets)|global\.json|NuGet\.Config|install\.(ps1|sh)|Azure\.Functions\.Cli\.slnx)$'
    '^eng/scripts/select-pr-publish-runtimes\.ps1$'
    '^src/Directory\.'
    '^src/(Func|Abstractions)/(?!.*\.(cs|md)$)'
)

function Set-PublishRids([string] $Rids, [string] $Reason) {
    Write-Host $Reason
    Write-Host "##vso[task.setvariable variable=$VariableName]-p:AllRuntimesPublishRids=$Rids"
}

# Falling back to every runtime is a successful selection, so clear any failed git exit code.
function Exit-AllRids([string] $Reason, [switch] $Warn) {
    if ($Warn) {
        Write-Host "##vso[task.logissue type=warning]$Reason Publishing all runtimes."
    }

    Set-PublishRids -Rids '' -Reason "Publishing all runtimes: $Reason"
    exit 0
}

if ($BuildReason -ne 'PullRequest') {
    Exit-AllRids "build reason is '$BuildReason'."
}

# Pull request builds check out GitHub's merge commit; its first parent is the target branch.
$commits = @((git rev-list --parents -n 1 HEAD) -split ' ' | Where-Object { $_ })
if ($LASTEXITCODE -ne 0 -or $commits.Count -ne 3) {
    Exit-AllRids 'HEAD is not a pull request merge commit with both parents available.' -Warn
}

# NUL-separated output keeps paths unquoted so the patterns see them verbatim.
$diff = (git diff --name-only --no-renames -z $commits[1] $commits[0]) -join "`n"
if ($LASTEXITCODE -ne 0) {
    Exit-AllRids 'Could not list the pull request changes.' -Warn
}

$changedFiles = @($diff -split "`0" | Where-Object { $_ })
Write-Host "Pull request changes $($changedFiles.Count) file(s)."
$publishAffectingFiles = @($changedFiles | Where-Object {
    $file = $_
    $fullPublishPatterns | Where-Object { $file -match $_ } | Select-Object -First 1
})

if ($publishAffectingFiles.Count -gt 0) {
    Write-Host 'Changes that can affect runtime-specific publishing:'
    $publishAffectingFiles | ForEach-Object { Write-Host "  $_" }
    Exit-AllRids 'the pull request changes runtime or packaging inputs.'
}

$os = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
$arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$hostRid = "$os-$arch"
Set-PublishRids -Rids $hostRid -Reason "Publishing only the host runtime '$hostRid': no runtime or packaging inputs changed."
exit 0
