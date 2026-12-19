# 00 — Status & Scope

**Status:** `Working` (core ECS/runtime, shared host, manifest config, additive scenes, DesktopGL boot/content/scripts, Windows DesktopGL packaging via editor `Build` tool, databases) · `Partial` (content pipeline, React parity: 25 tools, live viewport, Viewport Tools bar, selection gizmos, tile painting, staged ECS gating, two GUI regressions open) · `Stub` (iOS/Android/`Engine.Gameplay`) · `Experimental` (Multiplatform/Web, React shell foundation) · `Unused/WIP` (`GISM`, `AssetPathProvider`). The WinForms editor was removed 2026-12-11 (BF32, Phase 11); the Photino/React host is the sole editor (its predecessor is archived at [archive/07-editor-internals.md](archive/07-editor-internals.md)).

**Alpha State:** `A12` content gate accepted 2026-12-01; `A14`–`A17` (2D subsystem/tool baseline, aspect-ratio letterbox, sprite slicer, query planner) author-accepted 2026-12-04; the final `A41` Build button smoke test accepted 2026-12-04 — **Alpha v1 is realized.** **Alpha v1 is not released.** Archived Alpha queue: [archive/14-alpha-todo.md](archive/14-alpha-todo.md); Beta v1 queue closed 2026-12-13 (residue cleared) and archived: [archive/15-beta-todo.md](archive/15-beta-todo.md).

**Hard Scope & Rules:**
- **2D DesktopGL only at Alpha;** 3D is deferred past Full Release.
- **WinForms editor (`Editor/`) removed 2026-12-11 (BF32)** — archived behavioral reference at [archive/07-editor-internals.md](archive/07-editor-internals.md); never resurrect WinForms UI.
- **React host (`Engine.Frontend` + `Editor.Backend`)** is the active editor successor; editing commands are rejected while playing (`Editor.Backend/Commands/CommandDispatcher.cs:56-62`).
- **Build & Test:** Run `./scripts/build.ps1` (9 projects, 3 of them xUnit suites, pinned by `global.json` to `.NET 8.0.428`; `.github/workflows/ci.yml:7-29`). Mobile projects use nested `.NET 9` pins.

## 1. Status Badges & Subsystem Reality

Badges: `Working` (functional in active path) · `Partial` (works with caveats/missing edges) · `Stub` (template/`TODO` only) · `Experimental` (isolated prototype) · `Unused/WIP` (inert/unreferenced).

| Area | Status | Current Reality & Anchors |
|---|---|---|
| ECS Object Model | `Working` | `GameObject.cs:99-124, 170-250`, `GameScene.cs:80-137`. Component auto-enable, hierarchy registration, and idempotent `FinalizeInitialization()` normalized. |
| Queries | `Working` | Fluent `Query` (`Engine/ECS/Query.cs:9-105`). A17 planner indexes `Has<T>` and `And-of-Has` from buckets; `Or`/`Not` scan (`EntityManager.cs:214-312`). |
| Systems & Managers | `Partial` | `SystemsManager` runs 23 built-ins (ctor) and reconciles warm caches in the `OnEntityChanged` dispatch (`SystemsManager.cs:73-249, 588-600`). `GameManager.IsPersistent` is inert (`Engine/Runtime/GameManager.cs:15`). |
| Frame Flow & Context | `Working` | `GameHost` owns input, managers, active scenes, fixed tick, and render (`GameHost.cs:348-376`); it owns the `GameSpace` and assigns `Space.ActiveScene` at activation (`GameHost.cs:76, 776-777`). `IEngineContext`/`SessionGlobals` carry per-session state (`EngineContext.cs:13-93`, `SessionGlobals.cs:11-41`). |
| Physics (Aether `2.2.0`) | `Partial` | Bodies, multi-colliders, late spawns, PPM (`64`) sync work; legacy callbacks pass owner, BF8 adds `Action<CollisionContact>` overloads (`PhysicsSystem.cs:75-173`, `ColliderComponent.cs:120-126`); one-way (jump-through) platforms via `OneWayPlatformComponent` + a `ContactManager.PreSolve` filter, iso diamond tile colliders in `TileMapColliderSystem` ([02-ecs.md](02-ecs.md) §5). |
| Pathfinding (A* over tilemap) | `Working` | Pure `AStarPathfinder` + tilemap-coupled `NavigationGrid` seam (`Engine/Gameplay/Pathfinding/`); `PathfinderComponent` with kinematic/physics systems registered between `PhysicsSystem` and `ScriptComponentSystem` (`SystemsManager.cs:169-172`); walkability cache invalidated via `Map.Version` (`Map.cs:501`). ActiveMap/Square v1; multi-map, z-levels, agent reservations, and editor debug draw deferred ([02-ecs.md](02-ecs.md) §7). |
| Project Manifest | `Working` | Version-1 JSON `Content/ProjectManifest.db` (`ProjectManifest.cs:9-118`, `ProjectLayout.cs:12-234`). No Alpha migration hook. |
| YAML Serialization | `Partial` | Versioned DTOs reject future formats; `strict: true` validates IDs/types/tile rows (`SerializationVersion.cs:12-28`). Unknown fields ignored. |
| Databases / `DataComponent` | `Working` | Authoring/loading work (`Database.cs`, React Database tool); `DatabaseReference`/`DataReference` serialize and resolve on load (BF9), cross-database re-wiring landed via `IDatabaseRegistry` + deferred rewire pass (BF40), `GetComponent(string)` is `OrdinalIgnoreCase`, `Clone()` is deep, unresolved `DataType` yields a placeholder database (BF14) ([04-databases.md](04-databases.md)). |
| Tilemaps & UI | `Partial` | `TileIndexDataDictionary` and derived grid round-trip (`TileMapSerializer.cs:57-86, 145-200`). Custom UI widgets (`Engine/ECS/Components/UI/*`) evolving. |
| Content Pipeline | `Partial` | `DynamicBuilder` (`Engine.Content/Builder/*`) auto-runs on project open in the React host (`EditorContentBuildService.cs:45-127`). No public `content.build` command. |
| Scene Switching | `Working` / `Partial` | `GameHost` loads manifest scenes and activates startup scene (`GameHost.cs:81-293`); `SceneManager` is an in-memory ordered registry (`SceneManager.cs:15-192`). |
| Desktop Host | `Working` / `Partial` | `DesktopGame` boots manifest, `<content>/Bin/Content`, `<Name>.Gameplay`, and scenes (`DesktopLaunchOptions.cs:48-130`, `DesktopGame.cs:46-162`). Windows packaging via `build.run`; pixel acceptance open. |
| React Frontend & Theme | `Partial` / `Working` | 28 built-in tools (incl. the newer `chiptune`, `juicefx`, `mixer`, `profiler`, `project-settings`, `scene-graph`, `test-runner`, `pixel-art`, `particles`; matches the 28 `tool.json` manifests on disk — SG1 reconciliation 2026-12-12, +1 Project Settings 2026-12-12, +1 Particles 2026-12-17), typed bridge, live DesktopGL viewport, persistent `Viewport Tools` bar, selection gizmos, normalized theme tokens + non-persisting live preview (`EditorBackendHost.cs`, `FrontendGame.cs:113-190`, `ThemeTokenCatalog.cs:9-42`). |
| `Engine.Gameplay` / `GISM` | `Stub` / `Unused` | `Engine.Gameplay` is a placeholder; `GISM` is abandoned—ignore it. `GameSpace` is host-owned since BF5 and no longer unused (`GameHost.cs:76, 776-777`). |
| iOS / Android / Web / Multiplatform | `Stub` / `Experimental` | Mobile hosts are templates; `Engine.Web` and `Engine.Multiplatform` are isolated KNI `4.2.9001` experiments with no `Engine.Core` ref. No FNA exists in this repo. |

## 2. Landed React Viewport & Editor Contracts

- **Viewport Tools Bar:** Second `role="toolbar"` row (`Translate`, `Scale`, `Size`, `Tile Paint`) synced via `ViewportModeChanged` (`EditorShell.jsx:14-32, 266-300`, `ViewportToolModeService.cs:15-23`).
- **Selection Gizmos:** Native renderer draws outlines/handles and dispatches absolute translate/scale/size values (`FrontendViewportRenderer.cs:141-168`, `ViewportGizmoController.cs:135-172`); suppressed while playing, unselected, or in `TilePaint` (`ViewportOverlayPolicy.cs:7-15`).
- **Play/Stop Snapshot:** `Play()` saves the canonical scene (`SaveScene("simulation.play")`); `Stop()` reloads it (`EditorSceneSession.cs:488-577`). No temp file is written.
- **Tile Paint Gate:** Requires `TilePaint` mode + open `Tilemap` tool + paint toggle on; stale state resets on mode/tool/play transitions (`MapToolService.cs:41-54, 201-241`, `PaintModeCoordinator.cs:9-84`).
- **Test Boundaries:** `npm run build` runs Vite SSR `react-dom/server` smoke (`render-smoke.mjs:12-63`). C# `Engine.Frontend.Tests` is source-contract only (never mounts React).

## 3. Design Manifest vs. Source Reality

`Engine/Engine_Manifest.txt` is directional; source is the contract:
- Core injects `IEngineContext`/`SessionGlobals`; the frozen WinForms static shim `EditorContextManager` was removed with the editor on 2026-12-11 (BF32) — the React host carries per-session state through `SessionGlobals` instead.
- `Engine.Web`/`Engine.Multiplatform` do not reference `Engine.Core`.
- Scenes/databases/maps/prefabs use YAML, but `Content/ProjectManifest.db` is JSON (`HierarchyTest.scene` is stale JSON; use `Engine.Tests/TestContent/Fonts/`).

## See also

[01-architecture.md](01-architecture.md) · [02-ecs.md](02-ecs.md) · [archive/07-editor-internals.md](archive/07-editor-internals.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md) · [22-agent-mcp-tools.md](22-agent-mcp-tools.md) · [templates/](templates/) — game template plans 25–30 · [31-mcp-authoring-gaps-plan.md](31-mcp-authoring-gaps-plan.md) · [36-particle-system-plan.md](36-particle-system-plan.md) · [37-particle-tool-plan.md](37-particle-tool-plan.md)