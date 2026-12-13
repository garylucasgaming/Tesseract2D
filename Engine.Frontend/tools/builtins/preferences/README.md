# Preferences tool

Shell-owned built-in settings tool for editor preferences. It reuses the existing
`settings.load` and `settings.save` commands and adds non-persistent
`theme.preview.set` and `theme.preview.clear` commands. `SettingsChanged` is consumed
by the shell and native viewport. The React shell consumes guarded
`ThemePreviewChanged` payloads, and the native viewport also applies them, so live
drafts preview without persistence; only `settings.save` persists theme changes. It is
registered as a normal built-in tool window so the shell can open it as a separate
native window above the viewport.

The tool body is tabbed: **Colors** (token editing), **Effects** (global effect
toggles), **CSS** (user CSS editing/injection and a generated-CSS inspector), and
**Presets** (built-in and imported token sets).

## Manifest

- `id`: `preferences`
- `apiVersion`: `1`
- `surface`: `react` (color editing, validation, and live preview need custom interaction)
- `defaultVisible`: `false`

The shell routes the stable `preferences` id to the React preferences body. There are
no declarative `views` or `views.json`; this `tool.json` only declares the commands and
events that the tool body uses. Do not copy this folder into a project's `Tools/`
directory as a project-local tool; the shell owns this built-in window.

## Commands used

- `settings.load` — read the current user settings, including saved theme colors
  and effect toggles
- `settings.save` — save the complete settings DTO through the existing settings command
- `theme.preview.set` — apply a normalized theme draft (`themeColors` plus the optional
  `themeFx` toggle block) without writing settings to disk
- `theme.preview.clear` — return the persisted settings unchanged without writing disk
- `theme.usercss.get` — read the persisted custom CSS text and enable flag from the
  file-backed store (`{ css, enabled }`)
- `theme.usercss.set` — persist custom CSS text and (optionally) the enable flag;
  emits `SettingsChanged` with a `{ userCss, userCssEnabled }` payload so the shell
  and tool windows re-apply the injected style element
- `theme.usercss.clear` — delete the custom CSS file and disable injection; emits the
  same `SettingsChanged` payload shape
- `theme.cssinfo.get` — return the generated `theme.css` token source (from
  `wwwroot/generated/theme.css` in the output directory) for the read-only inspector
- `theme.preset.list` — list built-in presets shipped in
  `tools/builtins/preferences/presets/*.json` plus user-imported presets from the
  app-data `presets/` folder next to `settings.json`
- `theme.preset.apply` — return one preset's normalized token set (`themeColors`
  with the same shape as the settings block); the tool copies it into the draft and
  only `settings.save` persists it
- `theme.preset.import` — validate pasted/read `.json` preset content and copy it
  into the user preset folder under app-data
- `eyedropper.capture` — take the one-shot screen snapshot behind the color
  picker's EyeDropper fallback (for environments without the WebView's native
  `window.EyeDropper`): returns `{ captureId, previewPngBase64, width, height }`
  with a preview downscaled to at most 960 px; the full-resolution snapshot is
  held in backend memory for 30 s or until it is sampled once. Windows-only
  (GDI `BitBlt`); on other platforms the command fails structured and the
  fallback modal shows the error
- `eyedropper.sampleAt` — sample `{ captureId, nx, ny }` (normalized coordinates
  from a click on the preview) and return `{ color: "#RRGGBB" }`; a successful
  sample consumes the snapshot, so a stale bitmap never lingers

The native `window.EyeDropper` path is preferred when the WebView provides it;
the two `eyedropper.*` commands only power the screenshot-modal fallback. Neither
path installs global input hooks.

The user CSS storage lives in `user-theme.css` next to `settings.json` (app-data) and
never inside the settings JSON; the enable flag lives in a small
`user-theme.state.json` sidecar owned by the backend, also next to `settings.json`.
Neither file is part of `UserSettingsDto`. The tool body never reads or writes raw
config files directly. All permissions (`settings:read`, `settings:manage`) are
declared in the manifest and mapped to backend commands.

## Events consumed

- `SettingsChanged` — emitted when preferences are saved; the shell and native viewport
  reapply the persisted theme. The `theme.usercss.set`/`theme.usercss.clear` commands
  also emit it, with a guarded `userCss`/`userCssEnabled` payload that the shell and
  every tool window use to re-apply the injected `<style id="t2d-user-css">` element.
- `ThemePreviewChanged` — emitted by preview commands; consumed by the React shell with a
  guarded `themeColors` check (payloads also carry the `themeFx` toggles) and also applied
  by the native viewport for live preview.
  Preview commands never persist; only `settings.save` writes settings.

All commands are public backend commands listed by `command.describe`; no private path
or raw engine object is used.
