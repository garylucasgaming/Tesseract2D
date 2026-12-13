#!/usr/bin/env pwsh

<#
.SYNOPSIS
Runs one test project with the shared `dotnet test` invocation used by build.ps1.

.DESCRIPTION
Shared invocation logic for `dotnet test` (debug tools plan, Tool 3): the flags
(TRX logger, results directory, minimal verbosity) live here so that
scripts\build.ps1 and the editor's Test Runner tool run the suite identically
and cannot drift apart. The script exits with dotnet test's exit code.

The TRX file name is derived from the project file name, which keeps the
existing per-project names (Engine.Tests.trx, Engine.Frontend.Tests.trx,
Editor.Backend.Tests.trx) identical to what build.ps1 produced before this
extraction.

.PARAMETER Configuration
Build configuration forwarded to `dotnet test -c`.

.PARAMETER Project
Test project path (csproj), relative to the repository root or absolute.
#>

param(
    [string]$Configuration = 'Debug',
    [Parameter(Mandatory = $true)][string]$Project
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot $Project
if(-not (Test-Path $projectPath))
{
    throw "Test project not found: $projectPath"
}

$testResultsDirectory = Join-Path (Join-Path $repoRoot 'artifacts') 'test-results'
New-Item -ItemType Directory -Path $testResultsDirectory -Force | Out-Null

$trxFileName = [System.IO.Path]::GetFileNameWithoutExtension($projectPath) + '.trx'

dotnet test $projectPath `
    -c $Configuration `
    --nologo `
    --results-directory $testResultsDirectory `
    --logger "trx;LogFileName=$trxFileName"
exit $LASTEXITCODE
