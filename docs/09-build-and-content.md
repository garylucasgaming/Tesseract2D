# 09 — Build & Content

This is a reference for the repository's solutions, target frameworks, build prerequisites, commands, and the MonoGame content pipeline as actually configured. It deliberately separates the working MonoGame/editor path from template hosts and isolated KNI experiments; see [00-status-and-scope.md](00-status-and-scope.md) for the status matrix and [01-architecture.md](01-architecture.md) for the dependency picture.

**Status:** Partial (editor, core, content builder, Desktop boot/CI, automatic backend content build on project open in the Photino host) · Stub (iOS/Android hosts and `Engine.Gameplay`) · Experimental (Web, Multiplatform) · Unused/WIP (GISM, `BuildContent.targets`)

## 1. Solutions

| Solution | Contents | Status / evidence |
|---|---|---|
| `Tesseract2D.sln` | 14 projects: `Engine.Editor`, `Engine.Core`, `Engine.Content`, `Engine.Desktop`, `Engine.Desktop.Host`, `Engine.Web`, `Engine.Ios`, `Engine.Android`, `Engine.Gameplay`, `Engine.Tests`, `Engine.Frontend`, `Engine.Frontend.Tests`, `Editor.Backend`, `Editor.Backend.Tests` | Main solution (`Tesseract2D.sln:6-33`). `Engine.Multiplatform` and `GISM` are **not** in it. |
| `Editor/Editor.sln` | Single `Engine.Editor` project | Points at `Engine.Editor.csproj` with the same project GUID as the main solution (`Editor/Editor.sln:6`; `Tesseract2D.sln:6`). |
| `Engine.Web/Engine.Web.sln` | Single `Engine.Web` project | Project GUID now matches the main solution's `{5C8FC5D5-...}` (`Engine.Web/Engine.Web.sln:6`; `Tesseract2D.sln:14`); the stray `d17.14` token was removed from `VisualStudioVersion` (`:4`). |
| `Engine.Multiplatform/Engine.Multiplatform.sln` | Shared game project plus Android/Oculus/WinForms/SDL2/Blazor platform projects | Separate KNI/nkast experiment, not consumed by the main stack (`Engine.Multiplatform/Engine.Multiplatform.sln:6-18`). |

The generated per-game solutions are a different path: `SolutionGenerator` writes `<Project>.sln` with `Engine.Core`, `Engine.Content`, the generated gameplay project, `Engine.Desktop.Host` plus the project-owned `<Name>.Desktop` host when Desktop is selected, and the other selected platform projects (`Engine/Serialization/SolutionGenerator.cs:23-120`).

## 2. Projects and frameworks

| Project | Framework / output | Key dependencies | Notes / evidence |
|---|---|---|---|
| `Engine.Core` | `net8.0`, class library | MonoGame.Framework.DesktopGL `3.8.4.1`, MonoGame.Content.Builder.Task `3.8.4.1`, Aether.Physics2D.MG + Diagnostics.MG `2.2.0`, NLua `1.7.9`, Tommy `3.1.2`, YamlDotNet `18.1.0` | `Engine/Engine.Core.csproj:3-17`. Despite the "standalone engine" goal, core is coupled to **DesktopGL**. |
| `Engine.Editor` | `net8.0-windows`, `WinExe`, WinForms | MonoGame.Forms.DX `3.2.1`, NLua, Tommy, YamlDotNet | References `Engine.Content` and `Engine.Core` (`Editor/Engine.Editor.csproj:3-27`). Windows-only. |
| `Engine.Content` | `net8.0`, `Exe` (`AppendTargetFrameworkToOutputPath=false`) | MonoGame.Framework.Content.Pipeline `3.8.5-preview.*` plus native/tool packages; references `Engine.Core` | `Engine.Content/Engine.Content.csproj:2-27`. This is the content builder. |
| `Engine.Desktop.Host` | `net8.0`, class library | MonoGame.Framework.DesktopGL `3.8.*`; references `Engine.Core` | Reusable game shell: `DesktopGame` resolves the project (`Engine/Runtime/DesktopLaunchOptions.cs:48-130`), mounts `<content>/Bin/Content`, force-loads the gameplay assembly, and loads manifest scenes (`Engine.Desktop.Host/DesktopGame.cs:46-162`). Owns `MonoGameFrameRenderer` and the `<project>/Temp/desktop.log` file sink. |
| `Engine.Desktop` | `net8.0`, `WinExe` | MonoGame.Framework.DesktopGL `3.8.*` | Sample/CLI host: `Program.cs` parses launch options, sets `ExitOnEscape`, and runs `DesktopGame` (`Engine.Desktop/Program.cs:1-10`). References `Engine.Desktop.Host` and `Engine.Core`; no gameplay reference, no content build target. Generated projects do **not** use this exe; they own `Source/<Name>.Desktop` instead (`Engine/Serialization/SolutionGenerator.cs:126-190`). |
| `Engine.Frontend` | `net8.0-windows`, `Exe` | MonoGame.Framework.DesktopGL `3.8.*`, Photino.NET `4.0.16` | **No direct `Engine.Core`, `Engine.Content`, or WinForms `Editor` reference; engine-side state goes through `Editor.Backend`, which references `Engine.Core` and `Engine.Content`** (`Engine.Frontend/Engine.Frontend.csproj:17-19`, `Editor.Backend/Editor.Backend.csproj:10-13`). Ships a checked-in self-contained webview bundle (`Engine.Frontend/wwwroot/index.html`) and an isolated Windows-only shell/viewport host (`Engine.Frontend/README.md:1-10`). |
| `Engine.Frontend.Tests` | `net8.0-windows`, xUnit | References `Engine.Frontend` | 235 test cases covering the typed bridge, backend host/session lifetime, tool windows, theme/slot contracts, and resize CSS (`Engine.Frontend.Tests/EditorBackendHostTests.cs:40-101`, `Engine.Frontend.Tests/EditorSessionLifetimeTests.cs`, `Engine.Frontend.Tests/ToolWindowManagerTests.cs:127-154`, `Engine.Frontend.Tests/ResizeCssTests.cs:10-72`; `.superpowers/sdd/2026-11-29-live-viewport-and-content-build/progress.md:160-164`). |
| `Engine.Web` | `net8.0`, Blazor WebAssembly | nkast/KNI `4.2.9001` packages, `nkast.Kni.Platform.Blazor.GL` `4.2.9001.2` | **No `Engine.Core` reference** (`Engine.Web/Engine.Web.csproj:1-51`). |
| `Engine.Ios` | `net9.0-ios`, `Exe` | MonoGame.Framework.iOS `3.8.*` | References `Engine.Gameplay` + `Engine.Core`; codesign key configured (`Engine.Ios/Engine.Ios.csproj:3-15`). |
| `Engine.Android` | `net9.0-android`, `Exe` | MonoGame.Framework.Android `3.8.*` | References `Engine.Gameplay` + `Engine.Core` (`Engine.Android/Engine.Android.csproj:3-17`). |
| `Engine.Gameplay` | `net8.0`, class library | References `Engine.Core` only | Placeholder: only `testSystem.cs`, an empty `GameSystem` subclass (`Engine.Gameplay/Engine.Gameplay.csproj:3-10`; `Engine.Gameplay/testSystem.cs:10-22`). |
| `Engine.Multiplatform.Game` | `net8.0`, library, `AssemblyName=QueryTestGame` | nkast/KNI `4.2.9001` | No `Engine.Core` reference; source is a single template game file (`Engine.Multiplatform/Engine.Multiplatform.Game/Engine.Multiplatform.Game.csproj:3-28`). |

**There is no FNA anywhere in this repository.** The Web and Multiplatform trees use KNI/nkast (`Engine.Web.csproj:32-43`, `Engine.Multiplatform.Game.csproj:15-25`); the rest uses MonoGame 3.8.x. This matches the summary in `README.md:57` and `docs/00-status-and-scope.md:55`.

`GISM/` is an abandoned custom-markup experiment with its own `GISM.csproj` and parser/serializer sources (`GISM/GISM.csproj`, `GISM/Core/Parser/GISMParser.cs`); it is absent from the main solution project list (`Tesseract2D.sln:6-23`). Do not build or extend it.

## 3. Prerequisites and commands

Verified requirements from the project files and repository guidance:

- **.NET 8 SDK** for `Engine.Core`, `Engine.Content`, `Engine.Editor`, `Engine.Desktop`, `Engine.Frontend`, `Engine.Frontend.Tests`, `Engine.Web`, `Engine.Gameplay`, and Multiplatform's shared game.
- **.NET 9 SDK plus iOS/Android workloads** for `Engine.Ios` / `Engine.Android`; their nested `global.json:1-7` files pin `9.0.100` with `rollForward: latestFeature`. Run mobile builds from those directories so the nested pin applies (for example, `cd Engine.Ios; dotnet build Engine.Ios.csproj`).
- **Windows SDK / WinForms** for the editor (`net8.0-windows`, `UseWindowsForms=true` at `Editor/Engine.Editor.csproj:5-8`).
- **CI and build script:** `scripts/build.ps1:23-79` builds nine maintained projects and runs `Engine.Tests`, `Engine.Frontend.Tests`, and `Editor.Backend.Tests` with TRX loggers into `artifacts/test-results` (`:20-21`). `.github/workflows/ci.yml:7-29` runs that script on `windows-latest`, installs the SDK pinned by the root `global.json` (`:14-17`), and uploads the TRX files (`:23-29`). Mobile, Web, Multiplatform, and GISM are excluded by the script's explicit project list. WebView2 is required at runtime for the Photino shell; Node/npm is not needed because the webview bundle is checked in.
- **SDK pin:** the repo-root `global.json:1-7` pins `8.0.428` with `rollForward: latestFeature`, so `dotnet --version` there resolves to 8.x; `.NET 9 SDK` is intentionally not installed in the verification environment, so the nested mobile pins report "compatible SDK not found" locally. Verify changes by running `./scripts/build.ps1` and, where relevant, launching the editor and checking its log (`AGENTS.md`).

```powershell
# Maintained DesktopGL targets plus tests, with TRX output (PowerShell)
./scripts/build.ps1

# Editor (the most complete host)
dotnet run --project Editor/Engine.Editor.csproj

# Individual projects rather than the whole solution on Windows
dotnet build Engine/Engine.Core.csproj -c Debug
dotnet build Engine.Content/Engine.Content.csproj -c Debug
dotnet build Editor/Engine.Editor.csproj -c Debug
dotnet build Engine.Desktop.Host/Engine.Desktop.Host.csproj -c Debug
dotnet build Engine.Desktop/Engine.Desktop.csproj -c Debug

# Experimental frontend foundation (no npm needed to run)
dotnet build Engine.Frontend/Engine.Frontend.csproj -c Debug
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug
dotnet run --project Engine.Frontend/Engine.Frontend.csproj

# Web host experiment (KNI/Blazor)
dotnet run --project Engine.Web/Engine.Web.csproj

# Isolated KNI multiplatform experiment
dotnet build Engine.Multiplatform/Engine.Multiplatform.sln -c Debug
```

These commands follow the project/solution layout above; `./scripts/build.ps1` now scripts and CI-verifies nine maintained projects and three test suites. `dotnet build Tesseract2D.sln -c Debug` is still expected to fail on Windows without the .NET 9 mobile workloads and is deliberately excluded from both script and workflow.

## 4. Content pipeline

### 4.1 Static builder

`Engine.Content/Builder/Builder.cs` defines default parameters as a top-level statement — `Mode = Builder`, `WorkingDirectory = $"{AppContext.BaseDirectory}../../../"`, `SourceDirectory = "Engine.Content/Assets"`, `Platform = TargetPlatform.DesktopGL` — and forwards any CLI arguments to `builder.Run(args)` instead (`Engine.Content/Builder/Builder.cs:14-33`). Its `GetContentCollection()` is documentation-only scaffolding with commented examples (`Engine.Content/Builder/Builder.cs:38-50`).

### 4.2 Dynamic builder used by the editor

`DynamicBuilder` is what the editor actually runs. It keeps an unused `_targetAssetFolder` field initialized by `Initialize(string)` and a second, unused default-parameter block with the same hardcoded paths (`Engine.Content/Builder/DynamicBuilder.cs:13-27`). Its collection includes a broad `WildcardRule("*")`, a duplicate `WildcardRule("")`, and `*.spritefont`, then copy-includes only these extensions (`Engine.Content/Builder/DynamicBuilder.cs:29-56`):

```csharp
content.IncludeCopy<WildcardRule>("*.yml");
content.IncludeCopy<WildcardRule>("*.cs");
content.IncludeCopy<WildcardRule>("*.scene");
content.IncludeCopy<WildcardRule>("*.prefab");
content.IncludeCopy<WildcardRule>("*.data");
```
— `Engine.Content/Builder/DynamicBuilder.cs:43-54`

`*.database` is **not** in that list, and `*.lua` is explicitly commented out (`Engine.Content/Builder/DynamicBuilder.cs:48`). `EngineContentLogger` bridges pipeline `LogLevel` values to `Engine.Core.Utilities.Log` (`Engine.Content/Builder/EngineContentLogger.cs:11-25`).

### 4.3 Editor invocation and path flow

On scene load the editor calls `RunContentBuilder()` at `Editor/Form1.cs:357`; the method constructs a `DynamicBuilder`, attaches `EngineContentLogger`, and sets `WorkingDirectory` and `SourceDirectory` to `EditorContextManager.AssetsPath`, `OutputDirectory` to `Path.Combine(EditorContextManager.ContentPath, "Bin")`, and platform `DesktopGL` (`Editor/Form1.cs:388-420`). The editor-side `EditorContextManager` forwards these to `EngineContext.Current`, where `ContentPath = <root>/Content`, `BinPath = <root>/Content/Bin`, and `AssetsPath = <root>/Content/Assets` (`Editor/Services/EditorContextManager.cs:10-27`; `Engine/Runtime/EngineContext.cs:65-76`). The editor then points the MonoGame content manager at `Path.Combine(BinPath, "Content")` (`Editor/Form1.cs:335-336`), while `AssetManager.GetAbsolutePhysicalPath` builds `<BinPath>/Content/Assets/<subfolder>/<key>.xnb` (`Engine/Utilities/AssetManager.cs:105-121`).

```mermaid
flowchart TD
    A["&lt;project&gt;/Content/Assets<br/>(.yml, .cs, .scene, .prefab, .data, images, fonts)"] --> B["DynamicBuilder.GetContentCollection()<br/>include * + *.spritefont; IncludeCopy listed extensions"]
    B --> C["ContentBuilder.Run(params)<br/>SourceDirectory = AssetsPath<br/>Platform = DesktopGL"]
    C --> D["MGCB output: &lt;project&gt;/Content/Bin"]
    D --> E["Editor Content.RootDirectory = &lt;project&gt;/Content/Bin/Content"]
    E --> F["ContentManager.Load / AssetManager<br/>expects .../Content/Assets/&lt;type&gt;/&lt;key&gt;.xnb"]
```

#### 4.3.1 Photino host invocation (`Working` for the automatic trigger; A12 still open)

The new host does not share WinForms' `EditorContextManager` bridge. `EditorContentBuildService.BuildArguments` derives `WorkingDirectory` and `SourceDirectory` from `ProjectLayout.GetAssetsPath`, `OutputDirectory` from `<content path>/Bin`, and platform `DesktopGL`/mode `Builder` from the project manifest (`Editor.Backend/Content/EditorContentBuildService.cs:50-61`); `BuildAsync` coalesces in-flight builds by canonicalized root and runs `DynamicBuilder` with `EngineContentLogger` off the calling thread (`:63-92`, `:94-127`). Failures are logged as `[Content Build Error]` and never thrown to the caller (`:115-127`). `EditorBackendHost` constructs the service by default (`Engine.Frontend/Host/EditorBackendHost.cs:51-63`), calls it only after `SceneSession.OpenProject(project)` succeeds on `ProjectOpened`/`ProjectCreated` (`:162-220`), and gives each canonical root one in-flight request slot with a continuation that releases it on completion or fault (`:222-269`). No `.mgcb`, `BuildContent.targets`, `MockGame`, React command, or manifest-schema change was added (`Editor.Backend.Tests/ContentBuildServiceTests.cs:22`, `:35`; `Editor.Backend/Editor.Backend.csproj:10-13`).

The live viewport consumes the same layout: its frame carries `<content path>/Bin/Content` as `ContentRoot` (`Editor.Backend/Scenes/EditorSceneSession.cs:617-623`), which `FrontendGame` assigns to `Content.RootDirectory` (`Engine.Frontend/Viewport/FrontendGame.cs:154-155`).

**Status:** `Working` for the host-side trigger and argument derivation, verified by backend unit tests for arguments, failure isolation, and in-flight reuse (`Editor.Backend.Tests/ContentBuildServiceTests.cs:22-113`); `Partial` for end-to-end content validation. No real content-pipeline smoke on the author's saved projects was performed, so Alpha A12 remains open (see [14-alpha-todo.md](14-alpha-todo.md)).

`BuildContent.targets` is **not imported anywhere** (repository-wide search found no reference), and it still contains unreplaced template tokens `___SafeGameName___` in its content path, command path, and project reference (`Engine.Content/BuildContent.targets:1-10`). `Engine.Desktop.csproj` defines its own `BuildContent` target that writes `ContentOutPut` but passes `$(ContentOutput)` into `-o` (spelling mismatch), and uses `-s Assets` even though there is no `Assets` folder in that project (`Engine.Desktop/Engine.Desktop.csproj:33-40`). All checked-in MGCB manifests are effectively empty: iOS (`Engine.Ios/Content/Content.mgcb:13`), Android (`Engine.Android/Content/Content.mgcb:14`), and Multiplatform (`Engine.Multiplatform/Engine.MultiplatformContent/Engine.MultiplatformContent.mgcb:14`).

### 4.4 Experimental dev-branch hot content pipeline (author's actual setup)

**Status:** `Experimental` — depends on an out-of-tree MonoGame dev branch; not reproducible from the checked-in package references.

The MonoGame content pipeline described in §4.1–§4.3 is what the repository contains, but it is **not the whole story** for the author's workflow. According to the project author, the specific experimental MonoGame dev branch and pipeline setup in use provides two behaviours beyond stock MGCB:

1. **Automatic MGCB registration.** Whenever a file is added to the game's project folder, the content builder automatically adds it to the `.mgcb` list and creates its appropriate build file. Manual bookkeeping of new assets is therefore not part of the intended workflow.
2. **Hot asset reload without a rebuild.** Assets are reloaded in place when testing inside the editor, so running a game does not require rebuilding the project. The content builder requires a `Game` instance reference even though that instance's state and folder are unrelated to the assets it reloads — `Engine/Utilities/MockGame.cs` exists only to satisfy that requirement and performs no work of its own; the editor's live MonoGame.Forms instance was tried first but was not accepted as a substitute (see [05-runtime.md](05-runtime.md)).

```mermaid
flowchart LR
    A["File added to project folder"] --> B["Dev-branch content builder<br/>auto-adds to .mgcb + creates build file"]
    B --> C["Hot loader reloads assets"]
    C --> D["MockGame supplies the<br/>Game instance to inspect"]
    D --> E["Editor play test<br/>no project rebuild"]
```

Consequences for reading this repository:

- The explicit `IncludeCopy` wildcards in `DynamicBuilder` (§4.2) are the **checked-in** copy configuration; the dev branch's auto-registration is not visible in source and may supersede parts of it. Do not assume the wildcard list is the only thing governing which assets get built.
- The gotchas about stale `BuildContent.targets` tokens, the `ContentOutPut` typo, and empty `.mgcb` manifests describe the **checked-in** configuration. They may be irrelevant to the author's dev-branch setup, which does not appear in any project file here.
- The dev branch was adopted roughly five months before this documentation was written and may since have been fixed upstream. Verify against the actual MonoGame build in use before relying on any of this.
- There are **no in-repo call sites for `MockGame`** because its consumer is the external hot loader. It is not dead code — see [10-known-issues.md](10-known-issues.md).

## Gotchas / Known Limitations

- `Engine.Core` references `MonoGame.Framework.DesktopGL` directly (`Engine/Engine.Core.csproj:13`), undercutting the "engine knows nothing about a platform host" goal described in [01-architecture.md](01-architecture.md).
- A repository-wide search finds no FNA package or code; do not describe Web/Multiplatform as FNA builds. They are KNI/nkast `4.2.9001` (`Engine.Web.csproj:32-43`; `Engine.Multiplatform.Game.csproj:15-25`).
- `dotnet build Tesseract2D.sln -c Debug` is not a clean one-command build on Windows without .NET 9 iOS/Android workloads; the mobile projects are in the main solution (`Tesseract2D.sln:16-18`).
- `Editor/Editor.sln:6` now points at `Engine.Editor.csproj` and uses the main solution's editor project GUID; `dotnet sln Editor/Editor.sln list` resolves the real project.
- `Engine.Web/Engine.Web.sln:6` now uses the same Web project GUID as `Tesseract2D.sln:14`; `dotnet sln Engine.Web/Engine.Web.sln list` resolves the real project.
- CI is limited to the nine maintained projects (`scripts/build.ps1:23-79`; `.github/workflows/ci.yml:19-21`). Mobile, Web, Multiplatform, GISM, and the whole solution are not automatically verified. The SDK is pinned by `global.json` (see §3).
- The editor sets the content output directory to `Content/Bin` (`Editor/Form1.cs:403`) but sets `Content.RootDirectory` to `Content/Bin/Content` (`Editor/Form1.cs:335-336`) and `AssetManager` expects `Content/Bin/Content/Assets/...` (`Engine/Utilities/AssetManager.cs:115-121`). Asset-loading failures are often path mismatches; see [10-known-issues.md](10-known-issues.md).
- `DynamicBuilder` includes `*` and `""` wildcards twice and never uses `_targetAssetFolder` or its second default parameter block (`Engine.Content/Builder/DynamicBuilder.cs:13-36`).
- `.database` assets are not copy-included by the content builder, despite `.data` being included (`Engine.Content/Builder/DynamicBuilder.cs:43-55`); see [04-databases.md](04-databases.md).
- `BuildContent.targets` is dead configuration with unreplaced `___SafeGameName___` tokens and no import site (`Engine.Content/BuildContent.targets:6-9`). The desktop host no longer carries a content build target: `Engine.Desktop.csproj` had `ContentOutPut`/`$(ContentOutput)` typos and a `-s Assets` source folder that does not exist; both the target and the `MonoGame.Content.Builder.Task` reference are gone, and generated Desktop projects have none either.
- `Engine.Gameplay`, iOS, and Android hosts remain template-level stubs (`Engine.Gameplay/testSystem.cs:10-22`). A generated `Source/<Name>.Desktop` host is content-driven for DesktopGL: it loads editor-built `Content/Bin/Content`, the project gameplay assembly, and manifest scenes (`Engine.Desktop.Host/DesktopGame.cs:46-162`), but packaging/publish is not implemented and content/script builds remain editor-led.

## See also

- [00-status-and-scope.md](00-status-and-scope.md) — status matrix and badge meanings
- [01-architecture.md](01-architecture.md) — repository map and framework stacks
- [03-projects-and-serialization.md](03-projects-and-serialization.md) — project layout and asset files
- [05-runtime.md](05-runtime.md) — what the hosts actually boot
- [06-authoring-guide.md](06-authoring-guide.md) — generated gameplay project and script compilation
- [07-editor-internals.md](07-editor-internals.md) — editor startup and content build call site
- [10-known-issues.md](10-known-issues.md) — consolidated path/build issues
- [14-alpha-todo.md](14-alpha-todo.md) — A12 content gate, including former P3-6
- [11-health-todo.md](11-health-todo.md) — archived hardening pass
- [12-future-roadmap.md](12-future-roadmap.md) — dev-branch/content scope decisions
