# Multiplayer Test tool (built-in)

Spawns multiple copies of the open project's packaged DesktopGL game as
separate OS processes for manual multiplayer connection testing — the
process-per-client equivalent of Godot's "Run Multiple Instances". This tool
does **not** build the package and does **not** auto-connect: every instance
launches the game normally, and hosting/joining is user gameplay code.

## Workflow

1. Build the package once with the Build tool (DesktopGL target) — this tool
   launches the same artifact: `Build/desktopgl/<Name>.Desktop.exe`.
2. Spawn N instances (1–8) with the count selector. Optional extra arguments
   are passed through to every copy.
3. In one instance, host a session from your gameplay code
   (`NetworkSession.Host(host, port, key)`).
4. In the other instances, connect (`NetworkSession.Connect(host, address,
   port, key)`) using the typed address.

## Commands used

- `multiplayer.test.spawnClients { count, extraArgs? }` — launches N copies of
  the packaged game; fails with a friendly message when the package is missing
  ("Build package" first).
- `multiplayer.test.listSpawned` — PIDs, start times, and alive state for the
  instances this tool launched.
- `multiplayer.test.stopAll` — kills the spawned instances this tool launched
  (only ones it launched — never arbitrary processes).

## Notes

- Spawned game instances are deliberately **not** killed when the editor exits
  (detached registration in the editor process registry, like other user-facing
  launches); `stopAll` or closing each game window is the explicit cleanup.
- The tool never passes role/argv conventions and never builds. React path
  only — the WinForms editor is frozen and gets no new UI.
- To copy this built-in into a project, copy its `tool.json` (plus the React
  component it maps to) under the project's `Tools/` folder.
