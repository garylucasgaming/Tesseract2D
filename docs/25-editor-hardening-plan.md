# 25 — Editor Frontend/Backend Hardening Plan

Status: **Plan (not implemented)**. Opened 2026-12-16 after a read-only static audit of the React/Photino frontend and .NET editor backend. The findings below were confirmed against source, but runtime frequency and performance impact were not measured. Line anchors are navigation aids: locate the named symbol again before editing.

## 1. Execution contract

- Prioritize data loss, wrong-target writes, false-success builds, and lifecycle races before optimization. Do not turn this into a frontend rewrite or a broad backend refactor.
- Execute **one unchecked item per session**. Write a focused failing regression test first where practical, make the smallest fix, run the listed verification, and report the exact result.
- Read [../AGENTS.md](../AGENTS.md), [08-react-editor-boundary.md](08-react-editor-boundary.md), and the affected source before work. Use [09-build-and-content.md](09-build-and-content.md) for build tasks and [00-status-and-scope.md](00-status-and-scope.md) as the canonical implementation-status source.
- Do not touch `GISM/`, add `Engine.Core` → editor dependencies, add WinForms features, wire `MockGame`, expand beyond 2D/DesktopGL scope, or modify archived queues.
- Use temporary/scratch roots for destructive tests. Never run path, delete, package, or round-trip tests against real saved projects.
- Existing frontend SSR and source-contract tests do not execute browser effects. Timing fixes require behavior-level tests, not only source-text assertions.
- Paths are repository-relative unless stated otherwise. In frontend items, bare component names are under `Engine.Frontend/frontend/src/components/`; paths starting `frontend/` are relative to `Engine.Frontend/`.
- Do not run independent agents on items that edit the same file. Do not update this plan or other docs after implementation unless the user requests doc sync.

## 2. Phase 1 — Data safety and build integrity

### [ ] A1 — Block save/play for degraded scenes

Status: Not started. Done when a scene with unresolved skipped components cannot be saved or played and its canonical file remains unchanged.
- Source: `Editor.Backend/Scenes/EditorSceneSession.cs:568-607,945-968`; `Editor.Backend/Scenes/SceneCommands.cs:47-63`. Check `HasUnresolvedComponentRecoveries` in `SaveScene`; let `Play` fail before changing the file or simulation mode.
- Tests: extend scene/gameplay-script tests with an unknown-component recovery; assert structured `scene.save`/`simulation.play` failure, a readable reload-scripts message, and byte-for-byte scene preservation.

### [ ] A2 — Enforce project containment and reparse-point safety

Status: Not started. Done when JuiceFX, Mixer, scene IO, and package copying reject escapes and cannot recurse through links.
- Source: `Editor.Backend/Shaders/JuiceFxShaderService.cs:402-450`; `Editor.Backend/Audio/MixerToolService.cs:61-77`; `Editor.Backend/Scenes/SceneCatalog.cs:65-69`; `Editor.Backend/Scenes/EditorSceneSession.cs:1829-1838`; `Editor.Backend/Builds/ProjectBuildService.cs:686-716`. Extract the proven file-command guards into an internal backend resolver; reject rooted paths, post-canonicalization escapes, and parent/final reparse points.
- Tests: table-drive absolute paths, `../`, and parent junctions for each domain; assert external sentinels are unchanged. Add Windows junction-cycle and external-content copy tests using only temporary roots.

### [ ] A3 — Propagate content-build failure to consumers

Status: Not started. Done when asset exceptions or nonzero builder failures fault packaging and shader reload instead of producing success.
- Source: `Editor.Backend/Content/EditorContentBuildService.cs:94-126`; `Editor.Backend/Builds/ProjectBuildService.cs:308-374,407-471`; `Editor.Backend/Shaders/ShaderReloadService.cs:44-53`. Preserve failure isolation in the project-open host path.
- Tests: inject throwing and `FailedToBuild` builders; assert publish is not attempted, shader components are not reloaded, no success event/result is emitted, and project-open shell notification still occurs.

### [ ] A4 — Coordinate every build entry point and project close/delete

Status: Not started. Done when package, script, content, synchronous, async, and hot-reload builds cannot overlap for one project or outlive its close/delete.
- Source: `Editor.Backend/Builds/BuildJobService.cs:104-158`; `Editor.Backend/Builds/BuildCommands.cs:63-87`; `Editor.Backend/Builds/ProjectBuildService.cs:314-335,413-435`; `Editor.Backend/Scripts/GameplayScriptService.cs:417-450`. Introduce shared per-project coordination and either cancel+await jobs on close/delete or reject those operations while active.
- Tests: use gated fake runners to overlap `build.run`, `build.jobs.start`, and script reload; assert serialization. Close/delete during a gated job and prove cancellation/await completes before any later output write.

### [ ] A5 — Protect play-state restoration and reload dirty state

Status: Not started. Done when navigation/file operations cannot invalidate Stop's baseline and a successful scene reload is clean.
- Source: `Editor.Backend/Scenes/SceneCommands.cs:65-115`; `Editor.Backend/Projects/ProjectCommands.cs:34-40`; `Editor.Backend/Files/ProjectFileCommands.cs:302-395`; `Editor.Backend/Scenes/EditorSceneSession.cs:1002-1041,1670-1693`. Block host replacement and active-scene rename/delete while playing; restore `_snapshotPath` when cross-scene navigation is intentionally supported.
- Tests: attempt scene activation, project open, and active-scene rename/delete during play; assert rejection and successful Stop restoration. Verify reload-after-dirty returns `dirty=false`.

## 3. Phase 2 — Backend lifecycle and edge correctness

### [ ] A6 — Make scene activation failure-atomic

Status: Not started. Done when failed activation cannot corrupt ambient context or report failure after an unannounced successful switch.
- Source: `Editor.Backend/Scenes/EditorSceneSession.cs:202-227,1695-1734`. Restore the previous `EngineContext.Current` on load failure; make last-used-scene persistence best-effort after commit or roll back the host before returning failure.
- Tests: fail parsing after context assignment and assert the old context/host remain current; inject settings-write failure and assert command result, active host, and emitted events agree.

### [ ] A7 — Invalidate context-bound undo entries

Status: Not started. Done when undo cannot mutate a detached map, dirty a different scene/project, or retain obsolete map graphs.
- Source: `Editor.Backend/Session/UndoStack.cs:20-43`; `Editor.Backend/Maps/MapToolService.cs:876-898,970-999`; `Editor.Backend/Scenes/EditorSceneSession.cs:1670-1693`. Prefer scene/map generation keys with pruning; clear undo/redo on host replacement and map deletion where generation tracking is not sufficient.
- Tests: paint, then delete the map or switch scenes/projects; assert undo is unavailable or rejected and the current scene's map/dirty state is untouched.

### [ ] A8 — Serialize settings read-modify-write updates

Status: Not started. Done when concurrent project, scene, icon, hierarchy, and tool-geometry updates cannot erase one another.
- Source: `Editor.Backend/Settings/UserSettingsService.cs:119-200`; `Editor.Backend/Tools/ToolSession.cs:294-312`. Add a semaphore-guarded service-level update operation and route all whole-DTO read-modify-write callers through it; atomic file replacement alone is insufficient.
- Tests: deterministically overlap two updates against the same baseline and assert both fields survive, including a native tool-geometry update.

### [ ] A9 — Give source watchers trailing runs and project-scoped lifetime

Status: Not started. Done when a save burst rebuilds the newest source and closed-project edits dispatch nothing.
- Source: `Engine.Frontend/Host/GameplayScriptWatcher.cs:95-120`; `Engine.Frontend/Host/ShaderSourceWatcher.cs:98-123`; `Engine.Frontend/Host/EditorBackendHost.cs:308-321`. Replace leading-edge-only suppression with trailing debounce or a single-flight worker plus pending-rerun flag; stop both watchers during project reset.
- Tests: fire two edits inside the throttle window and await a trailing rebuild containing the latest state; close/reset the project and assert later filesystem events do not dispatch.

### [ ] A10 — Complete host and close-signal teardown in order

Status: Not started. Done when disposal shuts down the active scene/scripts and `WaitForClose` completes only after shutdown callbacks finish.
- Source: `Engine.Frontend/Host/EditorBackendHost.cs:583-619`; `Editor.Backend/Scenes/EditorSceneSession.cs:150-168`; `Engine.Frontend/Shell/EditorSessionLifetime.cs:27-50`. Clear the scene/unload gameplay resources during host disposal; retain the interlocked close claim but complete `_closed` after callbacks.
- Tests: assert host disposal invokes scene/runtime teardown before log teardown. Add gated-callback tests proving `WaitForClose` remains incomplete while shutdown is blocked, then completes after callback release.

### [ ] A11 — Isolate event-subscriber failures

Status: Not started. Done when one throwing subscriber cannot prevent later delivery or change an already-mutated command's outcome.
- Source: `Editor.Backend/Events/EventBus.cs:13-18`; `Editor.Backend/Commands/CommandDispatcher.cs:252-280`. Invoke subscribers independently, continue delivery, and log/report failures without recursively publishing another event.
- Tests: register throwing and recording subscribers around a mutating command; assert all subscribers run once, the command result reflects the handler, and no recursive event/log loop occurs.

### [ ] A12 — Fix shader-preview resource ownership and render-target restoration

Status: Not started. Done when every parameter texture is owned/disposed correctly and exceptions restore prior render targets; expensive preview work runs off the dispatch thread.
- Source: `Engine.Frontend/Host/ShaderPreviewService.cs:355-440,494-557`; `Engine.Frontend/Host/JuiceFxPreviewCommands.cs:45-80`. Track every texture loaded for a frame, restore bindings in `finally`, and mark the blocking preview command `RunsOnWorker: true` after checking dispatcher semantics.
- Tests: track parameter-texture creation/disposal across repeated previews, throw during rendering to verify binding restoration, and assert worker metadata without a real 15-second wait.

### [ ] A13 — Fix file-import and case-only rename edges

Status: Not started. Done when case-only renames work on Windows and oversized imports are rejected before full decoded allocation.
- Source: `Editor.Backend/Files/ProjectFileCommands.cs:331-388,461-499`. Special-case same-path casing changes (use an intermediate path if required); reject oversized encoded input or decode through a capped stream.
- Tests: cover `foo.txt` → `FOO.txt`, real target collisions, encoded lengths around the 64 MB decoded limit, invalid base64, and no partial destination file after rejection.

### [ ] A14 — Correct command.batch malformed-input behavior

Status: Not started. Done when every invalid entry is counted and present non-object command input is rejected rather than replaced with `{}`.
- Source: `Editor.Backend/Commands/CommandDispatcher.cs:314-320,396-399`. Preserve per-entry structured failures and accurate aggregate counts.
- Tests: cover non-object batch entries, non-object nested `input`, mixed success/failure batches, and the aggregate message; assert invalid entries never execute handlers.

## 4. Phase 3 — Frontend behavior tests and async correctness

### [ ] F0 — Add a DOM/effect-capable frontend test harness

Status: Not started. Done when frontend timing regressions can be reproduced with mounted React components, fake timers, deferred commands, and event injection.
- Source: `Engine.Frontend/frontend/package.json`; `Engine.Frontend/frontend/tools/render-smoke.mjs`; `Engine.Frontend.Tests/*BundleTests.cs`. Add a minimal Vitest+jsdom harness with a controllable mock `bridge.js`; keep existing Node and SSR suites intact and pin compatible development dependencies.
- Tests: prove mount/unmount cleanup, deferred out-of-order responses, fake-timer polling, and `subscribe` event delivery. F1–F9 must use behavior tests for their timing paths; pure helpers may continue using `node:test`.

### [ ] F1 — Correlate bridge requests and settle lost requests

Status: Not started. Done when windows cannot consume each other's responses and lost responses clean up pending state; Launcher can recover from a late target-list result.
- Source: `frontend/src/bridge.js:10,114-133`; `Engine.Frontend/Shell/WindowBroadcaster.cs:26-56`; `frontend/src/components/Launcher.jsx:20-53,121-124`. Add stable per-window identity plus sequence; route results to their origin where practical, and add configurable timeout/abort cleanup rather than a short global build timeout.
- Tests: run two independent bridge contexts with identical clocks/sequences, resolve out of order, and assert correct outputs. Fake a missing result to verify rejection/map cleanup; cover Launcher late success and retry.

### [ ] F2 — Bind Inspector cards to selection and commit current slider values

Status: Not started. Done when old entity cards cannot display/edit under a new selection and keyboard/pointer slider commits use the displayed value.
- Source: `InspectorTool.jsx:1081-1115,1813-1878,2012-2033,2168-2174`. Clear/key cards by entity immediately, disable fields while loading, bind card ownership to entity ID, and pass normalized event values directly to slider commits.
- Tests: defer B's reads after selecting A→B and assert A cannot render or commit to B; cover ArrowRight and final pointer-up, including out-of-order backend echoes.

### [ ] F3 — Make SceneGraph loads, sweeps, writes, and sliders generation-safe

Status: Not started. Done when stale scenes/requests cannot repopulate or overwrite current fields and pending counts always return to zero.
- Source: `SceneGraphTool.jsx:917-925,1138-1149,1682-1772,1823-1872,1945-2001`. Add scene/request generations and per-field edit sequences; skip sweep patches for newer/pending edits, decrement each request in `finally`, and commit slider event values directly.
- Tests: collide node IDs across scenes, resolve loads/sweeps/writes out of order, and assert latest-value wins with no stale resurrection. Complete two overlapping writes both ways and verify controls re-enable.

### [ ] F4 — Reconcile BuildTool completion without relying on passive-ref timing

Status: Not started. Done when completion before/around start/status installation always clears busy and displays the result.
- Source: `frontend/src/components/BuildTool.jsx:25-27,76-127`. Update `jobRef` synchronously when installing a job and reconcile with `build.jobs.status` after start/resume; keep event handling idempotent.
- Tests: emit completion before the passive effect, immediately after start, and immediately after resume; assert no permanently busy state, duplicate result, or stale-job overwrite.

### [ ] F5 — Initialize and invalidate the Assets folder tree correctly

Status: Not started. Done when the default Content view has a populated project tree and mutations refresh every affected expanded cache.
- Source: `AssetsBrowserTool.jsx:110-127,260-330,477-530,573-580`. Populate the root cache during initial loading and invalidate/reload affected expanded directories rather than only the current browser directory.
- Tests: mount with a successful `Content` listing and assert visible root/Content entries; mutate another expanded folder and assert its rows refresh without losing current selection/navigation.

### [ ] F6 — Preserve drafts and preview cleanup across saves

Status: Not started. Done when edits during Project Settings save are not discarded and Preferences clears every unsaved preview, including edits after an earlier save.
- Source: `ProjectSettingsTool.jsx:117-129,247-258`; `PreferencesTool.jsx:108-109,221-284`. Disable the whole form during save or track draft revisions; replace the one-time saved flag with dirty/revision tracking reset appropriately after save.
- Tests: type during a deferred Project Settings save and assert the newer draft survives; save Preferences, edit again, close, and assert `theme.preview.clear` is sent.

### [ ] F7 — Fix ColorPicker cancellation/alpha and numeric focus drafts

Status: Not started. Done when alpha survives SV/hue edits, cancelled captures stay closed, and numeric controls permit intermediate text while focused.
- Source: `ColorPicker.jsx:24-91`; `ChiptuneTool.jsx:96-129`; `EffectSlotEditor.jsx:67-100`. Pass alpha to `hsvToHex`, guard capture/sample responses with generation/cancellation, and activate existing editing state on focus.
- Tests: preserve `#RRGGBBAA` through SV/hue changes, cancel a deferred capture with Escape/close/unmount, and enter empty, minus-sign, decimal, and negative-dB intermediate values before blur commit.

### [ ] F8 — Serialize and sequence ShaderFX/SpriteEditor previews

Status: Not started. Done when only the current preview can apply and ShaderFX has at most one expensive compile in flight with a trailing latest request.
- Source: `ShaderFxTool.jsx:433-490`; `SpriteEditorTool.jsx:92-119,140-168`; reuse the pipeline pattern in `NoiseEditorTool.jsx:251-256,352-421` where it fits. Sequence SpriteEditor requests by texture path and sheet generation.
- Tests: defer multiple ShaderFX compiles and assert one-in-flight plus one trailing latest run; switch texture A→sheet B and resolve A late, asserting B's image, dimensions, grid, and selection remain intact.

### [ ] F9 — Coalesce event refreshes and prevent overlapping pollers

Status: Not started. Done when live log/hierarchy updates are not lost during refresh and slow polls cannot accumulate or apply stale snapshots.
- Source: `ConsoleTool.jsx:46-89`; `HierarchyTool.jsx:276-304`; `ProfilerTool.jsx:48-68`; `TestRunnerTool.jsx:21-49`; `InputActionsTool.jsx:198-224`. Buffer/merge logs by stable identity, add trailing refresh-owed state, and schedule the next poll after settlement or guard+sequence requests.
- Tests: deliver live entries during replay and hierarchy events during refresh; defer consecutive polls, resolve them out of order, and assert no overlap, stale status, lost update, or post-unmount scheduling.

## 5. Phase 4 — Measured optimizations (after correctness)

### [ ] P1 — Precompute curve-preview evaluation data

Status: Not started. Done when preview sampling no longer sorts keys or recomputes global tangents per sample and output remains numerically equivalent.
- Source: `frontend/src/components/CurveEditorTool.jsx:155-166`; `frontend/src/curveMath.js:6-27`. Precompute sorted keys/tangents once per edit and use segment-local or binary-search evaluation for samples.
- Tests: differential-test old/new evaluation across linear, smooth, monotone, duplicate-time, and boundary inputs; record before/after drag-sampling time and allocations for representative large curves.

### [ ] P2 — Isolate animation clocks to visible active previews

Status: Not started. Done when collapsed/inactive previews do not rerender complex tools and active previews retain their current visual timing.
- Source: `AnimationTreeTool.jsx:238,293-297`; `TilemapTool.jsx:444-454,1035,1388-1405`. Move clocks into small memoized preview components and stop non-looping/invisible animation clocks.
- Tests: count renders while collapsed, inactive, non-looping-complete, and unmounted; compare active frame sequences and record render counts before/after.

### [ ] P3 — Cache property reflection metadata without pinning script ALCs

Status: Not started. Done when property set/get avoids repeated member/attribute scans and script unload/reload still exposes exactly the new metadata.
- Source: `Editor.Backend/Properties/PropertySchemaService.cs:323-374`; `Editor.Backend/Properties/PropertyCommands.cs:82-96`. Cache field/member metadata using `ConditionalWeakTable` or explicit script-reload invalidation; do not introduce a strong static type/assembly reference.
- Tests: verify cache hits and identical behavior for fields/properties/attributes, then unload and reload a collectible gameplay assembly. Benchmark representative property set/get bursts before/after.

### [ ] P4 — Buffer AI JSON-lines input and enforce a UTF-8 byte cap

Status: Not started. Done when large/multibyte input no longer causes one async read per character and oversized requests fail predictably.
- Source: `Editor.Backend/Ai/AiCommandHost.cs:189-215`. Use buffered reads, count encoded bytes rather than UTF-16 characters, and return a structured oversized-request error where the protocol permits.
- Tests: cover multibyte UTF-8, fragmented lines, multiple lines per buffer, exact/over-limit requests, malformed JSON after rejection, and connection cleanup; benchmark long-line reads before/after.

## 6. Console-window report — explicitly not a runtime work item

The reported observation was: Visual Studio and a friend's executable launch sometimes left a command-prompt window, **but the editor process had exited and the terminal was back at a prompt**. That is parent-terminal lifetime, not evidence of a leaked editor process.

- `Engine.Frontend/Engine.Frontend.csproj:4` is `WinExe`; installer shortcuts target the executable directly (`scripts/installer/Tesseract2D-Editor.iss:50-58`). Launching through a terminal/`dotnet run` normally leaves that terminal open.
- Do **not** add `Environment.Exit`, kill parent shells, or change managed shutdown for this observation. Users who do not want a terminal should launch the direct executable/installer shortcut.
- Reopen shutdown diagnosis only if a repro shows `Engine.Frontend.exe` itself still alive; then record launch method, process tree, and the last lifecycle entries under `%LOCALAPPDATA%\Tesseract2D\logs`. A10 is a separate source-confirmed ordering defect, not an explanation for the terminal-only report.

## 7. Verification gate

1. Run focused new tests first, then `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --no-restore --nologo -v q` and `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --no-restore --nologo -v q` for affected areas.
2. From `Engine.Frontend/frontend`, run every existing `tools/*.test.mjs`, the F0 behavior suite, and `npm.cmd run build` (including SSR smoke). Do not treat source-contract assertions as behavioral proof.
3. Run Windows-only junction, case-only rename, native close, and GPU checks in scratch environments where applicable; document any skipped platform check explicitly.
4. After all enabled items land, run `./scripts/build.ps1 -Configuration Debug`. For P-items, include before/after measurements and a correctness comparison; do not claim optimization from code shape alone.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [agent-editor-runbook.md](agent-editor-runbook.md)
