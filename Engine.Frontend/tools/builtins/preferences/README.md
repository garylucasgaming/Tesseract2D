# Preferences tool

Shell-owned built-in settings tool for editor preferences. It reuses the existing
`settings.load` and `settings.save` commands and adds non-persistent
`theme.preview.set` and `theme.preview.clear` commands. `SettingsChanged` is consumed
by the shell and native viewport. The React shell consumes guarded
`ThemePreviewChanged` payloads, and the native viewport also applies them, so live
drafts preview without persistence; only `settings.save` persists theme changes. It is
registered as a normal built-in tool window so the shell can open it as a separate
native window above the viewport.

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
- `settings.save` — save the complete settings DTO through the existing settings command
- `theme.preview.set` — apply a normalized theme draft without writing settings to disk
- `theme.preview.clear` — return the persisted settings unchanged without writing disk

The tool body never reads or writes raw config files directly. All permissions
(`settings:read`, `settings:manage`) are declared in the manifest and mapped to backend
commands.

## Events consumed

- `SettingsChanged` — emitted when preferences are saved; the shell and native viewport
  reapply the persisted theme
- `ThemePreviewChanged` — emitted by preview commands; consumed by the React shell with a
  guarded `themeColors` check and also applied by the native viewport for live preview.
  Preview commands never persist; only `settings.save` writes settings.

All commands are public backend commands listed by `command.describe`; no private path
or raw engine object is used.
