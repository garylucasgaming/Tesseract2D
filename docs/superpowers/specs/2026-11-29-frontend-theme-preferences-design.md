# 2026-11-29 — Frontend theme preferences

**Status:** Approved · Implemented · **Owner:** Tesseract2D Alpha v1 · **Scope:** DesktopGL, 2D only, Photino/React frontend and native viewport

## 1. Problem

The generated theme is the only source of frontend color today. `Engine.Frontend/theme/theme.json:2-42` defines 13 primitives, 10 semantic aliases, and 12 component tokens; `Engine.Frontend/tools/generate-theme.mjs:5-108` emits both CSS custom properties (`Engine.Frontend/frontend/src/generated/theme.css:1-45`) and C# constants (`Engine.Frontend/theme/EditorTheme.cs:8-80`). The npm build regenerates those artifacts before Vite and inline bundling (`Engine.Frontend/package.json:7-9`). There is no runtime override path: no `setProperty`, `localStorage`, `data-theme`, or injected stylesheet exists in `Engine.Frontend/frontend/src`.

The split matters. React colors can be overridden at runtime through CSS variables, but the native MonoGame viewport reads compile-time `EditorTheme` constants directly (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:45-46,95-106`; `Engine.Frontend/Viewport/FrontendGame.cs:241-252,255-283,326-330`). A preferences editor that only touches CSS would recolor the shell but leave the viewport unchanged.

`UserSettingsDto` is already the per-user persistence boundary (`Editor.Backend/Settings/UserSettingsDto.cs:3-37`), and `settings.load` / `settings.save` are already registered (`Editor.Backend/Settings/SettingsCommands.cs:29-57`). Adding a theme field there avoids expanding the 59-ID command catalog pinned by `Engine.Frontend.Tests/EditorBackendHostTests.cs:45-109`.

## 2. Decisions

1. **Placement:** a Preferences modal launched from `EditorShell`, not a new built-in tool and not a native menu. `Engine.Frontend/frontend/src/components/HeaderBar.jsx:15-19` has an unused `Preferences` label, but it is not rendered by the current shell; the first version adds a button in `EditorShell.jsx:96-232` where tool/simulation controls already live.
2. **Editing scope:** palette colors only — primitives and semantic aliases from `theme.json`, plus a small set of native-viewport color tokens (canvas, grid minor, grid major, X axis, Y axis). Custom CSS import, presets, and component-number editing are deferred.
3. **Viewport parity:** yes. Overrides must recolor the native viewport too, through a runtime theme snapshot consumed by `FrontendGame` and `FrontendViewportRenderer`.
4. **Storage:** per-user global overrides in `%LOCALAPPDATA%\Tesseract2D\settings.json`, using the existing `settings.load` / `settings.save` commands. No per-project override layer in this version.
5. **Defaults:** generated theme values remain the shipped defaults. The current hardcoded dim-grid spike is throwaway and will be reverted; after the user tunes values in Preferences, chosen values can be promoted into `theme.json` in a separate follow-up.
6. **Contracts:** no new command IDs, no new built-in tool IDs, no scene/entity DTO changes, no manifest-schema changes, no WinForms changes, and no engine→editor coupling.

## 3. Architecture

### 3.1 Settings model

`UserSettingsDto` gains one additive field:

```csharp
public Dictionary<string, string> ThemeColors { get; set; } =
    new(StringComparer.OrdinalIgnoreCase);
```

Keys are stable token names derived from `theme.json` (`void`, `cyan`, `canvas`, `textPrimary`, …) plus explicit viewport tokens (`gridMinor`, `gridMajor`, `axisX`, `axisY`). Values are `#RRGGBB`; viewport tokens may use `#RRGGBBAA` so alpha is adjustable. `SchemaVersion` moves from `2` (`Editor.Backend/Settings/UserSettingsDto.cs:5`) to `3`.

`UserSettingsService.Normalize` (`Editor.Backend/Settings/UserSettingsService.cs:163-177`) drops unknown keys, rejects malformed hex, normalizes key casing and value hex casing, and preserves defaults for missing/null maps. Old v2 settings load without theme overrides. `settings.save` continues to replace the whole DTO (`Editor.Backend/Settings/SettingsCommands.cs:45-57`), so the React client must load current settings, patch `ThemeColors`, and save the full object.

### 3.2 Runtime theme snapshot

Add `Engine.Frontend/Theme/FrontendThemeState.cs`, independent of WinForms and engine internals:

- builds a default snapshot from generated `EditorTheme` constants;
- overlays valid entries from `UserSettingsDto.ThemeColors`;
- exposes typed `Color` values and CSS variable strings;
- swaps snapshots under a lock so the viewport thread never sees a half-applied theme;
- refreshes on startup and whenever `SettingsChanged` is published (`Editor.Backend/Events/EditorEventTypes.cs:19`).

`FrontendGame` and `FrontendViewportRenderer` receive an injected `FrontendThemeState` and replace direct `EditorTheme.*` color reads with snapshot reads. Draw/update order and `SpriteBatch` lifetime behavior remain exactly as implemented in `Engine.Frontend/Viewport/FrontendGame.cs:112-235` and `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`.

### 3.3 React preferences modal

Add `Engine.Frontend/frontend/src/components/PreferencesModal.jsx` and mount it from `EditorShell`. It:

- loads settings with `settings.load`;
- groups color pickers under **Primitives**, **Semantic aliases**, and **Viewport**;
- shows a native `<input type="color">`, a hex text field, and a Reset control per token;
- applies a local live preview by setting `document.documentElement.style.setProperty('--t2d-<token>', value)`;
- on Save, patches `ThemeColors` into the full settings DTO and calls `settings.save`;
- on `SettingsChanged` via `Engine.Frontend/frontend/src/bridge.js:54-62`, re-applies overrides so all webviews stay in sync (`Engine.Frontend/Shell/ShellOptions.cs:29-38` gives each shell/tool window its own document).

No raw CSS textarea is added in this version. CSP already allows inline styles (`Engine.Frontend/frontend/index.html:6`), but arbitrary CSS injection is deliberately out of scope.

### 3.4 Bundle and generation workflow

Generated files stay generated. `theme/theme.json` remains the default-value source; user overrides never write to `theme.css`, `EditorTheme.cs`, `frontend/dist/`, or `wwwroot/index.html`. The shipped bundle is rebuilt only with `npm.cmd run build` (`Engine.Frontend/README.md:134`, `docs/14-alpha-todo.md:14`).

## 4. Honest scope boundary

This exposes the generated palette and native-viewport tokens, not every literal color in the stylesheet. `Engine.Frontend/frontend/src/styles.css` still contains roughly 125 hardcoded `rgba(...)` / hex values (examples at `:18`, `:45`, `:59`, `:472`, `:673-675`, `:954`, `:1590`, `:2163`), and glow tokens are hardcoded in the generator (`Engine.Frontend/tools/generate-theme.mjs:39-41`). Converting those to tokens is follow-up work; the first Preferences version does not pretend to cover them.

## 5. Test plan

Use failing test → observed RED → minimal implementation → observed GREEN.

1. `Editor.Backend.Tests/UserSettingsTests.cs`: old v2 settings load with empty theme map; valid overrides round-trip; unknown keys and invalid hex are ignored; v3 normalization.
2. New `Engine.Frontend.Tests/FrontendThemeStateTests.cs`: generated defaults, override precedence, CSS var naming, 8-digit viewport alpha, invalid value fallback, snapshot replacement.
3. `Engine.Frontend.Tests/LiveViewportContractTests.cs`: grid/axis colors come from injected theme state, not `EditorTheme.Cyan`; render/update order and batch `finally` lifetime unchanged.
4. New/modified bundle tests: Preferences modal markup, color pickers, and `settings.load` / `settings.save` wiring exist in `wwwroot/index.html`; command catalog remains exactly 59 IDs; built-in tool IDs remain exactly seven.
5. Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`, `git -c core.safecrlf=false diff --check`, Markdown link check, Impeccable changed-code detector.

## 6. Non-goals

- Custom CSS import/editor and preset sharing.
- Component token editing (radius, stroke, padding, meter sizes).
- Per-project theme overrides or project-manifest changes.
- New command IDs, new built-in tool IDs, or WinForms changes.
- Gizmo/selection overlays, camera panning, and content-pipeline work (A12).
- Engine→editor coupling or changes under `GISM/`, `MockGame`, `.mgcb`, or `BuildContent.targets`.
