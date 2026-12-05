# 09 — Build & Content

**Status:** `Partial` (core, editor, content builder, Desktop boot/CI, auto backend content build on project open in Photino host, Windows DesktopGL packaging); `Stub` (iOS/Android hosts, `Engine.Gameplay`); `Experimental` (Web, Multiplatform); `Unused/WIP` (`GISM`, `BuildContent.targets`).

## 1. Solutions & Projects

- **Solutions:** `Tesseract2D.sln` (14 projects; excludes `Engine.Multiplatform` and `GISM`); `Editor/Editor.sln` (`Engine.Editor`); `Engine.Web/Engine.Web.sln` (`Engine.Web`); `Engine.Multiplatform/Engine.Multiplatform.sln` (isolated KNI experiment). `SolutionGenerator` writes per-project `<Project>.sln` + `Source/<Name>.Gameplay` + `Source/<Name>.Desktop` (`Engine/Serialization/SolutionGenerator.cs:23-190`).
- **No FNA exists in this repo.** Web/Multiplatform use KNI/nkast `4.2.9001`; everything else uses MonoGame `3.8.x`. `GISM/` is abandoned—do not build or extend.

| Project | Target / Output | Dependencies & Role |
|---|---|---|
| `Engine.Core` | `net8.0` library | MonoGame.Framework.DesktopGL `3.8.4.1`, Aether.Physics2D `2.2.0`, NLua, Tommy, YamlDotNet (`Engine/Engine.Core.csproj:3-17`). |
| `Engine.Editor` | `net8.0-windows` WinExe | MonoGame.Forms.DX `3.2.1`, references `Engine.Content` + `Engine.Core` (`Editor/Engine.Editor.csproj:3-27`). |
| `Engine.Content` | `net8.0` Exe | MonoGame.Framework.Content.Pipeline `3.8.5-preview.*`, references `Engine.Core` (`Engine.Content/Engine.Content.csproj:2-27`). |
| `Engine.Desktop.Host` | `net8.0` library | Reusable DesktopGL shell (`DesktopGame`, `MonoGameFrameRenderer`, `DesktopLogFile`, `Engine.Desktop.Host/DesktopGame.cs:46-162`). |
| `Engine.Desktop` | `net8.0` WinExe | Sample CLI wrapper over `Engine.Desktop.Host` (`Engine.Desktop/Program.cs:1-10`). |
| `Engine.Frontend` | `net8.0-windows` Exe | DesktopGL + Photino.NET `4.0.16`; references `Editor.Backend` only (no `Engine.Core`/`Engine.Content`/`Editor`, `Engine.Frontend.csproj:17-19`). Ships prebuilt `wwwroot/index.html`. |
| `Editor.Backend` | `net8.0` library | References `Engine.Core` + `Engine.Content` (`Editor.Backend/Editor.Backend.csproj:10-13`). |
| `Engine.Tests` / `Editor.Backend.Tests` / `Engine.Frontend.Tests` | `net8.0` / `net8.0-windows` xUnit | Headless test suites run by CI. |
| `Engine.Web` / `Engine.Ios` / `Engine.Android` / `Engine.Gameplay` | `net8.0` / `net9.0-*` | Web has no `Engine.Core` ref; iOS/Android require .NET 9 mobile workloads; `Engine.Gameplay` is a placeholder. |

## 2. Build Commands & CI

- Root `global.json` pins `.NET 8.0.428` (`rollForward: latestFeature`). `dotnet build Tesseract2D.sln` fails on Windows without .NET 9 mobile workloads—build maintained projects via `./scripts/build.ps1` (9 projects + 3 test suites, TRX output in `artifacts/test-results`; `.github/workflows/ci.yml:7-29`).

```powershell
./scripts/build.ps1
dotnet run --project Engine.Frontend/Engine.Frontend.csproj
dotnet run --project Editor/Engine.Editor.csproj
```

## 3. Content Pipeline & Packaging

- **`DynamicBuilder` (`Engine.Content/Builder/DynamicBuilder.cs:29-56`):** Includes `*`, `""`, `*.spritefont`, and `IncludeCopy` for `*.yml`, `*.cs`, `*.scene`, `*.prefab`, `*.data` (`*.database` is omitted; `*.lua` commented out).
- **Invocation & Paths:** Both WinForms (`Editor/Form1.cs:388-420`) and Photino (`EditorContentBuildService.cs:50-127`, triggered on project open via `EditorBackendHost.cs:223-298`) set `WorkingDirectory` = `SourceDirectory` = `<project>/Content/Assets`, `OutputDirectory` = `<project>/Content/Bin`, `Platform` = `DesktopGL`, while runtime `Content.RootDirectory` is `<project>/Content/Bin/Content` and `AssetManager.GetAbsolutePhysicalPath` expects `<BinPath>/Content/Assets/<type>/<key>.xnb` (`Engine/Utilities/AssetManager.cs:105-121`).
- **Dev-Branch Hot Content Pipeline (`Experimental`):** Author's out-of-tree MonoGame dev branch auto-registers new project files in `.mgcb` and hot-reloads assets without project rebuilds. `Engine/Utilities/MockGame.cs` exists solely to satisfy that loader's `Game` parameter—do not delete or wire it.
- **Editor Packaging (`Build` tool):** `build.run { target: "desktopgl" }` runs `EditorContentBuildService`, recreates `<project>/Build/desktopgl`, and executes `dotnet publish <project>/Source/<Name>.Desktop/<Name>.Desktop.csproj -c Release -o <project>/Build/desktopgl` (`Editor.Backend/Builds/ProjectBuildService.cs`). Content build errors log without aborting publish.
- **Dead Config:** `Engine.Content/BuildContent.targets` (`___SafeGameName___` placeholders) is unimported; checked-in mobile/multiplatform `.mgcb` files are empty.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [01-architecture.md](01-architecture.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [05-runtime.md](05-runtime.md) · [06-authoring-guide.md](06-authoring-guide.md) · [10-known-issues.md](10-known-issues.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)