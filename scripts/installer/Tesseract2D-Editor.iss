; Tesseract2D Editor — Windows installer (Inno Setup 6)
;
; Ships the framework-dependent editor publish output and bundles the official
; .NET 8 SDK installer. The SDK step is skipped when an 8.x SDK is already
; installed; otherwise the official installer runs with /passive so the tester
; sees a visible progress window while .NET installs.
;
; All artifact paths are supplied by scripts/build-installer.ps1 via /D defines:
;   EditorDir   — dotnet publish output of Engine.Frontend (framework-dependent)
;   SdkExe      — bundled dotnet-sdk-8-win-x64.exe (kept OUT of git: ~200 MB)
;   OutDir      — where the compiled setup exe is written
;   AppVersion  — release version string, e.g. 0.1.0-beta.1
;   RepoRoot    — repo root, for the setup icon

#ifndef AppVersion
#define AppVersion "0.1.0-beta.1"
#endif

[Setup]
AppId={{D4A7C2E9-3F18-4B6A-9C0D-5E1F2A3B4C5D}
AppName=Tesseract2D Editor
AppVersion={#AppVersion}
AppVerName=Tesseract2D Editor {#AppVersion}
AppPublisher=garylucasgaming
DefaultDirName={autopf}\Tesseract2D
DisableProgramGroupPage=yes
OutputDir={#OutDir}
OutputBaseFilename=Tesseract2D-Editor-{#AppVersion}-Setup
SetupIconFile={#RepoRoot}\Engine.Desktop\Icon.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\Engine.Frontend.exe

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nIt also installs the .NET 8 SDK (skipped if already present) — the editor needs it to compile gameplay scripts and package games.%n%nAn admin prompt (UAC) is expected during setup.

[Files]
Source: "{#EditorDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "{#GuideFile}"; DestDir: "{app}"; DestName: "TESTER-GUIDE.md"; Flags: ignoreversion
; ~213 MB, already self-compressed by Microsoft — store, don't recompress.
Source: "{#SdkExe}"; DestDir: "{tmp}"; Flags: deleteafterinstall nocompression

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"

[Icons]
Name: "{autoprograms}\Tesseract2D\Tesseract2D Editor"; Filename: "{app}\Engine.Frontend.exe"
Name: "{autodesktop}\Tesseract2D Editor"; Filename: "{app}\Engine.Frontend.exe"; Tasks: desktopicon

[Run]
; Visible progress: /passive shows the SDK installer's progress UI without
; requiring interaction (setup itself is already elevated via UAC).
Filename: "{tmp}\dotnet-sdk-8-win-x64.exe"; Parameters: "/install /passive /norestart"; Check: SdkNeeded; Flags: waituntilterminated
Filename: "{app}\Engine.Frontend.exe"; Description: "Launch Tesseract2D Editor"; Flags: postinstall nowait skipifsilent

[Code]
// True when at least one installed .NET SDK is 8.x. Detects machine-wide and
// user-local installs by reading `dotnet --list-sdks` output; an absent or
// failing dotnet simply reports "not installed" so the SDK step runs.
function IsNet8SdkInstalled: Boolean;
var
  TempFile: String;
  Lines: TArrayOfString;
  I: Integer;
  ResultCode: Integer;
begin
  Result := False;
  if not Exec(
    ExpandConstant('{sys}\cmd.exe'),
    '/C dotnet --list-sdks > "' + ExpandConstant('{tmp}') + '\t2d-sdks.txt" 2>nul',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Exit;
  TempFile := ExpandConstant('{tmp}') + '\t2d-sdks.txt';
  if not LoadStringsFromFile(TempFile, Lines) then
    Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
    // Lines look like "8.0.428 [C:\Program Files\dotnet\sdk]"
    if Copy(Lines[I], 1, 1) = '8' then
    begin
      Result := True;
      Exit;
    end;
end;

function SdkNeeded: Boolean;
begin
  Result := not IsNet8SdkInstalled;
end;
