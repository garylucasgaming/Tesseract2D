# 15 — Beta v1 Plan

**Status:** `Closed` 2026-12-11 — every BF item (BF1–BF42) is landed and the queue is empty. Open residue cleared and file archived 2026-12-13: every "Open residue (post-Beta)" item below was implemented; the `TrackedContentManager` key-normalizer item moved to known issues 2026-12-13 ([10-known-issues.md](../10-known-issues.md)) — blocked on MonoGame (external dependency). Alpha v1 was realized 2026-12-04 (the `A41` Build button smoke test; archived queue: [14-alpha-todo.md](14-alpha-todo.md)). Phase detail: [15-beta-phases-1-6.md](15-beta-phases-1-6.md) and [15-beta-phases-8-10.md](15-beta-phases-8-10.md).

## Planning Rules

- Primary driver: a post-Alpha Dwarf Fortress / RimWorld-style colony sim (3D noise voxel world rendered as z-level slices through layered tilemaps).
- Build one shared React node-graph framework (`graph.*` commands + versioned YAML-DTO assets + runtime player, no codegen) and reuse it across Dialogue, Noise, Animation Tree, and Shader Forge.
- Ship each B item as a vertical slice: editor UI → versioned asset → runtime player → verification.

## Beta Entry — Bug Fix & Optimization (BF series)

Crossing into Beta v1 = bug fixing + optimization. Items distilled from [../10-known-issues.md](../10-known-issues.md) and the Refactor Backlog (§ below; consolidated 2026-12-10, decisions locked 2026-12-09). Constraints for every item: scratch copies of `D:\GameDevelopment\TestFolderEngine\TestProject\` for round-trip tests, never `HierarchyTest.scene`; `MockGame` untouched; `Engine/` (`Engine.Core`) stays decoupled from the editor.

## Completed Phases 1–6 — accepted 2026-12-10

Full detail (anchors, decisions, verification numbers): [15-beta-phases-1-6.md](15-beta-phases-1-6.md).

### Phase 1 — ECS / Lifecycle — DONE (accepted 2026-12-10; `Engine.Tests` 664/664)

- [x] BF1 — Pass real deltaTime to EntityUpdate — outcome: `_lastFrameDeltaTime` recorded and used by the `OnEntityChanged` dispatch.
- [x] BF2 — Parent getter-only — outcome: inert setter removed, `SetParent` is the single entry point.
- [x] BF3 — TransformComponent removal guard — outcome: `RemoveComponent` throws on the invariant.
- [x] BF4 — OnDestroy callback + Unity-style recursive `Destroy()` (user decision) — fixes the `CleanupRuntimeEntities` subtree leak.
- [x] BF5 — Assign GameSpace.ActiveScene at activation — outcome: host-owned `GameSpace`, `RefreshPrimaryScene()` assigns it.
- [x] BF6 — Normalize isEnabled on non-generic RemoveComponent — outcome: shared `DetachComponent` helper.

### Phase 2 — Physics — DONE (accepted 2026-12-10; `Engine.Tests` 664/664)

- [x] BF8 — Collision-contact callback overload — outcome: `CollisionContact` struct + four additive events; tilemap contacts have no `Tag` (otherCollider null there).
- [x] BF7 — Apply ColliderComponent.Offset at body construction — outcome: shapes translated by `Offset / safePpm` in all three colliders. **Owed manual check:** play-mode look at scratch scenes with non-zero `Offset` (user opted for build+tests verification only).

### Phase 3 — Serialization / Databases — DONE (accepted 2026-12-10; `Engine.Tests` 670/670, `Editor.Backend.Tests` 586/586)

- [x] BF9 — Reference round-trip fix — outcome: `Database` export branch + `AssetId`, resolve pass wired into database load.
- [x] BF10 — Log dropped members — outcome: save-time `Log.Warning` per skipped member.
- [x] BF11 — [Ignore] attribute matching — outcome: `typeof(IgnoreAttribute)` check first, name fallback kept.
- [x] BF12 — Fix lying template comments — outcome: templates state the real serialization rules; `docs/04-databases.md` corrected.
- [x] BF13 — Canonical $ref matching — outcome: full-name `$ref`, legacy short-name fallback.
- [x] BF14 — Database behavior batch — outcome: OrdinalIgnoreCase `GetComponent`, deep `Clone()`, placeholder databases re-resolvable.
- [x] BF36 — Pin DTO schema-version defaults — outcome: per-file pinned versions, missing = oldest format.
- [x] BF37 — Source-scan guard test — outcome: `SerializationSourceScanTests` fails on dropped `Validate`/`Current` misuse.
- [x] BF38 — Protect recovered loads from silent save-overwrite — outcome: `LoadRecoveryReport` + `.bak` before overwriting recovered paths (user decisions: report via Photino/React host; lenient opens stay).

### Phase 4 — GameEvents — DONE (accepted 2026-12-10; `Engine.Tests` 679/679)

- [x] BF15 — Clear stale GameEvent triples on removal — outcome: `SweepReferencesTo` wired at `RemoveEntity`/`DetachComponent`; save exports `Guid.Empty` for destroyed targets.
- [x] BF16 — Canonicalize GameEvent names — outcome: descriptor writes `Type.FullName`; legacy short-name reads keep loading.
- [x] BF17 — Unify GameEvent method discovery — outcome: editor dropdowns now match runtime (inherited methods included).
- [x] BF18 — Log GameEvent exceptions — outcome: `Log.Error`/`Log.Warning` with full detail; dispatch continues.

### Phase 5 — Content / Build — DONE (accepted 2026-12-10; `Engine.Tests` 680/680, `Editor.Backend.Tests` 590/590)

- [x] BF19 — Canonicalize content paths — outcome: `ProjectPaths.GetContentBinPath`/`GetContentRuntimeRoot` are the single source of truth.
- [x] BF20 — Raw-asset copy audit — outcome: central `RawAssetExtensions` list + generated `IncludeCopy` rules (8 extensions added); `.shaderfx`/materials deliberately excluded.
- [x] BF21 — Delete dead BuildContent.targets — outcome: deleted + doc note.
- [x] BF22 — Inject AssetPathProvider paths — outcome: hardcoded sandbox removed; derives from `EngineContext`/`ProjectPaths`.
- [x] BF23 — Normalize CodeTemplateGenerator language — outcome: `"cs"`/`".cs"` both work; missing templates fail loudly.

### Phase 5 follow-ups (BF20 carry-overs) — DONE (accepted 2026-12-10; `Engine.Tests` 682/682)

- [x] BF43 — Fix AssetManager.GetAbsolutePhysicalPath level — outcome: matches built layout `Bin/Content/<sub>/<key>.xnb`.
- [x] BF44 — Sweep stale BuildContent.targets doc reference — outcome: `docs/09-build-and-content.md:3` cleaned.
- [x] BF45 — Remove unused EngineContext.MaterialsPath — outcome: removed with all implementers/consumers.

### Phase 6 — Performance — DONE (accepted 2026-12-10; `Engine.Tests` 730/730, `Editor.Backend.Tests` 590/590)

- [x] BF24 — Profiling pass — outcome: `FrameProfiler` (env `TESSERACT2D_PROFILE=1`); stress session (2,782 entities) found SpriteRenderSystem 1.98ms / PhysicsSystem 1.61ms / TransformSystem 0.92ms and the collision-log console flood. Post-optimization re-profile: frame 6.3ms → 1.9ms, SpriteRenderSystem → 0.19ms, TransformSystem → 0.25ms, PhysicsSystem → 0.68–0.79ms (now top, real simulation work).
- [x] BF25 — EntityManager O(1) destroy — outcome: HashSet buckets + reverse index, O(components-per-entity) removal.
- [x] BF26 — SpriteRenderSystem hooking — outcome: O(1) hooking, cached draw pairs, allocation-free prune.
- [x] BF27 — TransformSystem dirty tracking — outcome: dirty set + cached child snapshots replace the per-frame tree walk; editor immediate sync preserved.
- [x] BF28 — Script/Physics caches + log gating — outcome: `Log.Verbose` gate (env `TESSERACT2D_VERBOSE`, default OFF); script/physics pair caches with lifecycle-safe pruning.
- [x] BF29 — UI rebuild counters — outcome: canvas `HierarchyVersion` + structure signature gate per-frame rebuilds; save output unchanged.
- [x] BF30 — Serialization perf batch — outcome: per-type member cache, `$ref` dictionary, import fast path, system-type registry; round-trips byte-identical.

### Deferred (open)

- [x] BF31 — Or/Not query indexing — DONE (accepted 2026-12-11; `Engine.Tests` 776/776). Outcome: per-composite-query result cache on `EntityManager` (`_compositeQueryCache`, LRU-capped at 64); event-driven single-entity reconcile on add/remove, unconditional prune on destroy (child cascade included), active-state filtered at read; exact-match path untouched. Probe: 0.831 → 0.040 ms/eval (~20×) at 2,001 entities. Tests: `Engine.Tests/CompositeQueryCacheTests.cs` (13). Detail: [15-beta-phases-8-10.md](15-beta-phases-8-10.md).

No further deferred BF items — the backlog below holds the post-Beta residue.

## Completed Phases 8–10 — accepted 2026-12-10

Full detail (anchors, decisions, verification, the BF32 inventory appendix): [15-beta-phases-8-10.md](15-beta-phases-8-10.md). Final suite state: `Engine.Tests` **763/763**, `Editor.Backend.Tests` **590/590**.

**Decision resolutions (user, 2026-12-11):** `.gamestate` stays at `<projectRoot>/GameState.gamestate` (Phase 8 #1); the broader scene-switch sweep at `LoadScene`/`LoadManifestScenes` is kept (Phase 9 #3); `IDatabaseRegistry` on `DatabaseManager` via instance injection is the accepted vehicle (Phase 10 #1); GameEvent↔store bridging stays deferred until B2 (dialogue) consumes the store; `.noise` version stays an alias of `GraphSerializer.FormatVersion` — a distinct schema fork is rejected (Phase 10 #3).

### Phase 8 — GlobalManager — DONE (accepted 2026-12-10; `Engine.Tests` 756/756)

- [x] BF33 — GlobalManager: game-wide manager registry — outcome: host-owned `GameRuntime` + `GlobalManager` base (`Engine/Runtime/GameRuntime.cs`, `GlobalManager.cs`); host ticks `Runtime.Update` before the scene loop (global managers run with zero active scenes) and shuts it down after scene managers; no statics.
- [x] BF34 — Global variables / state store — outcome: `GlobalStateStore` typed primitives (`string/int/long/float/bool/Guid`) + per-key change events; versioned `.gamestate` YAML (`GlobalStateSerializer.FormatVersion = 1`); reached via `SessionGlobals.GlobalState`; `Get<T>` on unset keys throws, `TryGet` for soft reads. Editor/React tooling, GameEvent bridging, and B2 consumption deferred.

### Phase 9 — Runtime Asset Lifecycle — DONE (accepted 2026-12-10; `Engine.Tests` 763/763)

- [x] BF35 — Asset count tracker + mark/sweep at scene boundaries — outcome: `TrackedContentManager` (`Engine/Runtime/TrackedContentManager.cs`) + `IAssetUser` (`EnumerateAssetKeys` + `ReleaseLoadedAssets`) on all lazy-loading components; sweep wired into every `GameHost` scene-boundary path with an `[Assets]` log summary; inactive scenes' caches released so re-activation can't serve disposed instances. Manual scene-switch smoke confirmed by the user 2026-12-11 (no disposed-texture regressions).
- Riders landed with Phase 9: prefab-instantiate registry pass (`PrefabRuntime.cs:177`), `GameManager.cs` dead-usings cleanup, lazy database folder-load rewire test (`CrossDatabaseReferenceRewireTests.SceneLazyDatabaseFolderLoadRewiresCrossFileReferences`).

### Phase 10 — Serialization / Databases follow-ups — DONE (accepted 2026-12-10; `Engine.Tests` 737/737, `Editor.Backend.Tests` 590/590 at that phase)

- [x] BF40 — Cross-database DatabaseReference re-wiring registry — outcome: `IDatabaseRegistry` on `DatabaseManager` (existing instance injection, no statics), `PendingReferenceRewires` + deferred rewire pass after every database load (load-order independent), scene pass 4 now receives the registry.
- [x] BF41 — Pin ProjectManifest save-path version stamp — outcome: stamps `ProjectManifest.FormatVersion` (`ProjectManifestSerializer.cs:66`); new source-scan guard forbids stamping from `SerializationVersion.Current`.
- [x] BF42 — NoiseGraphSerializer version guard — outcome: `FormatVersion` pinned as an alias of `GraphSerializer.FormatVersion`, `SerializationVersion.Validate` on load, legacy files read as oldest; scan set extended.

### BF39 (from the Phase 1–6 deferred list) — DONE (accepted 2026-12-10)

- [x] BF39 — Document the three version axes — outcome: `docs/03-projects-and-serialization.md` §2 documents `SerializationVersion.Current` (DTO ceiling) vs `ProjectManifest.EngineVersion` (informational string) vs `GameSpace.EngineVersion` (runtime DTO string, `2026.1`).

## Phase 11 — WinForms Removal (moved from Phase 7, 2026-12-10 — not a perf/bugfix pass; separate workstream)

### [x] BF32 — WinForms removal — DONE (accepted 2026-12-11; `Engine.Tests` 763/763, `Editor.Backend.Tests` 590/590)

- Inventory (2026-12-10) + execution (2026-12-11), full detail in the [15-beta-phases-8-10.md](15-beta-phases-8-10.md) appendix. Outcome: the `Editor/` WinForms project deleted (~60 files); Photino/React host confirmed as the sole editor. Only re-wirings: `Editor/Templates/**` → `Editor.Backend/Templates/` (csproj copy + `ProjectFileCommands` fallback + tests) and doc anchor re-points; `docs/07-editor-internals.md` archived (behavioral reference kept); `docs/00` updated to sole-editor phrasing; `Tesseract2D.sln` + `scripts/build.ps1` drop `Engine.Editor`. Remaining `System.Windows.Forms` hits are exactly the two KEEP rulings: `Engine.Multiplatform.WinForms.DX11` (game runtime platform) and `Engine.Frontend` `System.Drawing` Photino interop.
- Known-not-ours: `Engine.Frontend.Tests` has 1 pre-existing `AnimTreeBundleTests` failure from in-flight uncommitted anim-tree work in the working tree (BF32 touched no graph/node-type code).

## Refactor Backlog (unscheduled inventory — consolidated 2026-12-10 from the deleted `13-refactor-todo.md`)

**Status:** Closed-out backlog (2026-12-11) — landed work below, residue carried to "Open residue" and cleared there 2026-12-13 (except the MonoGame key-normalizer item, still open). Effort: `S` < 1h, `M` hours, `L` day+. AX4 query planner landed as **A17** (accepted 2026-12-04, [14-alpha-todo.md](14-alpha-todo.md)). WinForms was deleted 2026-12-11 (BF32) — carry forward requirements, never WinForms code.

### Closed 2026-12-11 (batch landed; `Engine.Tests` 787/787, `Editor.Backend.Tests` 590/590)

- [x] SpriteRenderSystem per-frame load re-check — outcome: scene-scoped `ContentLoadVersion` counter (`SystemsManager.cs:34-45`) + `LoadSprites` early-out with rollback on failed loads; bumps on key changes, enable, add/detach, `ReleaseLoadedAssets`. Deviation from the recommended per-component max: max can't detect arrivals and misses shader half — scene counter is arrival-safe, same O(1)/no-plumbing goal.
- [x] `UICanvasComponent` duplicate `isSpriteLoaded` write — outcome: deleted (it also masked keyless sprites).
- [x] `Database.Clone()` cross-file refs — outcome: `Clone(IDatabaseRegistry?)` threads the registry into the load side (`Database.cs:81-104`); `SaveDatabaseToString` got no param (save exports only IDs — nothing to resolve); verified-save call sites pass the session registry. Test: `CloneRewiresCrossFileReferencesWhenRegistryIsPassed`.
- [x] `DataComponent.Clone()` deep copy — outcome: direct `ComponentSerializer` export/import round-trip (`DataComponent.cs:51-77`), BF14-consistent; identity members carried, collections independent; `TileDataComponent.Clone` composes. Decision: deep-copy landed, members with no export path drop with the standard warning.
- [x] ECS `HashSet` membership for `AddChild`/`SetParent` — outcome: `_childSet` mirror (`GameObject.cs:81-93`), List stays the iteration source of truth.
- [x] Destroy-time event/physics unhook — outcome: `ColliderComponent.OnDestroy` unhooks the four fixture delegates; `PhysicsSystem.PruneStalePairs` removes destroyed/bare-removed bodies from the Aether world outside `Step` (destroy-inside-collision-callback is reentrancy-unsafe, accepted 1-tick latency). Tests: `PhysicsBodyTeardownTests`.
- [x] FrameProfiler global-manager window — outcome: `BeginUpdate` opens before `Runtime.Update` (`GameHost.cs:406-438`); zero-scenes path closes the window.
- [x] `SessionGlobals.GlobalStateOrThrow` — outcome: loud accessor (`SessionGlobals.cs:52-65`); nullable property kept for host wiring.
- [x] TypeResolver scoping — outcome: on-miss scan scoped to {preferred gameplay assembly, engine assembly} (`CandidateAssembliesForMissScan`); full `AppDomain` scan only when no provider is injected (desktop host w/o gameplay config, engine-internal serialization, test harnesses — engine assembly must stay in scope because scenes/databases store short names).
- [x] SG1 followups — outcome: `EditorBackendHostTests` count derives from the expected-ID array; `docs/00` tool count corrected 20 → 22 (2026-12-10, verified on disk); now 24 on disk (2026-12-12); `SceneGraphNodeDto.IsActive/Order` kept + reserved doc-comments (serialized wire payload; only consumer reads `depth`).
- [x] Scene graph child-branch collapse — outcome: `SceneGraphNodeDto` gained `parentId`/`childCount` (`Editor.Backend/SceneGraph/SceneGraphDtos.cs:58-77`, filled from the hierarchy projection at `Editor.Backend/SceneGraph/SceneGraphToolService.cs:96-120`); the React graph tool collapses every GameObject's children by default with a "N children ▸/▾" chip, cuts hidden branches out of auto-layout/render/edges (`SceneGraphTool.jsx:1248-1394`), draws dashed parent→child edges between visible cards, and persists expanded branches in the sidecar's new `gameObjectExpansions` map (`SceneGraphLayoutService.cs:186-201, 281-299`, written only by Save Layout). Tests: `SceneGraphToolServiceTests.GameObjectNodesCarryParentIdAndDirectChildCount` (`SceneGraphToolServiceTests.cs:138`), `SceneGraphLayoutServiceTests.GameObjectExpansionsRoundTripAndDropStaleAndCollapsedDefaults` (`SceneGraphLayoutServiceTests.cs:146`).

### Open residue (post-Beta) — cleared 2026-12-13

- [x] Overlay entity-view caching in the Editor.Backend viewport renderer — outcome: per-entity walks replaced with O(1) indexed lookup (`ResolveSelectedEntity` via `EntityManager.Find(Guid)`); no cache needed. Test: `SelectionOverlayResolvesSelectedEntityByIndexedLookup`.
- [x] Serialization — hardcoded exclusion + migration hook + manifest UI — outcome: hardcoded `BuiltInSystemTypes` kept as policy with a two-direction consistency guard (`SystemsManagerExclusionGuardTests`); `SerializationMigrations` load-side hook + real InputActionMap v1→v2 migration + BF37 guard extension; React Project Settings tool (`project.manifest.get/save`, `ProjectSettingsTool.jsx`).
- [x] `EntityManager.RemoveEntity` bare-delete path — outcome: `GameObject.TeardownOwnComponents()` in `RemoveEntity` + boundary `PruneStalePairs` in `SceneManager.ShutdownSceneManagers`. Test: `BareRegistryRemovalBodyIsPrunedAtTheSceneBoundaryWithoutATick`.
- [x] `ColliderComponent.OnCollisionEnter/Exit` unguarded `gameObject` deref — outcome: null guards in all four fixture handlers (CS8604 gone).
- [x] `UICanvasComponent.LoadSprites` ungated — outcome: font loop gated on scene `ContentLoadVersion` with rollback; `LabelComponent.FontAssetPath` marks content dirty. (The original residue's "per-child Log.Info spam" line did not exist in the code.)
- [x] `TrackedContentManager` cache-key scan — outcome: closed 2026-12-13 by moving it to known issues (linear case-insensitive eviction scan kept by design; blocked on MonoGame exposing its cache-key normalizer): [10-known-issues.md](../10-known-issues.md). External dependency, not our work.
- [x] BF31 deferred micro-allocs — outcome: `_bucketSnapshotCache` + active-toggle invalidation; `GetQuery` cache hits return the shared snapshot (aliasing rule documented, callers surveyed).
- [x] React-host gaps accepted as backlog in `docs/08-react-editor-boundary.md` — outcome: EyeDropper native snapshot fallback (`eyedropper.capture`/`sampleAt`, GDI BitBlt, no global hooks); public async build jobs (`build.jobs.start/status/cancel`, kinds `package|scripts`, `BuildJobUpdated`/`BuildJobCompleted` events); tool-window placement generalized (all built-in manifests persist geometry) + native raise (`window-control` action `raise`, `ToolWindowManager.Raise(id)`). DOM-over-native remains impossible (platform fact, documented).

### Historical notes

- Script-loading requirements for the React host — landed: `GameplayScriptService` is the direct equivalent of the deleted WinForms pair; canonical paths from `ProjectPaths`; single gameplay type provider with `ReloadRequired` + `scene.reload`; `IEngineContext`/`SessionGlobals` injected (docs/08).
- Serialization followups from Phase 3 — landed as Phase 10 items BF40–BF42 (accepted 2026-12-10; see [15-beta-phases-8-10.md](15-beta-phases-8-10.md)).

### Covered by BF items (do not duplicate)

- `EntityUpdate` deltaTime=0 / non-generic `RemoveComponent` → BF1, BF6; collision callback overload → BF8; `*.database` copy-wildcard decision → BF20; performance table → BF24–BF31 (EntityManager BF25, SpriteRenderSystem BF26, TransformSystem BF27, Script/Physics caches BF28, UI rebuilds BF29, serialization perf BF30, Or/Not indexing BF31) — all completed or deferred as noted in [15-beta-phases-1-6.md](15-beta-phases-1-6.md).

### Already sound — do not touch first

Incremental warm caches (`SystemsManager.cs:122-150`), capped fixed-step catch-up (`:171-193`), `TypeResolver` hit cache (`TypeResolver.cs:10-25`), `GameEvent` delegate cache (`GameEvent.cs:26-44`). Verification constraints (scratch TestProject copies, never `HierarchyTest.scene`; `./scripts/build.ps1` + round-trips after serializer changes; `MockGame`/`.mgcb`/WinForms rules) are the standing BF-series constraints at the top of this document.

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../10-known-issues.md](../10-known-issues.md) · [14-alpha-todo.md](14-alpha-todo.md) · [15-beta-phases-1-6.md](15-beta-phases-1-6.md)
