# Build tool (built-in)

Packages the open project from the editor. **Build** in the EDITOR actions strip
opens this window (it is also on the `Window/Build` menu). Copy this folder with
its `tool.json` into a project's `Tools/` directory and change `id` and `title`
to make a project-local variant.

## Behavior

- **Targets**: `build.targets.list` reports the accepted targets and whether the
  open project's manifest includes their platform. Alpha ships DesktopGL only;
  it needs the manifest's `Desktop` platform.
- **Run Build (async)**: the package button starts a build job with
  `build.jobs.start { kind: "package", target }` and returns immediately; the
  backend runs the shared editor content build, then publishes the generated
  `Source/<Name>.Desktop` project with `dotnet publish` into `Build/desktopgl`
  on a background task. The package contains `<Name>.Desktop.exe`, its
  dependencies, and the gameplay assembly. Only one job runs at a time: a
  second start while one is running fails with a busy message.
- **Progress**: while a job runs, `BuildJobUpdated` events carry its stage
  (`queued`, `content`, `publish`); `BuildJobCompleted` carries the outcome
  (`state`: `completed`, `failed`, or `cancelled`, plus `success`, `message`,
  the package paths, and the output log tail). `build.jobs.status` reports the
  running or last job by id, and `build.jobs.cancel` cancels the running job
  (the publish process is killed with its process tree). The window shows the
  publish log tail on failure and the executable path on success. The success
  path is a button: it calls `build.reveal`, which re-derives the package path
  from the open project and target id and reveals it in File Explorer
  (selecting the exe, or opening `Build/<target>` if no exe was produced).
- `build.run` stays available as the synchronous packaging path (used by the AI
  bridge); the tool body rides the job flow. Building writes only under
  `Build/`; it does not touch the scene, undo stack, or dirty flag.

## Commands used

- `build.jobs.start` — start one package build job; returns the job id.
- `build.jobs.status` — state/stage of the running or last job.
- `build.jobs.cancel` — cancel the running job.
- `build.targets.list` — accepted targets plus per-project availability.
- `build.run` — synchronous content build + `dotnet publish` for one target.
- `build.reveal` — reveal the packaged exe in File Explorer.

## Events

- `BuildJobUpdated` — build-job progress: `{ jobId, kind, state, stage, target }`.
- `BuildJobCompleted` — build-job outcome: `{ jobId, kind, state, stage, target,
  success, message, executablePath, outputDirectory, assemblyPath, outputLog }`.
