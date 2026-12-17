# Agent runbook: launching the Tesseract2D editor and driving it with `t2d`

Verified end-to-end on this machine (2026-12-14, Debug build). Follow it verbatim.
For AI-bridge background see `docs/22-agent-mcp-tools.md` §3–§5; for build context
see `docs/09-build-and-content.md`.

**Hard rule:** never touch `GISM/` or `D:\GameDevelopment\TestFolderEngine\TestProject\`.
Use a scratch folder (e.g. `D:\Temp\opencode\<task>\`) for test projects.

Paths below assume the repo root `D:\GameDevelopment\Tesseract2D`. Keep quotes
around paths with spaces. PowerShell note: `t2d` writes diagnostics to **stderr**
data to stdout — in PowerShell stderr renders as noisy red `NativeCommandError`
lines but is harmless; exit codes (`0` ok, `1` bad args, `2` bridge unreachable,
`3` command failed) are the reliable signal (`T2D.Cli/README.md`).

## 1. Build (editor host + CLI)

Never build the full solution (missing .NET 9 mobile workloads). Build these two:

```powershell
dotnet build Engine.Frontend/Engine.Frontend.csproj -v q --nologo --no-restore
dotnet build T2D.Cli/T2D.Cli.csproj           -v q --nologo --no-restore
```

Products (Debug):

- Editor: `Engine.Frontend\bin\Debug\net8.0-windows\Engine.Frontend.exe`
- CLI:    `T2D.Cli\bin\Debug\net8.0\T2D.Cli.exe` (the editor output folder also
  carries a copy of `T2D.Cli.exe`; either works)

Verified: both build clean (warnings only, 0 errors).

## 2. Launch the editor

```powershell
Start-Process 'D:\GameDevelopment\Tesseract2D\Engine.Frontend\bin\Debug\net8.0-windows\Engine.Frontend.exe'
```

- **The editor takes NO project argument.** `Engine.Frontend/Program.cs` `Main`
  has no args; `--project` (`Engine/Runtime/DesktopLaunchOptions.cs:15`) belongs
  to the `Engine.Desktop` game host only. The editor opens a **launcher window**;
  the project is chosen via the launcher UI or over the pipe (§3).
- The AI bridge starts during editor startup, before/at the launcher
  (`Engine.Frontend/Host/EditorBackendHost.cs:253`, `Editor.Backend/Ai/AiCommandHost.cs`),
  on the default AI-bridge pipe `t2d-editor-ai-bridge` (override per instance
  with `T2D_AI_PIPE`, §8). It does **not** wait for a project.
- Do **not** set `T2D_DISABLE_AI_BRIDGE=1` for the editor process (§6).
- First launch can take ~10 s; warm start is faster.

## 3. Readiness check

```powershell
& D:\GameDevelopment\Tesseract2D\T2D.Cli\bin\Debug\net8.0\T2D.Cli.exe doctor
```

Exit codes and what they mean (verified):

| Exit | Doctor says | Meaning |
|---|---|---|
| 2 | `FAIL - No editor AI bridge is listening on the pipe 't2d-editor-ai-bridge'` | Editor not running (yet) or crashed — keep polling or go to §6 |
| 2 | `FAIL - The editor AI bridge is disabled: T2D_DISABLE_AI_BRIDGE=1 ...` | Env var opt-out is active (§6) |
| 3 | `pipe: CONNECTED` + `project : NOT OPEN` | Bridge healthy, no project open → open one (§4) |
| 0 | `PASS - editor bridge is healthy` | Ready; agent can act |

Verified readiness transcript (after launch, before opening a project):

```
[doctor] pipe     : CONNECTED (t2d-editor-ai-bridge)
[doctor] describe : OK (233 commands registered)
[doctor] project  : NOT OPEN (CommandFailed: No project is open.)
[doctor] FAIL - the bridge answers, but no project is open in the editor.   (exit 3)
```

## 4. Open or create the project (verified)

Passing JSON inline works, but use `--file` for anything quote-heavy
(`dispatch --file <path>`; doctor prints this hint on every run).

Create a NEW project (creates the folder and opens it):

```powershell
# D:\Temp\opencode\runbook-scratch\create.json
# {"parentDirectory": "D:\\Temp\\opencode\\runbook-scratch\\parent", "projectName": "RunbookScratch"}
t2d dispatch project.create --file create.json        # exit 0
```

Open an EXISTING project (verified on relaunch):

```powershell
# D:\Temp\opencode\runbook-scratch\open.json
# {"rootPath": "D:\\Temp\\opencode\\runbook-scratch\\parent\\RunbookScratch"}
t2d dispatch project.open --file open.json            # exit 0, returns rootPath/name/startupScenePath
```

Both return a JSON object ending in `... "targetPlatforms": ["Desktop"] }` and
leave the project open. After either, `t2d doctor` exits 0.

Input schemas: `t2d describe project` (ids: `project.open`, `project.create`,
`project.close`, `project.manifest.get`, …); full surface: `t2d manifest`
(writes `t2d-command-manifest.json`; verified: "wrote 233 commands").

## 5. Verified minimal agent session

All commands run against the scratch project; expected outputs abbreviated:

```
t2d doctor                                → PASS - editor bridge is healthy (exit 0)
t2d describe scene                        → id list, e.g. "scene.list  List Scenes  read" (9 of 233)
t2d dispatch scene.list
  → { "rootPath": "...\\RunbookScratch", "activeScenePath": "Content/Assets/Scenes/Main.scene",
      "scenes": [ { "name": "Main", "path": "Content/Assets/Scenes/Main.scene" } ] }   (exit 0)
t2d dispatch project.manifest.get
  → { "projectName": "RunbookScratch", "startupScene": "Main", "rendering": {...}, ... } (exit 0)
t2d dispatch viewport.screenshot
  → { "ok": true, "path": "D:\\Temp\\tmp\\Tesseract2D\\screenshots\\viewport-<stamp>.png",
      "byteLength": 42609, "width": 1424, "height": 703, "issue": null }               (exit 0)
```

- `viewport.screenshot` writes a PNG to the OS temp dir and returns only the
  path/size/actual dimensions (`Engine.Frontend/Host/ViewportScreenshotCommands.cs:17`).
  It needs the viewport pumping; when it is not, the result carries an `issue`
  string instead of `path`. Optional input: `{ "scale": 0.1..1.0, "includeThumbnail": true }`.
- For mutating commands the same `dispatch` shape applies
  (`t2d dispatch <commandId> '<json>'`); unknown ids get close-match suggestions.
- Requires an open project: any dispatch without one fails ("No project is open").

## 6. Shutdown + verification (verified)

There is **no app-quit command** in the catalog (checked `t2d describe ''` for
quit/exit/shutdown/close — only `project.close` / `tools.close` exist). Clean
shutdown is therefore:

```powershell
# optional but recommended: flush/close the open project first
t2d dispatch project.close '{}'                # exit 0 → doctor drops to exit 3 (bridge up, no project)

# close the editor window gracefully (taskkill WITHOUT /F posts WM_CLOSE)
$p = Get-Process Engine.Frontend -ErrorAction SilentlyContinue
taskkill /PID $p.Id                            # "SUCCESS: Sent termination signal..."
Start-Sleep -Seconds 6                         # process exits (verified alive=False)

# confirm the pipe is gone
t2d doctor                                     # exit 2, "No editor AI bridge is listening"
```

If the process survives `taskkill`, `Stop-Process -Id $p.Id` is the hard
fallback (skips graceful close; acceptable for scratch sessions).

## 7. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `doctor` exit 2, "No editor AI bridge is listening" | Editor not started, still launching (wait ~15 s), or crashed. Check the process: `Get-Process Engine.Frontend`. |
| `doctor` exit 2, "The editor AI bridge is disabled: T2D_DISABLE_AI_BRIDGE=1 is set for the editor process" | The editor was launched with the opt-out env var. Remove it and relaunch. Verified message. |
| Stale pipe / ghost failure after a crash | The listener is per-process; once `Get-Process Engine.Frontend` shows nothing, the pipe cannot linger — `doctor` exit 2 simply means relaunch the editor. |
| `doctor` exit 3 (pipe CONNECTED, project NOT OPEN) | Normal pre-open state; run `project.open` / `project.create` (§4). |
| Dispatch fails "No project is open" | Same as above. |
| `describe`/`doctor` look like errors in PowerShell | stderr diagnostics, not failures. Trust exit codes; use `2>$null` to silence. |
| Launcher window is open, no editor shell | That is the normal first screen; the pipe still works — open the project via §4 and the shell activates. |
| `viewport.screenshot` returns `issue` instead of `path` | Viewport not pumping (e.g. before activation or during sim-swap). Retry after `project.open`. |
| `viewport.screenshot` times out on a freshly launched instance | **Not caused by a hidden window** (refuted live 2026-12-14): both §8 launch variants capture fine — the wrapper's `-WindowStyle Hidden` hides only the intermediate PowerShell, and even `Start-Process Engine.Frontend.exe -WindowStyle Hidden` (main window handle 0, never shown) still returned a real PNG. Suspect editor churn instead: right after launch the bridge can briefly stop answering (`doctor` exit 2 seconds after an exit 3) while the host relaunches. Re-run `doctor` until it answers twice in a row, then retry the capture. |

## 8. Parallel multi-editor use

`T2D_AI_PIPE` lets several editor instances run side by side, each on its own
pipe (source support: `Editor.Backend/Ai/AiCommandHost.cs:34` + `T2D.Cli/PipeClient.cs:26`,
both read it via `ResolvePipeName()`; doctor and every CLI verb honor it).
Per extra instance:

```powershell
$env:T2D_AI_PIPE = 't2d-editor-ai-bridge-<unique>'   # set for BOTH the editor launch and every CLI call targeting it
```

Set the same variable for the CLI session that targets that instance (leave it
unset for the default pipe `t2d-editor-ai-bridge`). If you use the MCP server
(`t2d serve-mcp`), set `T2D_AI_PIPE` **before** launching it — the server pins
the pipe name at startup and will not follow later changes.

**Verified custom-pipe flow** (freshly built editor + CLI, 2026-12-14): the
editor honors `T2D_AI_PIPE` from its own environment; because a plain
`Start-Process` inherits the caller's env only reliably when launched through
an intermediate PowerShell, the working launch pattern is:

```powershell
Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile','-Command',
  '$env:T2D_AI_PIPE=''t2d-test-pipe-1''; & ''D:\GameDevelopment\Tesseract2D\Engine.Frontend\bin\Debug\net8.0-windows\Engine.Frontend.exe'''
```

With `$env:T2D_AI_PIPE='t2d-test-pipe-1'` in the CLI scope: `t2d doctor` →
`pipe : CONNECTED (t2d-test-pipe-1)` (exit 3 pre-open), then `project.create`,
`project.open`, `scene.list`, and a passing `t2d doctor` all exit 0. Negative
checks: with the variable **unset**, `t2d doctor` does NOT reach the custom-pipe
editor (exit 2, "no bridge on `t2d-editor-ai-bridge`"); with the variable set
but the editor closed, doctor is likewise exit 2 naming the custom pipe.
Shutdown is the normal flow (§6): `project.close` → `taskkill /PID` without
`/F` → doctor exit 2.

On the default pipe, two instances CAN run side by side (verified: both stay
alive, `doctor` still CONNECTED, dispatches succeed) — but there is no way to
choose which instance answers, so results are ambiguous; use distinct pipe
names instead.

**Screenshot + hidden windows (verified 2026-12-14):** the `-WindowStyle Hidden`
in the launch pattern above applies to the *intermediate PowerShell*, never to
the editor, and is screenshot-safe: `project.create` → `viewport.screenshot`
through the pipe returned a real PNG. The editor exe itself launched hidden
(`Start-Process Engine.Frontend.exe -WindowStyle Hidden` from an env-carrying
intermediate, main window handle 0) is *also* screenshot-safe — the capture
came back identical while the window was never shown. A hidden window does not
stop the pump, so `preview-timeout` failures have some other cause (see
troubleshooting §7).

Doctor exit-code semantics (also §3): `0` ready · `2` no bridge listening ·
`3` bridge up but no project open. Graceful shutdown (§6): there is no
`app.quit` command; use optional `project.close` then `taskkill /PID` **without
`/F`** (posts WM_CLOSE), confirmed by `t2d doctor` returning to exit 2.

## 9. Bulk data & editor lifecycle (verified 2026-12-15, template 25 build)

**Bulk data goes through files, not command payloads.** For tilemap cell fills,
database rows, scene hierarchies and property blobs, edit the YAML/asset files
directly (scene `.scene`, map sidecar `.yaml`, `.database`, `.sprsheet`,
scripts) and keep the formats exactly as the editor writes them — round-trip
one small edit through the editor before a big one. Formats worth knowing:
scene transforms save positions into `X/Y` (WorldPosition) with
`XOffset/YOffset: 0` — authoring the position into `XOffset/YOffset` instead
spawns physics bodies at world (0,0); `List<Vector2>` members (e.g.
`PathFollowerComponent.Waypoints`) round-trip as a list of `{X, Y}` maps;
entity-ref members serialize as `{ $ref: Engine.Core.ECS.GameObject, Id: <guid> }`.

**Re-attaching the editor after direct file edits has a trap:** the editor
keeps the active scene in memory and **auto-saves it over direct file edits**
on `scene.reload`, `simulation.stop` and scene switches — a reload with the
scene active re-saves the stale in-memory copy over the file you just wrote.
The safe sequence is `project.close` → edit files → `project.open` (fresh load
from disk). If the scene must stay active, `scene.reload` immediately after the
edit and re-verify the file's timestamp afterwards.

**The content build cache does not invalidate for out-of-editor edits**
(backlog N1b): after direct asset edits, delete
`Content/Assets/obj/Content/cache.yaml` before `build.jobs.start`
(kind `content`), or Bin keeps serving stale assets. Verify freshness by
comparing `Content/Bin` timestamps against the source files.

**Keep live editor sessions short.** Restart the editor between major phases
(e.g. after each level's authoring pass): `project.close` → graceful
`taskkill /PID <pid>` (no `/F`, only PIDs you started) → relaunch via §8 →
`doctor` until it answers twice. Never leave an editor running through a long
file-editing phase — the in-memory scene state silently diverges from disk
(see the auto-save trap above) and a crashed session loses that state.

**Headless verification beats screenshot loops for behavior.** Screenshots
cannot assert physics, flow or input; write the checks as xunit tests against
`GameHost.RunFrames` with a scripted input source (see
`Engine.Tests/PlatformerTemplateTests.cs`): scenes must be loaded through
`host.LoadScene(path, database)` (static `SceneSerializer.LoadScene` returns an
unregistered scene the host never ticks), and `AnimationSystem` needs a
`SheetResolver` injected because no `ContentManager` exists under
`NullFrameRenderer` (`Spritesheet.TryLoad` + PNG-header `ConfigureGrid`).
