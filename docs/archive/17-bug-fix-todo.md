Archived 2026-12-10 — superseded by [docs/15-beta-todo.md](../15-beta-todo.md): the BF series covers these items (B-series items map to their BF equivalents in the active queue; e.g. A2 → BF10, B6 → BF25). Historical, no new work.

# Bug Fix TODO

Findings from the full-repository audit (Core/ECS, Rendering/Editor, Serialization, Gameplay/Platform/Host, plus a TileMapRenderSystem deep-dive). Items are ordered by severity and suggested fix order; verification notes live in each item's bullets. Status doc remains [00-status-and-scope.md](../00-status-and-scope.md).

## High

### [ ] A1 — Per-system exception isolation in the update loop
- Status: not started. One throwing user script or audio asset kills the whole frame loop.
- Add per-system/per-component try/catch at the `SystemsManager` level (fixes script + audio findings uniformly); disable the offender and warn once. `Engine\ECS\Systems\ScriptComponentSystem.cs:28-63`, `Engine\ECS\Systems\AudioSystem.cs:288-299`.
- Fix stale-entry resurrection: `EnsurePlayback` must also rebuild when `Playback` is null, not only on `LoadedPath != SoundPath`. `AudioSystem.cs:113,291-292`.
- Verify: throw from a test script component; loop must survive and log once.

### [ ] A2 — Scene save data-loss trio
- Status: not started. Silent loss of maps, save failures, and component fields.
- Uniquify map filenames per save pass (no overwrite when names collide). `Engine\Serialization\SceneSerializer.cs:95-103`.
- Propagate `TileMapSerializer.SaveMap` failure and abort the scene save instead of recording a missing file. `Engine\Serialization\TileMapSerializer.cs:131-134`, `SceneSerializer.cs:102`.
- Log (or raw-node serialize) unsupported member types currently dropped on export. `Engine\Serialization\ComponentSerializer.cs:165-177`.
- Verify: round-trip a scene with duplicate names and an unserializable field; no silent loss.

### [ ] A3 — Duplicate map name safeguard with auto-rename suffix
- Status: not started. Two same-named maps overwrite each other's file and corrupt `VisibleMaps` (name-keyed at `SceneSerializer.cs:110-113`).
- Enforce uniqueness in `GameScene` map-add/rename: auto-append ` (2)`, ` (3)`, ... on collision, warn in log.
- Defensive fallback in `SaveScene`: track used filenames; on collision append the map Id; also catches `My Map` vs `My_Map` sanitization collisions at `SceneSerializer.cs:97`.
- Load-side: warn when a loaded scene still contains duplicate `TileMapFiles`/names (legacy data).
- Verify: add two maps with the same name, save, reload; both survive.

### [ ] A4 — Per-frame manifest disk load in the viewport
- Status: not started. Null manifest makes the render thread do a synchronous YAML load 60x/s.
- Cache the resolved content root on first successful load. `Editor.Backend\Scenes\EditorSceneSession.cs:862-869`.
- Verify: run viewport with no project manifest; profiler shows no per-frame file I/O.

### [ ] A5 — Remove unused NLua package reference
- Status: not started. `NLua` is referenced but has zero usage; repo rules forbid Lua.
- Remove the PackageReference from `Engine\Engine.Core.csproj:14`.
- Verify: build Engine.Core; grep for `Lua` in `Engine\` returns nothing.

## Medium

### [ ] B1 — InvariantCulture for all serialized float parsing
- Status: not started. Locale decimal separators corrupt Vector/float round-trips (e.g. de-DE reads `2.5` wrong).
- Pass `CultureInfo.InvariantCulture` to every `TryParse`/`Parse`/`Convert.ChangeType` in the serializers. `Engine\Serialization\ComponentSerializer.cs:275,402-404,412-414,624-625,637-651` (`:286` is already invariant).
- Sweep guard: grep `Engine\Serialization\` for parse calls without `InvariantCulture`.
- Verify: round-trip vectors with `CultureInfo.CurrentCulture` forced to de-DE.

### [ ] B2 — Atomic file writes for all serializers
- Status: not started. Crash mid-write truncates scenes/manifests.
- Shared temp-file + `File.Replace` helper used by all writers: `SceneSerializer.cs:152`, `TileMapSerializer.cs:124`, `DatabaseSerializer.cs:86`, `ProjectManifestSerializer.cs:66`, `ProjectManager.cs:63,70`, `PrefabSerializer.cs:57`.
- Verify: kill the process mid-save; previous file survives.

### [ ] B3 — Stable component/system type identity
- Status: not started. Renames orphan components (short `Name` keys) and break managers (`AssemblyQualifiedName`).
- Decide: stable IDs or documented rename-migration. `Engine\Serialization\GameObjectSerializer.cs:20`, `Engine\Utilities\TypeResolver.cs:101,122`, `SceneSerializer.cs:119,140`.
- Verify: rename a component class, load old scene, no silent drop.

### [ ] B4 — Per-frame allocation pass (render/update hot paths)
- Status: not started. Recurring LINQ/list churn on the frame thread.
- `SpriteRenderSystem` effect groups/states (`SpriteRenderSystem.cs:121,167,187,215`); `TransformSystem` child lists + dead casts (`:68`, `GameObject.cs:133-145`); `SceneManager.GetActiveScenes()` x3/frame (`SceneManager.cs:107-112`, `GameHost.cs:303,321,327`).
- Audio/Animation reconcile `ToList` (`AudioSystem.cs:237,248,261`, `AnimationSystem.cs:130-146`); TileMapRender `OrderBy().ToList()` (`Engine\Gameplay\TileMapRenderSystem.cs:120-123`); selection overlay LINQ (`Engine.Frontend\Viewport\FrontendViewportRenderer.cs:219-221`).
- Query path: cached base-type check + batch EntityUpdate fires (`Engine\ECS\EntityManager.cs:214-243`, `Query.cs:57`).
- Verify: allocation profiler shows flat frame.

### [ ] B5 — Negative-result caching
- Status: not started. Failed lookups re-scan every call, some every frame.
- `TypeResolver` misses re-sweep all assemblies under lock (`Engine\Utilities\TypeResolver.cs:113-131`) — tombstone cache.
- Failed `.sprsheet` resolution retried per frame per entity (`Engine\ECS\Systems\AnimationSystem.cs:149-172`) — flag-style negative cache.
- `GetRuleset` does a `File.GetLastWriteTimeUtc` syscall per map per frame (`Engine\Gameplay\TileMapRenderSystem.cs:1127-1157`) — poll at interval.
- Budget-refused chunks not memoized; live-draw + `CreateTarget` retry every frame (`TileMapRenderSystem.cs:479-483`) — cooldown flag.

### [ ] B6 — O(n^2)/linear scan fixes
- Status: not started.
- `List.Contains` hook scans per frame (`SpriteRenderSystem.cs:69`, `TransformSystem.cs:36`) — HashSet alongside the ordered list.
- Entity buckets O(n) register/remove (`Engine\ECS\EntityManager.cs:98-102,195-206`) — HashSet buckets.
- LRU eviction candidate scan (`Engine\Gameplay\TileChunkLru.cs:77-102`) — intrusive doubly-linked list.

### [ ] B7 — Editor per-frame cost fixes
- Status: not started.
- `PropertyGrid.Refresh()` per mouse-move during drags (`Editor\MGWindowControl.cs:69-78`, `Form1.cs:440-467`) — coalesce to tick/release.
- Grid draws all interior lines of the whole map (`Editor\MGWindow\Services\EditorRenderService.cs:122-151`) — clip to visible rect.
- Physics accumulator has no catch-up cap in the desktop host (`Engine.Desktop.Host\DesktopGame.cs:149-154`) — cap like `MaxFixedUpdateCatchUpTicks = 8`.
- Iso animated chunks re-bake + allocate every frame (`TileMapRenderSystem.cs:487`, `TileMapChunkCache.cs:101-130`) — reuse entry list in place.

### [ ] B8 — Type identity display/doc drift
- Status: not started.
- Fix doc claim "no direct Engine.Core reference" in Engine.Frontend (`docs\08-react-editor-boundary.md:7` vs `FrontendGame.cs:4-8`) — fix doc or wrap touch points behind `Editor.Backend`.
- Editor should use the public systems enumeration API instead of reading `_systemEntityCache.Keys` (`Editor\Form1.cs:1540,1597`, cf. `SystemsManager.cs:252`).

## Low

### [ ] C1 — Engine core cleanup batch
- Status: not started.
- `_systemEntityCache` public mutable field -> private + read-only view (`SystemsManager.cs:22`); `TriggerManualSystem` indexer -> `TryGetValue` (`:444`); dead null checks (`:78-186`).
- Dead `is GameObject` casts (`GameObject.cs:133-145`); `Find`/`FindByName` duplicates (`EntityManager.cs:164-178`); component enable ordering note (`GameObject.cs:230-232`).

### [ ] C2 — Robustness edge batch
- Status: not started.
- Camera zoom clamp (Zoom=0 -> NaN; `MinZoom`/`MaxZoom` unenforced; `Engine\Utilities\Camera2D.cs:14-19,39-43`).
- Focus-regained stale key edges (`Engine\Runtime\InputManager.cs:214-220`).
- Path containment for `TileMapFiles` entries (`SceneSerializer.cs:202`, mirror `ProjectLayout.cs:234-241`).
- Narrow per-member import catches + per-member warnings (`ComponentSerializer.cs:216-219`); tile lookup miss logging in non-strict mode (`TileMapSerializer.cs:226-233`).

### [ ] C3 — Editor/frontend cleanup batch
- Status: not started.
- Delete bogus using `EditorRenderService.cs:4`; gizmo texture leak (`MGWindowControl.cs:52`, `GizmoRenderer.cs:18`); async-void `BeginInvoke` (`Form1.cs:210-213`).
- Delete dead mock components `Engine.Frontend\frontend\src\components\Mock*.jsx`; redundant `AttachScene` check (`MGWindowControl.cs:88-89,126-127`).

### [ ] C4 — TileMapRenderSystem low-severity batch
- Status: not started. See deep-dive audit for anchors.
- `GetRenderTargets()` array per bake (`:492`); double `TryGetEntry` on iso path (`:317-319,438`); texture-path string allocs (`:1185-1186`); `textureColumns` clamp sampling garbage (`:148-150`); `DeviceReset` mid-bake generation guard (`:443-445` + `TileMapChunkCache.cs:175-183`); `PruneRemovedMaps` HashSet (`:663-686`).

### [ ] C5 — Misc low items
- Status: not started.
- `DynamicBuilder` hardcoded `../../../` root (`Engine.Content\Builder\DynamicBuilder.cs:24`).
- `SolutionGenerator` path sanitization (`Engine\Serialization\SolutionGenerator.cs:61,76`).
- History file re-read/rewrite per call + bare catch (`ProjectManager.cs:38-41`).
- OnUnhandledException exit-code normalization (`Engine.Desktop.Host\DesktopGame.cs:132-135`).

## Open Questions (non-blockers)
- Do any shipped project files rely on culture-sensitive float parsing (blocks nothing; fix B1 regardless)?
- Is duplicate-map-name save collision reachable via current editor UI flows (fix A3 regardless)?
