# Enables Windows Error Reporting local crash dumps for the Tesseract2D
# editor processes. A native WebView2 fail-fast (0xC000041D / 0x80000003 in
# EmbeddedBrowserWebView.dll) terminates the process without reaching any
# managed handler; LocalDumps is what captures a full minidump of the dying
# process so the failing component and stack can be identified.
#
# Run once from an elevated PowerShell:
#   powershell -ExecutionPolicy Bypass -File scripts\enable-crash-dumps.ps1
#
# Dumps then appear in %LOCALAPPDATA%\CrashDumps\Engine.Frontend.exe.dmp.

$ErrorActionPreference = 'Stop'

$werRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
$dumpsDirectory = Join-Path $env:LOCALAPPDATA 'CrashDumps'

if (-not (Test-Path $werRoot)) {
    New-Item -Path $werRoot -Force | Out-Null
}

# Default dump settings apply to every crashing application.
Set-ItemProperty -Path $werRoot -Name 'DumpFolder' -Value $dumpsDirectory -Type ExpandString
Set-ItemProperty -Path $werRoot -Name 'DumpType' -Value 2 -Type DWord   # 2 = full minidump
Set-ItemProperty -Path $werRoot -Name 'DumpCount' -Value 10 -Type DWord

New-Item -Path (Join-Path $werRoot 'Engine.Frontend.exe') -Force | Out-Null
Set-ItemProperty -Path (Join-Path $werRoot 'Engine.Frontend.exe') -Name 'DumpFolder' -Value $dumpsDirectory -Type ExpandString
Set-ItemProperty -Path (Join-Path $werRoot 'Engine.Frontend.exe') -Name 'DumpType' -Value 2 -Type DWord
Set-ItemProperty -Path (Join-Path $werRoot 'Engine.Frontend.exe') -Name 'DumpCount' -Value 10 -Type DWord

New-Item -Path (Join-Path $werRoot 'msedgewebview2.exe') -Force | Out-Null
Set-ItemProperty -Path (Join-Path $werRoot 'msedgewebview2.exe') -Name 'DumpFolder' -Value $dumpsDirectory -Type ExpandString
Set-ItemProperty -Path (Join-Path $werRoot 'msedgewebview2.exe') -Name 'DumpType' -Value 2 -Type DWord
Set-ItemProperty -Path (Join-Path $werRoot 'msedgewebview2.exe') -Name 'DumpCount' -Value 10 -Type DWord

Write-Host "WER LocalDumps enabled for Engine.Frontend.exe and msedgewebview2.exe."
Write-Host "Dumps will be written to: $dumpsDirectory"
