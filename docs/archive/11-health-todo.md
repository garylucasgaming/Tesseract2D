# Archive — Engine Health TODO

**Status:** archived and historical. This pass is complete; it must not gain active work. Keep it only as a record of what the hardening phases covered and where their leftovers went.

This was a prioritized, dependency-ordered hardening list for the engine as it stood during that pass — not a feature list. Items traced to verified issues in [10-known-issues.md](../10-known-issues.md) and gaps in [00-status-and-scope.md](../00-status-and-scope.md). Canonical current status is [00-status-and-scope.md](../00-status-and-scope.md); the Alpha queue this pass fed is archived at [14-alpha-todo.md](14-alpha-todo.md).

## Phase summary

- **P0 — quick wins (completed):** low-risk fixes — manifest creation/path handling, template lookup, converter filenames, `Guid` guards, fixed-step accumulator, scene ordering, SDK pin, solution metadata, `MockGame` sentinel documentation.
- **P1 — core correctness (completed):** focused `Engine.Tests` + portable `Fonts` fixture, system-cache eviction, one type resolver, enable-flag semantics, `Has<T>`/`HasComponent<T>` split decision, serialization versioning/strict mode, `AddChild` registration, map tile-data round-trip, scene initialization, physics sync.
- **P2 — decoupling (P2-1…P2-5 completed; P2-6/P2-7 deferred):** injectable `IEngineContext`/`SessionGlobals`, explicit database injection, runtime-created entity flag, per-session globals, shared `GameHost` frame loop. Commands/dirty state and unified inspector metadata moved to the new host.
- **P3 — infrastructure (P3-1…P3-3 completed; P3-5/P3-6 out of pass):** CI for maintained DesktopGL targets, canonical script paths, hot-reload-requires-scene-reload policy. Platform stubs and content-config drift were deferred.

## Destination map

| Archived item | Current destination |
|---|---|
| P0-1…P0-10 | Completed; recorded in git history |
| P1-1, P1-1b | `Engine.Tests` + `Engine.Tests/TestContent/Fonts/` (see the suite) |
| P1-2…P1-9 | Completed in engine/ECS/serialization |
| P1-10 physics sync | Completed; collision-callback signature deferred — now BF8 in [15-beta-todo.md](15-beta-todo.md) |
| P2-1…P2-5 | Completed; now engine runtime (`Engine/Runtime/EngineContext.cs`, `GameHost.cs`, `SessionGlobals.cs`) |
| P2-6 commands/dirty state | Alpha command surface + dirty work (see [14-alpha-todo.md](14-alpha-todo.md)) |
| P2-7 inspector metadata | Alpha property-schema work / React Inspector (see [14-alpha-todo.md](14-alpha-todo.md)) |
| P3-1…P3-3 | Completed; CI, `ProjectPaths`, host reload policy |
| P3-5 platform stubs | Tracked in [00-status-and-scope.md](../00-status-and-scope.md) |
| P3-6 content drift | Validate against the dev-branch pipeline first — [09-build-and-content.md](../09-build-and-content.md) |

## Standing constraints from this pass

- Do not break the author's working editor/content workflow; confirm against the dev-branch pipeline before touching content paths, `.mgcb`, or `MockGame` ([09-build-and-content.md](../09-build-and-content.md)).
- Manual integration uses the author's projects under `D:\GameDevelopment\TestFolderEngine\TestProject\`; the portable `Engine.Tests/TestContent/Fonts/` fixture covers serializer tests without local disk dependence.
- WinForms stays frozen; new editor behavior belongs to the Photino/React host ([08-react-editor-boundary.md](../08-react-editor-boundary.md)).

## See also

- [00-status-and-scope.md](../00-status-and-scope.md) — canonical maturity/status
- [14-alpha-todo.md](14-alpha-todo.md) — archived Alpha v1 queue
- [15-beta-todo.md](15-beta-todo.md) — closed Beta v1 queue (archived 2026-12-13; P1-10 callback deferral now BF8; former refactor backlog consolidated there and cleared)
- [10-known-issues.md](../10-known-issues.md) — original issue source
- [15-beta-todo.md](15-beta-todo.md) — target features and scope decisions
