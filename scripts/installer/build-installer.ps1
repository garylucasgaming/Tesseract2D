# Builds the Tesseract2D Editor Windows installer (Inno Setup 6).
#
# Prereqs:
#   - Inno Setup 6 (winget install JRSoftware.InnoSetup)
#   - Editor publish output (framework-dependent), e.g.:
#       dotnet publish Engine.Frontend/Engine.Frontend.csproj -c Release -r win-x64 --no-self-contained -o artifacts/release/editor
#   - Bundled .NET 8 SDK exe (kept out of git), downloaded from
#       https://aka.ms/dotnet/8.0/dotnet-sdk-win-x64.exe
#
# Usage:  powershell -ExecutionPolicy Bypass -File scripts/installer/build-installer.ps1 [-Version 0.1.0-beta.1]

param(
  [string]$Version = "0.1.0-beta.1",
  [string]$EditorDir = "D:\GameDevelopment\Tesseract2D\artifacts\release\editor",
  [string]$SdkExe = "D:\Temp\opencode\release\sdks\dotnet-sdk-8-win-x64.exe",
  [string]$OutDir = "D:\GameDevelopment\Tesseract2D\artifacts\release\installer",
  [string]$GuideFile = "D:\GameDevelopment\Tesseract2D\TESTER-GUIDE.md"
)

$ErrorActionPreference = "Stop"

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $iscc)) { $iscc = "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) { $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) { throw "Inno Setup 6 not found (ISCC.exe). Install with: winget install JRSoftware.InnoSetup" }
if (-not (Test-Path $EditorDir)) { throw "Editor publish output not found: $EditorDir (run the dotnet publish command from this script's header)" }
if (-not (Test-Path $SdkExe)) { throw "Bundled SDK installer not found: $SdkExe (download from https://aka.ms/dotnet/8.0/dotnet-sdk-win-x64.exe)" }

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

& $iscc "/DEditorDir=$EditorDir" "/DSdkExe=$SdkExe" "/DOutDir=$OutDir" "/DAppVersion=$Version" "/DRepoRoot=$repoRoot" "/DGuideFile=$GuideFile" "$PSScriptRoot\Tesseract2D-Editor.iss"
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Host "Installer written to: $OutDir"
