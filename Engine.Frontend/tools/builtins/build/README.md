# Build tool (built-in)

Packages the open project from the editor. **Build** in the EDITOR actions strip
opens this window (it is also on the `Window/Build` menu). Copy this folder with
its `tool.json` into a project's `Tools/` directory and change `id` and `title`
to make a project-local variant.

## Behavior

- **Targets**: `build.targets.list` reports the accepted targets and whether the
  open project's manifest includes their platform. Alpha ships DesktopGL only;
  it needs the manifest's `Desktop` platform.
- **Run Build**: `build.run` runs the shared editor content build, then publishes
  the generated `Source/<Name>.Desktop` project with `dotnet publish` into
  `Build/desktopgl`. The package contains `<Name>.Desktop.exe`, its dependencies,
  and the gameplay assembly.
- The window shows the publish log tail on failure and the executable path on
  success. The success path is a button: it calls `build.reveal`, which re-derives
  the package path from the open project and target id and reveals it in File
  Explorer (selecting the exe, or opening `Build/<target>` if no exe was
  produced). Building writes only under `Build/`; it does not touch the scene,
  undo stack, or dirty flag.

## Commands used

- `build.targets.list` — accepted targets plus per-project availability.
- `build.run` — content build + `dotnet publish` for one target.
- `build.reveal` — reveal the packaged exe in File Explorer.

## Events

None. The command returns when packaging finishes, so the tool reports the result
directly instead of subscribing to a completion event.
