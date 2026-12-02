# Managers & Systems tool (built-in)

Dedicated window for the scene lifecycle: the managers and systems registered in
the active scene. This is the React equivalent of the frozen WinForms
Managers/Systems tabs. Copy this folder with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload` to make a
project-local variant.

## Behavior

- **Managers list**: registered managers with Type Name and Assembly.
- **Systems list**: registered systems with Type Name and Update Policy. The
  eleven core systems created by `SystemsManager`'s constructor (Transform,
  SpriteRender, Physics, ScriptComponent, UIInput, UILayout, UIRender, Audio,
  Camera, Animation, InputAction) are shown but cannot be removed — the same
  set the scene serializer skips, so removals never silently revert on
  reload.
- **Add**: a dropdown of discovered `GameManager`/`GameSystem` subclasses from
  the loaded assemblies — engine types plus user script types from the
  gameplay assembly, which loads at project open and hot-swaps on
  `scripts.reloadTypes` (A29). Already-registered types are disabled. Add
  hooks the instance into the active scene via
  `scene.Managers.AddManager` / `scene.Systems.AddSystem`.
- **Remove**: unregister a non-core manager/system from the active scene.
  Core systems cannot be removed.

Both lists serialize into the scene file (assembly-qualified names), so
add/remove edits persist across save, close, and reopen. Every mutation marks
the scene dirty and is blocked while a simulation is playing.

## Commands used

- `lifecycle.list` — full snapshot: registered managers/systems plus the
  available addable types.
- `lifecycle.addManager` / `lifecycle.removeManager` — manager lifecycle.
- `lifecycle.addSystem` / `lifecycle.removeSystem` — system lifecycle.
- `scripts.reloadTypes` — rebuilds the gameplay project (`dotnet build`,
  WinForms parity), hot-swaps the collectible assembly so user script types
  appear in the Add dropdowns, and auto-saves + reloads the active scene so
  instances come from the new types (blocked while playing).

## Events

- `SceneLifecycleChanged` — emitted after a manager/system mutation, so the
  tool refreshes automatically.
- `ScriptTypesReloaded` — emitted after a gameplay-assembly hot reload; the
  tool (and the Inspector's Add-Component list) refresh on it.
- `CommandFailed` — reported inline when a mutation is rejected.

## Hot reload notes (A29)

- User script types are discovered from the collectible
  `AssemblyLoadContext` loaded at project open and after each
  `scripts.reloadTypes`; on first open an already-built DLL is loaded without
  building.
- Build failures keep the previous assembly active and report compiler output.
- Live scene instances from the previous assembly are replaced by the
  automatic scene save/reload (not while playing); the compiled DLL on disk is
  never locked because assemblies load from memory streams.

This tool does not create script types (use the Scripts tool), edit `.mgcb`, or
run the content pipeline.
