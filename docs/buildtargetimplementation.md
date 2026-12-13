# Build target implementation plan (Android + Web)

**Status:** `Plan` (not started) — DesktopGL is the only working runtime target.

This doc captures the agreed plan for finishing the non-desktop build targets.
It is a plan, not a status doc: items here are not verified against source
until each phase starts. Status of the targets themselves remains canonical in
[00-status-and-scope.md](00-status-and-scope.md).

## Decisions already made

- **iOS is scrapped.** It is not buildable from Windows; do not invest in
  `Engine.Ios`. Remove the stub during Phase 5 cleanup (user's call on timing).
- **iOS/Android/Web use KNI (`nkast` 4.2.9001), not MonoGame mobile.** MonoGame
  3.8's iOS/Android support is unmaintained, its mobile templates demand .NET 9
  workloads while the repo standard is .NET 8 (`global.json`), and KNI keeps the
  `Microsoft.Xna.Framework` namespaces so `Engine.Core` compiles unchanged.
  `Engine.Web` already proves the KNI/Blazor path in this repo.
- **`Engine.Multiplatform` is an abandoned older attempt** (superseded by the
  MonoGame DesktopGL template in `Engine.Desktop`). Treat as retire/archive
  during Phase 5; it sits outside `Tesseract2D.sln` and is not referenced.
- **Desktop already covers Windows/Mac/Linux** via the MonoGame DesktopGL
  template; no work needed there.

## Current state (verified 2026-12-12)

- `Engine.Desktop` (net8.0, `MonoGame.Framework.DesktopGL 3.8.*`) is the only
  working runtime target. `Engine.Desktop.Host\DesktopGame.cs` owns the window
  lifecycle and delegates to the shared `GameHost` in `Engine.Core`: manifest
  load (`:191-215`), built content root `Content/Bin/Content` (`:232-247`),
  gameplay assembly load via `Assembly.Load` + `TypeResolver.SetPreferredAssembly`
  (`:249-272`), `SessionGlobals` + `MonoGameInputSource` (`:69`),
  `MonoGameFrameRenderer` (implements `IFrameRenderer` + `IFrameDebugOverlay`),
  fixed-step physics accumulator loop.
- `Engine.Core` already has the platform seams: `IFrameRenderer`, `IInputSource`,
  `IAudioOutputSink` (`DynamicSoundEffectOutputSink` — an API KNI also
  implements), `IEngineContext`. Mobile/web hosts need an entry point + a
  renderer/input hookup, not a re-architecture.
- `Engine.Ios` / `Engine.Android` are untouched MonoGame 3.8 template stubs
  (placeholder `Game1`, net9.0 TFMs, project-reference `Engine.Core` +
  `Engine.Gameplay`).
- `Engine.Web` is a working KNI Blazor shell (canvas, `decode.js`, index.html)
  with a placeholder `Engine_WebGame` and **no `Engine.Core` reference**.
- Editor/launcher infrastructure for targets largely exists:
  - `ProjectManifest.TargetPlatforms` (`Engine/Serialization/ProjectManifest.cs:70`,
    default `["Desktop"]`), normalized in `Normalize()` (`:108`).
  - `project.create` accepts `TargetPlatforms`; `RecentProjectDto` and
    `ProjectInfoDto` already carry them
    (`Editor.Backend/Settings/RecentProjectDto.cs:7`,
    `Editor.Backend/Projects/ProjectInfoDto.cs:10`), so recents persist targets.
  - Build tool exists: `Editor.Backend/Builds/BuildTargets.cs` (canonical list,
    currently **only `desktopgl`**), `build.targets.list` / `build.run` /
    `build.reveal` commands (`Editor.Backend/Builds/BuildCommands.cs`),
    `ProjectBuildService` (dotnet publish into `Build/<targetId>`).
  - `Launcher.jsx` gap: the create-form platforms field is a free-text input
    (`form.platforms: 'Desktop'`, comma-split), and recent-project cards render
    name/path/actions without target badges.

## Phase 0 — de-risk spikes (Android + Web)

1. **Multi-target spike for `Engine.Core`.** Add per-TFM conditional package
   references; keep `net8.0`/DesktopGL unchanged:
   - `net8.0-android` → `nkast.Kni.Platform.Android.GL` + `nkast.Xna.*`
   - `net8.0-browser`/Blazor wasm → `nkast.Kni.Platform.Blazor.GL` + `nkast.Xna.*`
   Risk items to verify before committing:
   - `Aether.Physics2D.MG` nuspec-depends on MonoGame.Framework — pulling both
     MonoGame and KNI into one mobile app is a type-conflict risk. May need the
     non-MG Aether variant per-TFM or a KNI-compatible fork.
   - `NLua` — fine on Android (Mono interpreter), almost certainly not on wasm;
     expect per-TFM compile-out (`#if`) on web.
2. **XNB interop spike.** Does the KNI runtime load XNBs built by the desktop
   MonoGame MGCB 3.8 pipeline (editor-built `Content/Bin/Content`)? If yes,
   content work is near zero. If no, plan a parallel KNI content build path
   (KNI pipeline builder / `KniContentReference`, as `Engine.MultiplatformContent`
   demonstrates) — ideally one `.mgcb`, two builders.

## Phase 1 — extract the shared bootstrap

Pull the platform-neutral parts of `DesktopGame` (manifest load, content-root
config, gameplay assembly registration, scene load, fixed-step loop) into a
shared helper in `Engine.Core.Runtime` or a small shared host library.
`DesktopGame` stays thin; Android/Web hosts then differ only in entry point,
launch options (bundled vs args), and asset resolution. No desktop behavior
change.

## Phase 2 — Android engine target

- Rewrite `Engine.Android` as a KNI host (`net8.0-android`, KNI activity →
  shared bootstrap), replacing the MonoGame template stub.
- MVP project delivery: bundle a test project (manifest + built content +
  gameplay DLL) into Android assets; extract to app-data on first run and reuse
  the desktop file paths verbatim (sidesteps a stream-based IO refactor).
- Gameplay assembly: keep the static `Engine.Gameplay` reference rather than
  dynamic `Assembly.Load`.
- Wire touch input through `IInputSource`.
- Testable on Windows: emulator or device deploy.

## Phase 3 — Web engine target

- Extend existing `Engine.Web`: swap `Engine_WebGame` for the shared bootstrap.
- Serve the bundled project from `wwwroot`; enable `BlazorWebAssemblyLazyLoad`
  for the gameplay DLL and confirm `TypeResolver` survives trimming (or
  statically reference `Engine.Gameplay` into the wasm app).
- Watch NLua on wasm — compile out scripting if Phase 0 confirmed it fails.

## Phase 4 — editor wiring (launcher + Build tool)

1. `BuildTargets`: add `"android"` and `"web"` entries with
   `Available`/`UnavailableReason` (e.g., detect the .NET Android workload).
   The canonical list is the single place the Build tool learns a platform.
2. `ProjectBuildService`: per-target build — Android → `dotnet publish` APK
   under `Build/android`, Web → wasm publish under `Build/web`.
   `build.reveal` currently hardcodes `<Name>.Desktop.exe` and `explorer.exe`
   (`BuildCommands.cs:94-110`) — needs per-target handling.
3. Launcher create form: replace the free-text platforms input with
   checkboxes/multi-select fed by the canonical `build.targets.list`; validate
   `project.create` against that list.
4. Project cards: render selected targets as badges under each recent project
   (data already flows via `RecentProjectDto` — frontend work in `Launcher.jsx`
   + CSS only).
5. Verify/complete post-creation target editing in `ProjectSettingsCommands`;
   make manifest normalization validate platform ids against the canonical
   list. Unify the id spelling: the manifest uses `"Desktop"` while
   `BuildTargets` uses `"desktopgl"`/`DesktopPlatform`.

## Phase 5 — cleanup & docs (user's call on timing)

- Delete the `Engine.Ios` stub; retire/archive `Engine.Multiplatform` (update
  docs that reference both in the same pass).
- Update `docs/00-status-and-scope.md` and `docs/09-build-and-content.md`
  status tables; queue/complete items in `docs/archive/15-beta-todo.md` (archived Beta v1 queue — closed 2026-12-13).

## Ordering

Android → Web → editor wiring is deliberate so the editor only learns about
targets that exist. Phases 3 and 4 can swap if launcher UI improvements are
wanted first.

## Open items

- `docs/archive/15-beta-todo.md` (archived) queue entries for the phases above (add when work
  starts, per the one-active-queue convention).
