# Multiplayer Settings tool (built-in)

Edits the open project's multiplayer session settings, persisted in the
project manifest (`Multiplayer` block): tick rate (Hz), max players, port,
NAT punch-through toggle, default replicated-entity authority, and the join
scene. Values are authored here and round-trip through
`ApplyProjectManifest` + `SaveProjectManifest`, exactly like the Project
Settings tool's manifest block.

Settings are consumed by game code (session boot, dedicated server template)
in a later build; this tool only validates and persists them. React path
only — the WinForms editor is frozen and gets no new UI.

## Commands used

- `multiplayer.settings.get` — returns the manifest's multiplayer block
  (tickRate, maxPlayers, port, natPunch, defaultAuthority, joinScene).
- `multiplayer.settings.set` — validates and persists the block: tick rate
  1–240 Hz, max players 1–64, port 1–65535, authority "Server" or
  "PlayerOwner" (unknown values normalize to "Server"), join scene trimmed.
  Omitted fields keep the authored value. Emits `ProjectSettingsChanged`.

## Notes

- The manifest copy survives save/reload; the live host context is updated
  immediately (no project reopen needed).
- Join scene is a scene name or manifest scene path; blank means "use the
  project's startup scene".
- To copy this tool into a project, copy its `tool.json` (plus the React
  component it maps to) under the project's `Tools/` folder.
