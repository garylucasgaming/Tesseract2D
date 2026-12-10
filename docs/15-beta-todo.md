# 15 — Beta v1 Plan

**Status:** `Active` — the task queue to carry the project from Alpha v1 to Beta v1. Alpha v1 was realized 2026-12-04 (the `A41` Build button smoke test; archived queue: [archive/14-alpha-todo.md](archive/14-alpha-todo.md)).

## Planning Rules

- Primary driver: a post-Alpha Dwarf Fortress / RimWorld-style colony sim (3D noise voxel world rendered as z-level slices through layered tilemaps).
- Build one shared React node-graph framework (`graph.*` commands + versioned YAML-DTO assets + runtime player, no codegen) and reuse it across Dialogue, Noise, Animation Tree, and Shader Forge.
- Ship each B item as a vertical slice: editor UI → versioned asset → runtime player → verification.

## 

## Beta Entry — Bug Fix & Optimization (BF series)

Crossing into Beta v1 = bug fixing + optimization. Items distilled from [10-known-issues.md](10-known-issues.md) and the Refactor Backlog (§ below; consolidated 2026-12-10, decisions locked 2026-12-09). Constraints for every item: scratch copies of `D:\GameDevelopment\TestFolderEngine\TestProject\` for round-trip tests, never `HierarchyTest.scene`; `MockGame` untouched; `Engine/` (`Engine.Core`) stays decoupled from the editor.

### Phase 1 — ECS / Lifecycle — DONE

Archived (accepted 2026-12-10; verification: `Engine.Tests` 664/664, `SceneGraphToolServiceTests` 9/9, all affected csprojs build clean):

- [x] BF1 — Pass real deltaTime to EntityUpdate — `SystemsManager` records `_lastFrameDeltaTime` in `Update`/`TickUpdate`; the `OnEntityChanged` dispatch (actual site, ~`Engine/ECS/Managers/SystemsManager.cs:503` — the doc's old `:355` anchor was stale) uses it when no explicit delta is passed.
- [x] BF2 — Parent getter-only — inert setter removed (`GameComponent.cs:25-38`); shadowing `GameObject.Parent` narrowed to `private set` (`GameObject.cs:66-69`); `SetParent` is the single entry point; the backend orphan fixture corrupts the chain via reflection (`SceneGraphToolServiceTests.cs:382`) since `SetParent` cannot create an out-of-band break by design.
- [x] BF3 — TransformComponent removal guard — both generic and non-generic `RemoveComponent` now `throw new InvalidOperationException` stating the invariant (`GameObject.cs:311-313, 329-331`).
- [x] BF4 — OnDestroy callback — `GameComponent.OnDestroy` hook added (`GameComponent.cs:75-77`); `Destroy()` fires it per object with hierarchy links intact. **User decision 2026-12-10:** `Destroy()` is now Unity-style recursive — children are destroyed and deregistered via `Entities.RemoveEntity` instead of orphaned (`_isDestroyed` re-entrancy guard + child-list snapshot; fixes the `CleanupRuntimeEntities` subtree leak).
- [x] BF5 — Assign GameSpace.ActiveScene at activation — `GameHost` now owns a `GameSpace` instance (`Space`, `GameHost.cs:60`) and `RefreshPrimaryScene()` assigns `Space.ActiveScene` (`GameHost.cs:456`); setter widened to `internal set` (`Engine/ECS/GameSpace.cs:26`). Note: `GameSpace` lives in `Engine/ECS/`, not `Engine/Runtime/` as the old anchor claimed.
- [x] BF6 — Normalize isEnabled on non-generic RemoveComponent — shared `DetachComponent` helper (`GameObject.cs:337-344`) makes both paths disable/unhook symmetrically before removal.

### Phase 2 — Physics

### [ ] BF7 — Apply ColliderComponent.Offset at body construction

- **Status:** Accept when `Offset` shapes the physics body/fixture build in `PhysicsSystem` (currently unused); verify gameplay impact on existing scratch scenes since collision shapes will move.
- Anchors: `Engine/ECS/ColliderComponent.cs:98-101`; `Engine/ECS/PhysicsSystem.cs` body construction.

### [ ] BF8 — Collision-contact callback overload

- **Status:** Accept when an additive `Action<CollisionContact>` overload exposes the other collider/body + contact payload; existing `Action<GameObject>` stays for compat (owner-as-sender).
- Anchor: `Engine/ECS/ColliderComponent.cs:138-159`.

### Phase 3 — Serialization / Databases

### [ ] BF9 — Reference round-trip fix

- **Status:** Accept when `DatabaseReference` serializes on save, `DataReference` writes a real owner ID, and an `Engine.Tests` round-trip contract test proves save→load identity.
- Anchors: `Engine/Serialization/ComponentSerializer.cs:72-139`; `DatabaseSerializer.cs:125-134`.

### [ ] BF10 — Log dropped members via built-in Log

- **Status:** Accept when unsupported member skips log through the built-in `Log` (visible in the editor console) naming the component type + member, instead of silently dropping.
- Anchors: `Engine/Serialization/ComponentSerializer.cs:15-27, 266`.

### [ ] BF11 — [Ignore] attribute matching

- **Status:** Accept when `[Ignore]` is matched by real attribute type first, with the name-string check kept as fallback (collectible ALC contexts can break `typeof` identity).
- Anchor: `Engine/Serialization/ComponentSerializer.cs:72-139`.

### [ ] BF12 — Fix lying template comments

- **Status:** Accept when `Component.tmpl`/`DataComponent.tmpl` say **public members are serialized** (they currently claim private backing fields are — the opposite of `ComponentSerializer` behavior, a user trap).
- Anchor: `Editor/Templates/.cs/Component.tmpl:21-23`.

### [ ] BF13 — Canonical $ref matching

- **Status:** Accept when `$ref` reads case-insensitively (legacy files) and writes canonical full names.
- Anchor: `Engine/Serialization/ComponentSerializer.cs:266`.

### [ ] BF14 — Database behavior batch

- **Status:** Accept when `GetComponent(string)` is case-insensitive, `Clone()` is deep (serializer round-trip), and unresolved `DataType` keeps a placeholder database that re-resolves on load with a warning.
- Anchors: `Engine/Collections/Database.cs:32-42`; `Engine/Serialization/DatabaseSerializer.cs:125-134`.

### [ ] BF36 — Pin DTO schema-version defaults to per-format constants

- **Status:** Accept when no root serialization DTO in `Engine/Serialization` initializes `Version` from `SerializationVersion.Current`; defaults must reference a pinned per-format constant (pattern: `GameplayInputActionMapSerializer.FormatVersion`), and a missing `Version` member deserializes as the oldest format version.
- Anchors: replace `public int Version { get; set; } = SerializationVersion.Current;` in `Engine/Serialization/SceneSerializer.cs:21,48`, `TileMapSerializer.cs:16`, `TileRulesetSerializer.cs:74`, `SpritesheetSerializer.cs:17`, `DatabaseSerializer.cs:16`, `PrefabSerializer.cs:17`, `GraphSerializer.cs:18`, `CurveSerializer.cs:18`, `TimelineSerializer.cs:18`, `AnimTreeSerializer.cs:17`, `ProjectManifest.cs:59`, `GameplayInputActionMapSerializer.cs:17`. Danger: after a future `Current = 2` bump, the current defaults make legacy files without a `Version` member read as v2 and skip `SerializationVersion.Validate` silently (`Engine/Serialization/SerializationVersion.cs:12-26`; documented contract at `docs/03-projects-and-serialization.md:26`).
- Add a contract test to `Engine.Tests`: for each root DTO, deserialize YAML text with no `Version` member and assert it reads as the pinned version; keep the existing future-version-throws coverage (`Engine.Tests/SerializationVersionTests.cs`) green.

### [ ] BF37 — Source-scan guard test for serialization version contract

- **Status:** Accept when a test fails if any serializer under `Engine/Serialization` lacks a `SerializationVersion.Validate` call on its load path, or any root DTO initializer references `SerializationVersion.Current` instead of a pinned constant.
- Anchors: 13 serializers call `SerializationVersion.Validate` today (`SceneSerializer.cs:171`, `TileMapSerializer.cs:156`, `DatabaseSerializer.cs:103`, `PrefabSerializer.cs:82`, `GraphSerializer.cs:149`, `CurveSerializer.cs:108`, `TimelineSerializer.cs:124`, `AnimTreeSerializer.cs:221`, `SpritesheetSerializer.cs:104`, `TileRulesetSerializer.cs:149`, `ProjectManifestSerializer.cs:47`, `GameplayInputActionMapSerializer.cs:100`, `GameObjectSerializer.cs:30`); a new serializer omitting the call currently fails no test. Implement as a source-text test over `Engine/Serialization/*.cs` in `Engine.Tests`; depends on BF36 landing first (guard asserts pinned constants exist).

### [ ] BF38 — Protect recovered loads from silent save-overwrite

- **Status:** Accept when (a) a lenient load that performed any recovery (warned / substituted defaults) triggers a `<file>.bak` backup of the original bytes before the next save overwrites it, and (b) the recovery is reported to the user, not only to the log. Decision needed first: where the recovery report surfaces (WinForms status vs Photino/React host — editor-boundary rule applies).
- Anchors: lenient paths `SceneSerializer.cs:143-279`, `TileMapSerializer.cs:106-212`, `DatabaseSerializer.cs:87-162` (`docs/03-projects-and-serialization.md:27`); corruption flow = v1 file loads with defaults → save rewrites as `Current` with defaults baked in → original data gone. Optional follow-up (separate decision): make editor opens strict-by-default with lenient as explicit "attempt recovery".
- Verify with a scratch-copy round-trip: save a scene, hand-edit a `Version`/member to force recovery, load, save, confirm `.bak` holds the original bytes.

### [ ] BF39 — Document the three version axes — DEFERRED

- **Status:** Accept when `docs/03-projects-and-serialization.md` documents `SerializationVersion.Current` (YAML DTOs) vs `ProjectManifest.EngineVersion` (`Engine/Serialization/ProjectManifest.cs:60`) vs `GameSpace.EngineVersion` (`Engine/ECS/GameSpace.cs:13`) and their distinct semantics, so a future migration does not conflate them.
- Anchors: doc-only; no code change.

### Phase 4 — GameEvents

### [ ] BF15 — Clear stale GameEvent triples on removal

- **Status:** Accept when component/GameObject destroy (incl. child cascade) sweeps triples referencing them (primary), and save filters any dangling triples (safety net).
- Anchors: `Engine/ECS/GameObject.cs:311-343`; `GameEvent.cs:52-56`; also closes the leak noted in the Scene Graph deviations.

### [ ] BF16 — Canonicalize GameEvent names

- **Status:** Accept when editor descriptor + runtime converter both use full names, reading legacy short names as fallback.
- Anchor: `Editor/.../GameEventPropertyDescriptor.cs:135, 157-160`.

### [ ] BF17 — Unify GameEvent method discovery

- **Status:** Accept when editor dropdown and runtime both search inherited methods (runtime behavior wins; dropdown becomes a superset).
- Anchor: `Engine/Runtime/GameEvent.cs:28-81`.

### [ ] BF18 — Log GameEvent exceptions

- **Status:** Accept when swallowed exceptions in `GameEvent` dispatch log with full detail and dispatch continues.
- Anchor: `Engine/Runtime/GameEvent.cs:52-56`.

### Phase 5 — Content / Build (order matters: BF19 → BF20)

### [ ] BF19 — Canonicalize content paths

- **Status:** Accept when builder output (`Content/Bin`) is canonical and `Content.RootDirectory` / `AssetManager` BinPath derive from `ProjectPaths` (three conflicting roots today).
- Anchors: `Engine.Content/AssetManager.cs:108-123`; `ProjectPaths`.

### [ ] BF20 — Raw-asset copy audit

- **Status:** Accept when every custom extension loaded by folder-scan (`.database`, `.shaderfx`, graphs, curves, noises, timelines, animtrees, tilerules, materials, …) is verified against where a *built* game resolves its asset roots, and missing ones gain `IncludeCopy` wildcard rules in `DynamicBuilder`. Raw copy only — no XNB.
- Anchors: `Engine.Content/Builder/DynamicBuilder.cs:64-76`; `Engine/Runtime/EngineContext.cs:94-107`; `ProjectLayout.cs:101-108`.

### [ ] BF21 — Delete dead BuildContent.targets

- **Status:** Accept when `Engine.Content/BuildContent.targets` is deleted; verified unimported (only docs mention it; `ContentBuildServiceTests.cs:41` asserts generated projects must not contain it).
- Anchor: `docs/09-build-and-content.md:38` (mark as resolved there).

### [ ] BF22 — Inject AssetPathProvider paths

- **Status:** Accept when `AssetPathProvider` resolves paths via `ProjectPaths`/engine context instead of hardcoding `SavedGameProjectData`.
- Anchor: `Engine.Content/AssetPathProvider.cs:20-38`.

### [ ] BF23 — Normalize CodeTemplateGenerator language

- **Status:** Accept when both `"cs"` and `".cs"` work (folder is `Editor/Templates/.cs/`, extension `.cs`); empty-file failure mode gone.
- Anchor: `Editor/Utilities/CodeTemplateGenerator.cs:18-35`.

### Phase 6 — Performance (profile first)

### [ ] BF24 — Profiling pass

- **Status:** Accept when one profiling session on a real scene records which backlog bottlenecks are real; results gate BF25–BF30.
- Source: Refactor Backlog §"Already sound / profile before acting" (below).

### [ ] BF25 — EntityManager O(1) destroy

- **Status:** Accept when component buckets use `HashSet` + reverse index for O(1) destroy, duplicate spawn reconciliation coalesced; gated on BF24.
- Anchors: `Engine/ECS/EntityManager.cs:43-61, 98-102, 195-206`.

### [ ] BF26 — SpriteRenderSystem hooking

- **Status:** Accept when hooking is unhook-on-destroy (no O(n²) `List.Contains`) and draw data/origins are cached; gated on BF24.
- Anchor: `Engine/ECS/SpriteRenderSystem.cs:28, 47-59, 73-138`.

### [ ] BF27 — TransformSystem dirty tracking

- **Status:** Accept when a dirty version counter + cached child lists replace the per-frame full tree walk; gated on BF24.
- Anchors: `Engine/ECS/TransformSystem.cs:28-153`; `GameObject.cs:126-153`.

### [ ] BF28 — Script/Physics caches + log gating

- **Status:** Accept when `GameObject → ScriptComponent` and body/transform pairs are cached and per-contact `Log.Info` is gated behind a verbosity flag; gated on BF24.
- Anchors: `ScriptComponentSystem.cs:31-56`; `PhysicsSystem.cs:119-173`.

### [ ] BF29 — UI rebuild counters

- **Status:** Accept when a UI hierarchy version counter stops per-frame `LoadSprites`/`RenderUI` canvas rebuilds; gated on BF24.
- Anchors: `UIRenderSystem.cs:57-247`; `UIInputSystem.cs:48-126`; `SystemsManager.cs:211-242`.

### [ ] BF30 — Serialization perf batch

- **Status:** Accept when per-type reflection metadata is cached, `$ref` lookup uses a dictionary, load bypasses `AddComponent` enable hooks via a fast path, and save uses a registry flag instead of 7 `typeof` checks; gated on BF24.
- Anchors: `ComponentSerializer.cs:17-199`; `SceneSerializer.cs:107-130, 312-330`; `GameObjectSerializer.cs:50-75`.

### [ ] BF31 — Or/Not query indexing — DEFERRED

- **Status:** Deferred unless BF24 profiling shows real cost; `Has<T>`/And already indexed as A17.
- Anchor: `EntityManager.cs:214-312`.

### Phase 7 — WinForms Removal (separate workstream)

### [ ] BF32 — WinForms removal

- **Status:** Accept when WinForms code is deleted from the engine with the Photino/React host confirmed as sole editor. Steps: inventory dependencies (`Form1`, `ComponentCardFactory`, `PropertyGrid` private reflection, `ScriptAssenblyManager`), confirm every gap it covers is served by the React host, then delete. WinForms bug-fix items are dropped — deprecated, removal imminent.

### Phase 8 — GlobalManager (game-wide, non-scene state)

Design record (2026-12-10, decision-first — nothing here is implemented; BF33 is a design decision first).

**Problem:** today's `GameManager` registry is strictly scene-local: managers register on `GameScene.Managers` (`ManagersManager.cs:10-65`) and the host `SceneManager` drives `Initialize/Update/Shutdown` (`GameManager.cs:11-37`). `IsPersistent` is inert — nothing survives scene transitions. There is no game-wide, non-scene-specific manager, and no shared place for game state (resources, quest flags, dialogue variables, world difficulty).

### [ ] BF33 — GlobalManager: game-wide manager registry — DECISION-FIRST

- **Status:** Decision-first item (opened 2026-12-09). Accept when the design below is chosen, then implemented so game-wide managers exist outside scene ownership with a host-driven lifecycle.
- Design options: **(A, recommended)** session-level global registry owned by the host alongside `SessionGlobals` — same `GameManager`-style lifecycle contract, updated by the host next to scene updates; survives scene transitions by construction, no scene lifetime coupling, respects the no-static-globals boundary; **(B)** make `IsPersistent` real — host `SceneManager` carries `IsPersistent`-flagged managers across scene switches; reuses the existing registration API and closes a known issue, but ties a game-wide store's lifetime to whichever scene first created it; **(C)** static singleton — rejected, violates the no-static-globals engine/editor boundary convention.
- Open decisions: whether `GlobalManager` derives from `GameManager` or gets its own base (own base avoids implying scene-registration semantics); editor/React exposure deferred until the runtime design lands.
- Anchors: `Engine/Runtime/GameManager.cs:11-40`; `Engine/Runtime/ManagersManager.cs:10-65`; host scene switching per `docs/05-runtime.md`.

### [ ] BF34 — Global variables / state store — DEFERRED PENDING BF33

- **Status:** Deferred pending the BF33 design decision. Recommended shape (pending user confirmation): **typed primitives + per-key change events + versioned save-state DTO**. User confirmation of the shape and save integration still pending (2026-12-10).
- Concept: a game-owned key→value bag that exists independently of any scene — scenes come and go, the store lives above them (`store.Set<int>("player.gold", 250)`, `store.Get<int>("player.gold")`, `store.Subscribe("player.gold", handler)`).
- Value typing tiers: *string KV* (`Dictionary<string,string>`, parse on read — trivial to serialize but no useful change events, every consumer casts/parses, typos fail silently); *typed primitives (recommended for Beta)* — `Dictionary<string, TypedValue>` where `TypedValue` is a tagged union of `string/int/long/float/bool` (maybe `Guid` for asset refs); type-safe reads, serializable as tagged YAML scalars, small, per-key change events; *arbitrary objects* — powerful but reintroduces the `ComponentSerializer` public-member trap for user types and the biggest save-versioning risk, post-Beta.
- Change notifications: `Set` fires a per-key changed event so GameEvent hooks can subscribe — "when `player.gold` changes" becomes a trigger without polling; this is the difference between the typed store and the plain KV option.
- Persistence: the store serializes to a versioned DTO exactly like scenes/databases, so a save file captures global state — this is the deferred "`GameManager`-owned save state" decision landing. Session-only (cross-scene, not cross-restart) is the cheaper fallback if save state is deferred further.
- Runtime flow: ① host creates the store (or the game's bootstrap does) before the first scene activates; ② scripts/components reach it through the engine context (`SessionGlobals`/`IEngineContext` — no statics), a convenience accessor like `Context.GlobalState` keeps call sites short; ③ `Set` fires per-key change events, GameEvent hooks subscribe; ④ B2 dialogue consumes it — nodes read variables for conditions (`gold >= 100`) and write them as action effects (`gold -50`); B2's spec already assumes this store exists.
- Editor surface (later, not day one): first slice is runtime-only — store → events → B2 consumes → save DTO; later a React tool listing live variables during play-mode simulation, then a "declared variables" definition asset so designers see an intended schema instead of grepping scripts.
- Pitfalls to design around: missing keys — `Get<T>` on an unset key uses `TryGet` or throws loudly, silent defaults are how state bugs hide; editor simulation — the React viewport simulation needs its own store instance so editor playtesting never mutates real session state; key discipline — plain strings invite typos, the declared-variables asset is the eventual fix, Beta can live with convention + the editor tool reading live keys.
- Verification (when implemented): round-trip test — set typed values → serialize save-state DTO → load → identity; scene-transition test — set values in scene 1 → switch scenes → values intact (BF33 A) or carried (BF33 B); change-event test — subscriber fires on `Set`, not on unchanged writes; serialization/DTO changes follow the standing rules: `./scripts/build.ps1` + scratch saved-scene round-trips (never `HierarchyTest.scene`).

### Phase 9 — Runtime Asset Lifecycle

### [ ] BF35 — Asset count tracker + mark/sweep unload at scene boundaries

- **Status:** Accept when loaded content assets are tracked (per-type counts, estimated bytes, last access) and scene unload/switch sweeps (dispose + evict) assets no longer referenced by any active scene's components. Today nothing unloads at runtime: `AssetManager` is a static path/key utility only (`Engine/Utilities/AssetManager.cs:17`), scene unload only drops registrations (`Engine/Runtime/SceneManager.cs:84-89`), and no `ContentManager.Unload()` call exists in the repo — the sole budgeted cache is the tilemap chunk LRU (`Engine/Gameplay/TileMapChunkCache.cs:51-60`).
- Shape: `TrackedContentManager : ContentManager` in `Engine/Runtime/` records `{key, type, instance, approxBytes}` on `Load<T>`; per-asset unload = dispose + evict from the protected `LoadedAssets` dictionary (stock MonoGame has no per-asset unload; disposing without evicting re-serves a disposed instance). Hot-reload throwaway managers (`ShaderComponent.cs:181`; `LightingSystem.cs:1345`) stay untracked. New `IAssetUser { EnumerateAssetKeys(); }` in `Engine.Core.ECS`, implemented by the lazy-loading components (`SpriteComponent.cs:192-208`; `ShaderComponent.cs:182-186`; `TextureLight2D.cs:112`; `UICanvasComponent.cs:78`; `AudioPlayback.cs:99`; `TileMapRenderSystem.cs:1195`); sweep runs only in host scene unload/switch paths (`GameHost.cs:213-216, 283`) — mark = active-scene keys + pinned globals (audio bank, default font), sweep the rest, log summary. Never sweep mid-scene.
- Constraints: `Engine.Desktop.Host/MonoGameFrameRenderer.cs:76-77` swaps in the tracked manager — component signatures unchanged, no `Engine.Core` → editor dependency, no editor UI (WinForms frozen). On-demand `CollectNow()` + host readout deferred. Verify: `Engine.Tests` tracker/sweep units; manual scene-switch smoke on a scratch copy of `D:\GameDevelopment\TestFolderEngine\TestProject\` (no disposed-texture regressions, counts drop).

## Refactor Backlog (unscheduled inventory — consolidated 2026-12-10 from the deleted `13-refactor-todo.md`)

**Status:** Non-scheduled backlog, not a checklist. Effort: `S` < 1h, `M` hours, `L` day+. AX4 query planner landed as **A17** (accepted 2026-12-04, [archive/14-alpha-todo.md](archive/14-alpha-todo.md)). WinForms is frozen — carry forward requirements, never WinForms code.

### Script-loading requirements for the React host

- Single collectible `AssemblyLoadContext` + `TypeResolver.SetPreferredAssembly`; no default-context byte reloads (`Editor/Utilities/ScriptAssenblyManager.cs:23-80`).
- Canonical paths from `ProjectPaths` + manifest overrides (`Engine/Runtime/ProjectPaths.cs:12-43`, `EngineContext.cs:83-86`).
- Single gameplay type provider; assembly reload sets `ReloadRequired` and requires `scene.reload` rather than rehydrating live instances (`GameHost.cs:249-288`).
- Inject `IEngineContext`/`SessionGlobals`; avoid static globals.

### Open items (not covered by BF items)

- TypeResolver — scope `FindType` to the injected assembly provider instead of an `AppDomain` scan on miss (`Engine/Utilities/TypeResolver.cs:27-108`, Med/M).
- Serialization — decide the hardcoded 7-system exclusion; add a version-migration hook; build the manifest UI in React (`SceneSerializer.cs:112-121`; `SerializationVersion.cs:12-22`; `ProjectManifest.cs:42-118`, Med/M; BF36/BF37 above cover the version-default/guard portion).
- ECS — `HashSet` for `AddChild`/`SetParent` membership checks (`GameObject.cs:99-124, 170-206`, Low/S).
- Lifetime & Editor — unhook component events on destroy; cache the editor overlay entity view (`GameObject.cs:370-401`; `PhysicsBodyComponent.cs:84-93`; `EditorRenderService.cs:26-31`, Low–Med/S–M).
- SG1 followups (previously queued here): derive `EditorBackendHostTests` command count from the expected-ID array; reconcile the `docs/00-status-and-scope.md` built-in tool count (says 20, manifest has 22); decide on unused `SceneGraphNodeDto.IsActive/Order` fields.

### Covered by BF items (do not duplicate)

- `EntityUpdate` deltaTime=0 / non-generic `RemoveComponent` → BF1, BF6; collision callback overload → BF8; `*.database` copy-wildcard decision → BF20; performance table → BF24–BF31 (EntityManager BF25, SpriteRenderSystem BF26, TransformSystem BF27, Script/Physics caches BF28, UI rebuilds BF29, serialization perf BF30, Or/Not indexing BF31).

### Already sound — do not touch first

Incremental warm caches (`SystemsManager.cs:122-150`), capped fixed-step catch-up (`:171-193`), `TypeResolver` hit cache (`TypeResolver.cs:10-25`), `GameEvent` delegate cache (`GameEvent.cs:26-44`). Verification constraints (scratch TestProject copies, never `HierarchyTest.scene`; `./scripts/build.ps1` + round-trips after serializer changes; `MockGame`/`.mgcb`/WinForms rules) are the standing BF-series constraints at the top of this document.



## See also

[00-status-and-scope.md](00-status-and-scope.md) · [10-known-issues.md](10-known-issues.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)
