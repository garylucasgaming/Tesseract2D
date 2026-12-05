# 14 — TODO: Alpha v1 (Archived)

**Status:** `Archived` — Alpha v1 was realized 2026-12-04 when the final gate, the Build button fix smoke test (`A41`), was author-accepted. The full queue (`A0`–`A41`) is closed below. The active queue is now the B-series in [15-beta-todo.md](../15-beta-todo.md) — the Alpha v1 → Beta v1 queue. WinForms is frozen; DesktopGL is the sole Alpha target. Historical verification used `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `npm.cmd run build` (do not hardcode transient test totals).

## Archived

- [x] A41 — Build button fix smoke test — accepted 2026-12-04; the editor Build button published and launched a scratch DesktopGL project outside the editor (frontend `Build` tool + `Editor.Backend/Builds/`).

## Completed & Archived Summary

- **Foundation (`A0`–`A3.3`):** Manifest v1 + `ProjectLayout`, host-owned additive `SceneManager`, Photino/DesktopGL shell + typed command/event bridge + dirty/undo transactions, flat `SceneHierarchyDto`, `PropertySchemaService` (`property.*`), 12 validated built-in tool manifests.
- **Tool Closeout (`A4`–`A13`, `A18`–`A20`):** Play/pause/stop (`simulation.*`), card Inspector + `GameEvent` cascade (`component.*`), hierarchy CRUD + reorder (`entity.*`), `DatabaseViewer` (`database.*`), `Tilemap` + 3-term paint gate (`map.*`), `Assets` + `files.import`/preview/reveal (`files.*`, `assets.*`), `Console` + FPS (`log.replay`), `Input Actions` (`input.*`), gameplay input (`InputActionComponent`), QoL z-order/Preferences fixes, docs audit.
- **QoL & Runtime (`A21`–`A40`):** Inspector readability, `files.preview` (256 KB cap), 6 C# templates + `Scripts` tool, `Managers & Systems` (`lifecycle.*`), `assets.navigate`, `project.openCode`, collectible ALC hot-reload + 1s watcher + auto-rebuild stale DLL (`A29`/`A34`), named-pipe AI bridge (`t2d-editor-ai-bridge`), `SpriteEditor` auto-fill, `GameCamera` FOV gizmo, 11 Hz live transform patch, viewport window tracking, `Engine.Desktop.Host` standalone runner (`A39`), and synchronous DesktopGL packaging via `build.run` (`A40`; scratch publish check folds into `A41`).
- **Alpha Exit Queue (`A14`–`A17`, accepted 2026-12-04):** 2D subsystem + tool baseline (Prefabs, Animation, Runtime Camera, Audio, `Vector3`/`Vector4`/`List<int>` serialization), viewport aspect-ratio letterbox (`TargetWidth`/`TargetHeight` + `ViewportLayout.Fit`), SpriteEditor slicer + `.sprsheet` runtime, and the ECS query planner (public query API unchanged; `Or`/`Not` still linear-scan).
- **Content Gate (`A12`, accepted 2026-12-01):** Dev-branch add→XNB→play round trip and open→edit→save→reopen→play verified. Residual background-viewport vs main-thread command concurrency check accepted 2026-12-04 with A14–A17.

## Deferred to Beta

Pause rework with pause-preserving audio · richer animation/particles/synth tools · AI bridge auth/MCP wrapper · prefab viewer & font tool · real docking & WebView `EyeDropper` · extra debug overlays & mobile/Web cleanup · CSV databases, mod folder, serialization rewrite, 3D/networking/Lua/Vulkan/localization.

## See also

[00-status-and-scope.md](../00-status-and-scope.md) · [10-known-issues.md](../10-known-issues.md) · [13-refactor-todo.md](../13-refactor-todo.md) · [15-beta-todo.md](../15-beta-todo.md) · [11-health-todo.md](11-health-todo.md)
