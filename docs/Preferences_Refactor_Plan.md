# Preferences Refactor Plan

Status: **planned** (not yet implemented). Source of truth for current subsystem status remains
[docs/00-status-and-scope.md](00-status-and-scope.md).

The Preferences tool (`Engine.Frontend/tools/builtins/preferences/`) currently only edits theme
colors. This plan extends it to: correct color-picker defaults, global bloom/glow toggles,
custom CSS (file upload + editor), CSS inspection, and swappable file-based theme presets.

## Background: how styling works today

1. **React editor chrome = CSS.** Colors/effects are CSS custom properties (`--t2d-*`) in
   `Engine.Frontend/frontend/src/generated/theme.css` (generated from
   `Engine.Frontend/theme/theme.json` by `Engine.Frontend/tools/generate-theme.mjs`) plus usage
   in `Engine.Frontend/frontend/src/styles.css`. Glow/bloom are box-shadow tokens
   `--t2d-glow-*` / `--t2d-bloom-*` (`generated/theme.css:31-36`).
2. **The native MonoGame viewport is NOT CSS.** It has its own C# theme
   (`Engine.Frontend/theme/EditorTheme.cs`, `FrontendThemeState.cs`) mirroring the same token
   names, synced via the `themeColors` dictionary in user settings. Custom CSS can restyle tool
   windows/panels but never the viewport; viewport theming always goes through `themeColors`.

Known defect: `frontend/src/components/ColorPicker.jsx:15` hardcodes `'#080416'` as the fallback
when a token has no saved override, so every picker opens on `--t2d-void` instead of that
token's real default.

## Decisions

- **Toggle scope:** global toggles only (`glow`, `bloom`, `viewportAmbientGlow`). No per-item
  switches, no intensity sliders.
- **Custom CSS:** file upload + in-app editor pane, backed by a `user-theme.css` file, with an
  enable/disable toggle.
- **Presets:** file-based `.json` token sets (built-in presets shipped in repo + user-imported).

## Phase 1 — Fix color picker defaults

1. Extend `Engine.Frontend/tools/generate-theme.mjs` to also emit
   `frontend/src/generated/themeDefaults.js` — a map of token → default hex, resolving semantic
   aliases (`ambientGlow` → `ambient`, etc., per `Engine.Frontend/theme/theme.json`) to their
   primitive hex.
2. In `frontend/src/components/ColorPicker.jsx` (line 15), replace the hardcoded `'#080416'`
   fallback with `themeDefaults[token]`.
3. Every picker opens on the color that item actually has; empty and reset states show true
   defaults.

Verification: build/run `Engine.Frontend.Tests` (contract tests reference `PreferencesTool.jsx`;
docs-sync tests pin theme phrases — update those tests in the same change if phrasing moves).

## Phase 2 — Global effect toggles

1. **Backend:** add `ThemeFx` (keys `glow`, `bloom`, `viewportAmbientGlow`, all default `true`)
   to `Editor.Backend/Settings/UserSettingsDto.cs` (alongside `ThemeColors`). Normalize in
   `UserSettingsService.cs` (missing keys → `true` so old settings files stay valid) and
   validate booleans in `SettingsCommands.cs` alongside the existing `themeColors`
   normalization.
2. **Backend preview:** `theme.preview.set` also accepts `themeFx`; `ThemePreviewChanged`
   payloads carry both. Only `settings.save` persists (same rule as colors).
3. **Frontend:** in `frontend/src/theme.js`, when a toggle is off, set the corresponding
   `--t2d-glow-*` / `--t2d-bloom-*` tokens to `none`; restore on enable.
   `frontend/src/components/EditorShell.jsx` consumes the fx flags alongside `themeColors`.
4. **Viewport:** `Engine.Frontend/Viewport/FrontendGame.cs` (`DrawAmbientGlow`, ~line 530)
   skips the ambient glow when `viewportAmbientGlow` is off (via the settings/preview payload
   it already receives).
5. **UI:** an "Effects" section at the top of `PreferencesTool.jsx` with three diamond toggles
   (existing boolean-toggle styling), previewed live like colors.

Verification:
- Settings round-trip keeps `themeFx` when another writer saves geometry (pattern of
  `Editor.Backend.Tests/ToolSessionGeometryTests.cs:97`).
- Old settings JSON without `themeFx` loads.
- The `UserSettingsDto` change touches persisted settings; load the `t2d-serialization-verify`
  skill during implementation.

## Phase 3 — Custom CSS, inspector, presets

1. **Storage:** user CSS lives in a `user-theme.css` file next to the settings file
   (app-data), never inside the settings JSON.
2. **Backend commands** (declared in `tools/builtins/preferences/tool.json`; permissions in the
   manifest):
   - `theme.usercss.get` / `theme.usercss.set` / `theme.usercss.clear` — file-backed plain text
   - `theme.cssinfo.get` — returns the generated `theme.css` content (for inspection)
   - `theme.preset.list` / `theme.preset.apply` — scans a `presets/` folder (built-in presets
     shipped in repo + user-imported `.json` token files, same shape as `themeColors`)
3. **Frontend `PreferencesTool.jsx`** gains tabs:
   - **Colors** — the current UI, unchanged
   - **Effects** — the Phase 2 toggles
   - **CSS** — textarea + Import file + Save + Enable/Disable toggle + "Inspect default CSS"
     (read-only viewer for the generated `theme.css` and a live `--t2d-*` token table showing
     name, computed value, and "copy as CSS")
   - **Presets** — list with Apply (copies the preset into the draft → Save persists it) and
     Import `.json`
4. **Injection:** a `<style id="t2d-user-css">` element appended after `styles.css` in the
   document so user CSS wins the cascade; toggled by the enable flag; re-applied on
   `SettingsChanged` everywhere. User CSS styles React tool windows/chrome only — the native
   viewport stays themed via `themeColors`.

Verification:
- All new commands are public backend commands listed by `command.describe` (per the tool
  README boundary: the tool body never reads or writes raw config files directly).
- Broken CSS syntax fails gracefully (browser drops invalid rules; no crash path).

## Notes / guardrails

- Keep `Engine.Core`/engine-side decoupled from the editor; all work lives in
  `Editor.Backend` settings commands and `Engine.Frontend` React/viewport code.
- WinForms is frozen — no WinForms-side changes for this work.
- Register items in `docs/15-beta-todo.md` when implementation starts (item shape per
  [AGENTS.md](../AGENTS.md) to-do conventions).
