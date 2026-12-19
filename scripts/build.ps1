#!/usr/bin/env pwsh

<#
.SYNOPSIS
Builds the DesktopGL Alpha targets and runs the engine test suite.

.DESCRIPTION
Builds only the maintained Windows/DesktopGL projects. Mobile targets, Web,
Multiplatform, GISM, and the whole solution are deliberately excluded because
they need out-of-scope workloads or are isolated experiments.
#>

param(
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$testResultsDirectory = Join-Path (Join-Path $repoRoot 'artifacts') 'test-results'
New-Item -ItemType Directory -Path $testResultsDirectory -Force | Out-Null

$projects = @(
    'tools/render/BakeKit/BakeKit.csproj',
    'Engine/Engine.Core.csproj',
    'Engine.Content/Engine.Content.csproj',
    'Editor.Backend/Editor.Backend.csproj',
    'Editor.Backend.Tests/Editor.Backend.Tests.csproj',
    'Engine.Desktop.Host/Engine.Desktop.Host.csproj',
    'Engine.Desktop/Engine.Desktop.csproj',
    'Templates/Platformer/Source/Platformer.Gameplay/Platformer.Gameplay.csproj',
    'Templates/TopDownRpg/Source/TopDownRpg.Gameplay/TopDownRpg.Gameplay.csproj',
    'Templates/IsoTactics/Source/IsoTactics.Gameplay/IsoTactics.Gameplay.csproj',
    'Templates/Doomlike/Source/Doomlike.Gameplay/Doomlike.Gameplay.csproj',
    'Templates/CardRoguelite/Source/CardRoguelite.Gameplay/CardRoguelite.Gameplay.csproj',
    'Templates/Rts/Source/Rts.Gameplay/Rts.Gameplay.csproj',
    'Templates/Survival/Source/Survival.Gameplay/Survival.Gameplay.csproj',
    'Engine.Frontend/Engine.Frontend.csproj',
    'Engine.Frontend.Tests/Engine.Frontend.Tests.csproj'
)

foreach($project in $projects)
{
    $projectPath = Join-Path $repoRoot $project
    Write-Host "==> Building $project ($Configuration)"
    dotnet build $projectPath -c $Configuration --nologo
    if($LASTEXITCODE -ne 0)
    {
        throw "Build failed for $project with exit code $LASTEXITCODE."
    }
}

# The shared test invocation lives in run-tests.ps1 (debug tools plan,
# Tool 3) so this script and the editor's Test Runner tool cannot drift apart.
$testScript = Join-Path $PSScriptRoot 'run-tests.ps1'

Write-Host '==> Running Engine.Tests'
& $testScript -Configuration $Configuration -Project 'Engine.Tests/Engine.Tests.csproj'
if($LASTEXITCODE -ne 0)
{
    throw "Tests failed with exit code $LASTEXITCODE."
}

Write-Host '==> Running Engine.Frontend.Tests'
& $testScript -Configuration $Configuration -Project 'Engine.Frontend.Tests/Engine.Frontend.Tests.csproj'
if($LASTEXITCODE -ne 0)
{
    throw "Frontend tests failed with exit code $LASTEXITCODE."
}

Write-Host '==> Running Editor.Backend.Tests'
& $testScript -Configuration $Configuration -Project 'Editor.Backend.Tests/Editor.Backend.Tests.csproj'
if($LASTEXITCODE -ne 0)
{
    throw "Backend tests failed with exit code $LASTEXITCODE."
}

Write-Host "Build and test complete. TRX results: $testResultsDirectory"
