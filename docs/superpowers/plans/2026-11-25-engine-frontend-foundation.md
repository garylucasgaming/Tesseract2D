# Engine.Frontend Foundation Implementation Plan

**Goal:** Add a launchable, isolated foundation for the new editor: a themed Photino/React shell plus a coordinated native MonoGame viewport, with mock panels for visual exploration. Do not connect it to the engine, WinForms, tools, dirty state, or project loading yet.

**Status:** Foundation implemented and programmatically smoke-tested. A client-origin alignment bug found during visual confirmation was fixed and re-measured; final user visual re-confirmation is the remaining step. The Alpha editor backend/tool parity work tracked in [14-alpha-todo.md](../../14-alpha-todo.md) is still open.

## Architecture

Create `Engine.Frontend/` as a new top-level .NET 8 Windows project. It has no `Engine.Core`, `Engine.Content`, or `Editor` references. The shell is a Photino window loading a self-contained React/Vite build; the viewport is a separate MonoGame DesktopGL `Game` in its own native window. The coordinator sets Win32 ownership and visibility; the viewport sizes its GL client area to the center slot reported by the webview through `window.external.sendMessage`.

Theme tokens live once in `Engine.Frontend/theme/theme.json`. A Node generator emits React CSS custom properties and C# MonoGame `Color` constants so both windows share one palette. The generated C# file lives in lowercase `Engine.Frontend/theme/` because Windows cannot have both `theme/` and `Theme/` folders side-by-side.

## Global constraints

- DesktopGL only; no 3D, networking, Lua, localization, or new engine coupling.
- No changes to `Engine/`, `Editor/`, `GISM/`, `Engine/Utilities/MockGame.cs`, `.mgcb`, or existing build content paths.
- WinForms remains frozen.
- No tool registry, commands, dirty state, project loading, or engine scene rendering in this pass.
- No commits unless explicitly requested.
- Build individual projects; never use `dotnet build Tesseract2D.sln` as verification.

## Tasks

### Task 1: Theme source and generated theme outputs

**Files:**
- Create: `Engine.Frontend/theme/theme.json`
- Create: `Engine.Frontend/tools/generate-theme.mjs`
- Create: `Engine.Frontend/frontend/src/generated/theme.css`
- Create: `Engine.Frontend/theme/EditorTheme.cs`

- [x] Step 1: Define primitive, semantic, and component tokens for the supplied synthwave/vaporwave palette.
- [x] Step 2: Generate CSS custom properties and C# `Color`/layout constants from that single source.
- [x] Step 3: Verify generated files contain every supplied hex token and the panel/dial/meter/waveform rules.

### Task 2: React/Vite shell foundation

**Files:**
- Create: `Engine.Frontend/frontend/package.json`, `package-lock.json`, `vite.config.js`, `index.html`, `src/main.jsx`, `src/App.jsx`, `src/styles.css`
- Create: `Engine.Frontend/frontend/src/components/HeaderBar.jsx`, `MockHierarchy.jsx`, `MockInspector.jsx`, `MockConsole.jsx`, `MockMeters.jsx`
- Create: `Engine.Frontend/frontend/.gitignore`

- [x] Step 1: Build the themed one-window layout: header bar, mock hierarchy, reserved viewport slot, mock inspector, and bottom console/meter strip.
- [x] Step 2: Add a small JS bridge that reports the viewport slot rectangle in webview-client coordinates on load and resize.
- [x] Step 3: Keep all panels static/mock; no tool framework or engine API.
- [x] Step 4: Build Vite and inline assets into a self-contained `Engine.Frontend/wwwroot/index.html`, then check it into the tree so `dotnet run` needs no npm install.

### Task 3: MonoGame viewport host

**Files:**
- Create: `Engine.Frontend/Viewport/FrontendGame.cs`
- Create: `Engine.Frontend/Viewport/ViewportRenderState.cs`

- [x] Step 1: Create a `Game` subclass drawing only placeholder grid, axes, selection box, and themed telemetry geometry.
- [x] Step 2: Render with `EditorTheme` colors and keep it engine-agnostic.
- [x] Step 3: Resize the GL client area to the reported slot and keep that placement on shell move/resize/restore, converting the slot through the shell's native client origin.

### Task 4: Photino shell and window coordinator

**Files:**
- Create: `Engine.Frontend/Program.cs`
- Create: `Engine.Frontend/Shell/PhotinoShell.cs`
- Create: `Engine.Frontend/Shell/ShellOptions.cs`
- Create: `Engine.Frontend/Shell/ViewportSlotMessage.cs`
- Create: `Engine.Frontend/Interop/Win32Window.cs`
- Create: `Engine.Frontend/Interop/SdlWindow.cs`
- Create: `Engine.Frontend/Viewport/ViewportWindowCoordinator.cs`

- [x] Step 1: Configure and launch a Photino window loading the self-contained shell HTML.
- [x] Step 2: Parse viewport rectangle messages from the webview.
- [x] Step 3: Start the MonoGame loop on a dedicated thread and resolve its Win32 HWND through SDL.
- [x] Step 4: Set the viewport as owned by the Photino window and sync its client rectangle on move, resize, minimize, restore, and close.
- [x] Step 5: Log a clear warning and continue running the shell if native window ownership is unavailable.

### Task 5: Project and build integration

**Files:**
- Create: `Engine.Frontend/Engine.Frontend.csproj`
- Create: `Engine.Frontend.Tests/Engine.Frontend.Tests.csproj`
- Modify: `scripts/build.ps1`
- Create: `Engine.Frontend/README.md`

- [x] Step 1: Add the project with Photino.NET and MonoGame.Framework.DesktopGL package references, copying `wwwroot` to output.
- [x] Step 2: Add `Engine.Frontend` and `Engine.Frontend.Tests` to the maintained build list without adding them to the solution.
- [x] Step 3: Document build, run, theme regeneration, and the explicit non-goals.

### Task 6: Verification and docs sync

**Files:**
- Modify: `README.md`, `docs/00-status-and-scope.md`, `docs/01-architecture.md`, `docs/08-react-editor-boundary.md`, `docs/09-build-and-content.md`, `docs/12-future-roadmap.md`, `docs/14-alpha-todo.md`
- Modify: `docs/superpowers/plans/2026-11-25-engine-frontend-foundation.md`

- [x] Step 1: Build `Engine.Frontend/Engine.Frontend.csproj` and run the maintained build script.
- [x] Step 2: Run `git -c core.safecrlf=false diff --check` and the docs validator after all source/docs edits.
- [x] Step 3: Update docs from `Stub` to `Partial`/`Experimental` only for the foundation that exists; at that stage the foundation had no engine/tool integration.
- [ ] Step 4: Ask the user to launch `dotnet run --project Engine.Frontend/Engine.Frontend.csproj` and visually confirm both coordinated windows.
