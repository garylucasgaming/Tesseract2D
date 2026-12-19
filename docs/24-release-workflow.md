# 24 — Release Workflow

**Status:** `Working` — used to produce [v0.1.0-beta.1](https://github.com/garylucasgaming/Tesseract2D/releases/tag/v0.1.0-beta.1) (2026-12-14) and [v0.1.0-beta.2](https://github.com/garylucasgaming/Tesseract2D/releases/tag/v0.1.0-beta.2) (2026-12-18). Manual, agent-assisted process; no CI release automation exists (`scripts/build.ps1` + `.github/workflows/ci.yml` cover build/test only).

## 1. What a release ships

The testable artifact is the **editor** (`Engine.Frontend`, Photino host, `net8.0-windows`): testers create projects, author content/scripts, and package their own games with the in-editor Build flow ([09-build-and-content.md](09-build-and-content.md) §3). A release is a **Windows x64 installer** that bundles:

- the framework-dependent `dotnet publish` output of `Engine.Frontend` (editor + shipped `T2D.Cli/`, `wwwroot/`, builtin tools, node types);
- the official **.NET 8 SDK installer** (`/passive` visible progress), skipped automatically when an 8.x SDK is already installed (`scripts/installer/Tesseract2D-Editor.iss:57`, detection at `:89`);
- `TESTER-GUIDE.md` (repo root) copied next to the editor and attached to the release.

**Why the SDK:** the editor shells out to `dotnet build`/`dotnet publish` for gameplay-script compilation and game packaging, so testers need the SDK, not just a runtime. Framework-dependent is fine because that requirement exists regardless.

## 2. One-time prerequisites

| Tool | Purpose | Install |
|---|---|---|
| .NET 8 SDK | pinned by `global.json` (`8.0.428`, `rollForward: latestFeature`) | already required for development |
| Inno Setup 6 | compiles the installer | `winget install JRSoftware.InnoSetup` |
| GitHub CLI | tag + draft release | `winget install GitHub.cli`, then `gh auth login` |

Keep the bundled SDK exe **out of git** (~213 MB): download once to a local folder, e.g. `D:\Temp\opencode\release\sdks\dotnet-sdk-8-win-x64.exe`, from <https://aka.ms/dotnet/8.0/dotnet-sdk-win-x64.exe> (evergreen latest 8.0 link).

## 3. Step-by-step

### Step 1 — Verify

1. `./scripts/build.ps1` — all 9 maintained projects green, tests pass (`artifacts/test-results/*.trx`).
2. End-to-end smoke (A41-style), driven by the AI bridge so the editor stays scriptable ([22-agent-mcp-tools.md](22-agent-mcp-tools.md)): launch `Engine.Frontend` (Debug), `T2D.Cli doctor` → `project.create { parentDirectory, projectName }` (paths in the input schema; create outside the repo) → `build.jobs.start { kind: "package", target: "desktopgl" }` → `build.jobs.status` until `success: true` → run the produced `<Name>.Desktop.exe` from `<project>/Build/desktopgl/` outside the editor and confirm it survives ~10 s. The exact input keys for every verb come from `T2D.Cli manifest` (`inputSchema`), not this doc.

### Step 2 — Publish the editor

```powershell
dotnet publish Engine.Frontend/Engine.Frontend.csproj -c Release -r win-x64 --no-self-contained -o artifacts/release/editor
```

Then verify the output contains: `Engine.Frontend.exe`, `wwwroot/index.html`, `wwwroot/generated/theme.css`, `Tools/builtins/*`, `Graphs/NodeTypes/*.nodetype.yaml`, and `T2D.Cli/T2D.Cli.exe`. Two csproj entries make this publish work:

- `ErrorOnDuplicatePublishOutputFiles=false` (`Engine.Frontend/Engine.Frontend.csproj:13`) — `Engine.Content` is an Exe referenced as a library, so its `apphost.exe`/`runtimeconfig.json` appear under both RID and non-RID paths;
- `ShipT2DCliPublish` target (`Engine.Frontend/Engine.Frontend.csproj:66`) — mirrors the build-time `T2D.Cli` copy into `$(PublishDir)`, which the `AfterTargets="Build"` target alone misses under RID publishing.

### Step 3 — Build the installer

```powershell
powershell -ExecutionPolicy Bypass -File scripts/installer/build-installer.ps1 [-Version x.y.z-suffix]
```

Defaults: `EditorDir` = `artifacts\release\editor`, `SdkExe` = `D:\Temp\opencode\release\sdks\dotnet-sdk-8-win-x64.exe`, `OutDir` = `artifacts\release\installer`, `GuideFile` = `TESTER-GUIDE.md`. Output: `artifacts\release\installer\Tesseract2D-Editor-<version>-Setup.exe` (~338 MB with the SDK bundled).

### Step 4 — Validate the installer

Silent install to a scratch directory, then uninstall (validated on 2026-12-14):

```powershell
$p = Start-Process "<setup.exe>" -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LOG=D:\Temp\opencode\install-test.log','/DIR=D:\Temp\opencode\installtest' -PassThru -Wait
```

Check: exit code 0, `installtest\Engine.Frontend.exe` and `installtest\T2D.Cli\T2D.Cli.exe` exist, the log shows the SDK staged to `{tmp}` (skip path — on a machine **without** an 8.x SDK, verify the SDK step runs instead), the installed editor launches and answers `T2D.Cli doctor`. Clean up with `installtest\unins000.exe /VERYSILENT`.

### Step 5 — Publish to GitHub

```powershell
git add … && git commit …
git tag -a v<version> -m "…" && git push origin master v<version>
gh release create v<version> --draft --title "Tesseract2D Editor — <name>" --notes-file <notes.md> artifacts\release\installer\Tesseract2D-Editor-<version>-Setup.exe TESTER-GUIDE.md
```

`--draft` produces an `untagged-…` preview URL with assets uploaded; review, then click **Publish release** on the page (the tag attaches at publish time). The repo is **public**, so a published release is immediately visible.

## 4. Versioning & notes conventions

- Tags are semver pre-release: `v0.1.0-beta.1`, `v0.1.0-beta.2` (next: `v0.1.0-beta.3`); `AppVersion` in the installer matches the tag without the `v`.
- Release notes include: what the editor is, install steps (UAC + bundled SDK explained), honest status caveats (Windows/DesktopGL only; partial subsystems), known issues from [10-known-issues.md](10-known-issues.md) that testers should not report, and a feedback channel with expected report shape.
- Sample/demo projects are planned for the release **after** beta 1.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [22-agent-mcp-tools.md](22-agent-mcp-tools.md)
