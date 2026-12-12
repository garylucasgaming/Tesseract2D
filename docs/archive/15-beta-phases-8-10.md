# 15a — Beta Phases 8–10 detail (accepted 2026-12-10)

Full detail for the items collapsed into [15-beta-todo.md](../15-beta-todo.md) ("Completed Phases 8–10"). Same standing constraints as the BF series: scratch copies for round-trip tests, `Engine/` (`Engine.Core`) decoupled from the editor, no static globals, `MockGame` untouched. Final suite state: `Engine.Tests` **763/763**, `Editor.Backend.Tests` **590/590**.

## Phase 8 — GlobalManager (game-wide, non-scene state)

### BF33 — GlobalManager: game-wide manager registry — outcome

- `Engine/Runtime/GlobalManager.cs:10-52` — new base class `GlobalManager`: same `Initialize/Update(deltaTime)/Shutdown` contract as `GameManager`, plus `IsActive` and a `Runtime` back-reference set at registration. No `ContextScene`, no `IsPersistent` — scene-registration semantics are structurally impossible.
- `Engine/Runtime/GameRuntime.cs:14` — sealed, host-owned, zero statics. Registry with `Register` (rejects duplicate concrete types, mirroring `ManagersManager.AddManager`), `Unregister` (shuts down once if initialized), `GetManager<T>`, `GetRegisteredManagers`, idempotent `Initialize/Update/Shutdown`. `Shutdown` mirrors `SceneManager.ShutdownSceneManagers` semantics: tears down every registered manager exactly once, inactive included, and leaves registrations in place for re-initialization.
- Host wiring: `GameHost.cs` — `Runtime` property created in the ctor next to `Session`/`Scenes`; `Runtime.Update(deltaTime)` ticks before the scene loop and before the zero-active-scenes early return (global managers tick regardless of scene state); `Runtime.Shutdown()` after `Scenes.ShutdownAllSceneManagers()`.
- Tests: `Engine.Tests/GameRuntimeTests.cs` — lifecycle-through-host, tick-with-zero-active-scenes, inactive-manager shutdown, duplicate-register rejection, transition survival.

### BF34 — Global variables / state store — outcome

- `Engine/Runtime/GlobalStateStore.cs:17` — `TypedValueKind` enum (`String/Int/Long/Float/Bool/Guid`); `:26-148` — `TypedValue` tagged-scalar struct with kind+value equality and `SerializeScalar`/`ParseScalar` helpers.
- `GlobalStateStore` (`:176`): `Set<T>/Get<T>/TryGet<T>/Remove/Clear/Subscribe` + global `ValueChanged`. `Set` suppresses the event on an unchanged write (kind-aware equality); `Remove`/`Clear` raise change events (subscribers see removal via `TryGet == false`). **Unset-key semantics chosen: `Get<T>` throws `KeyNotFoundException`** (message points soft callers to `TryGet`); `TryGet<T>` returns false for unset and type-mismatch reads; widening reads (int→long, int/long→float) accepted, narrowing/mismatch throws `InvalidCastException`.
- `Engine/Runtime/GlobalStateSerializer.cs:14-42` — `GlobalStateFileDto`/`GlobalStateEntryDto` (tagged YAML scalars: `Key`/`Type`/`Value`); `:50-63` — `FormatVersion = 1` pin (DTO default references the pin, never `SerializationVersion.Current`), `DefaultFileName = "GameState.gamestate"`, `GetDefaultPath(projectRoot)`; `:71-135` — `Save` (keys sorted Ordinal for deterministic diffs) / `Load` (missing file → empty store; unknown type tag throws; `SerializationVersion.Validate` on load — missing `Version` reads as oldest).
- Reach-through: `SessionGlobals.cs:51-57` — `SessionGlobals.GlobalState` settable property; `GameHost.cs` ctor points it at `Runtime.GlobalState`. `IEngineContext` left untouched so no editor bridge implementor was disturbed. Editor/React tooling, declared-variables asset, and B2 dialogue consumption remain deferred by decision.

### Phase 8 deferred decisions (open, for the user)

1. **Default `.gamestate` location**: landed as `<projectRoot>/GameState.gamestate`. No repo save-file convention exists yet (`Config/` is input overrides); rehome to a `Saves/` folder when a save-system phase lands.
2. **No host save/load flow**: nothing auto-loads `.gamestate` on startup or auto-saves on shutdown — game bootstrap owns that per the BF34 flow; `Save`/`Load` are the primitives.
3. **Change-event shape**: plain C# `Action<string>` per-key + global `ValueChanged`. GameEvent-system bridging not built (B2 territory).
4. **Editor simulation isolation** (own store instance for React viewport playtesting): deferred with editor tooling; instance-owned store already makes a second instance trivial.
5. **Long→float widening** is lossy above 2²⁴; allowed and documented, on the assumption store floats are display/interp values.

## Phase 9 — Runtime Asset Lifecycle

### BF35 — Asset count tracker + mark/sweep — outcome

- `Engine/Runtime/TrackedContentManager.cs` — `TrackedContentManager : ContentManager` records `{key, type, instance, approxBytes, lastAccessUtc}` on `Load<T>` (`Track` :78); per-asset unload = dispose + evict from the protected `LoadedAssets` dictionary (`Evict` :90); `SweepUnreferenced` :109 with keep-set seam; cache-key eviction :146-169 (case-insensitive fallback scan because MonoGame normalizes cache keys privately).
- `Engine/ECS/IAssetUser.cs` — `EnumerateAssetKeys()` **plus `ReleaseLoadedAssets()`** (second member added beyond the record's shape — decision #1 below). Implementers: `SpriteComponent.cs:225`, `ShaderComponent.cs:284`, `TextureLight2D.cs:125`, `UICanvasComponent.cs:354`, `AudioPlayback.cs:112` (via `AudioSystem.cs:322`), `TileMapRenderSystem.cs:1208`. Hot-reload throwaway managers (`ShaderComponent`, `LightingSystem`) stay untracked.
- Scene-level walk: `GameScene.CollectAssetKeys` `GameScene.cs:171`, `GameScene.ReleaseAssetCaches` `GameScene.cs:216` (components + systems + tilemap renderer).
- Sweep wiring: `GameHost.cs` — `TrackedContent` property :73, `SweepUnreferencedAssets` :313, called from `DeactivateScene` :285, `UnloadScene` :293, `ClearScenes` :301, and the scene-switch paths (`LoadScene` :109/:127, `LoadManifestScenes` :241, right after `Scenes.Clear()`). Every call site is a scene boundary — never mid-scene.
- Safety: after sweeping, `ReleaseAssetCaches()` runs on every registered-but-inactive scene so their lazy-load flags can't serve disposed GPU/audio instances on re-activation; active scenes' caches untouched (all their keys are marked).
- Swap-in: `Engine.Desktop.Host/DesktopGame.cs` (~:93) constructs the tracked manager and passes it to `MonoGameFrameRenderer` + `_host.TrackedContent`. Component signatures unchanged.
- Log summary: one `Log.Info` per boundary sweep, e.g. `[Assets] scene.unload: swept 9 asset(s) (~3.1 MB freed) — 7 Texture2D, 2 SoundEffect; kept 14 (~6.2 MB) for the active scene(s).` Byte estimates deliberately approximate (texture w·h·4, audio duration × 44.1 kHz × 16-bit stereo, font/effect flat-ish).
- Pins: mark set = every active scene's `EnumerateAssetKeys()` (includes live audio banks; deactivated scenes' clips sweep after their systems shut down). **No engine-owned default font exists today** (`Load<SpriteFont>` appears once, label-driven) — the keep-set parameter is the pin seam if one appears.
- Tests: `Engine.Tests/TrackedAssetSweepTests.cs` (track/evict/sweep-mark/host-boundary/inactive-cache-release). Manual scene-switch smoke confirmed by the user 2026-12-11 (no disposed-texture regressions).

### Phase 9 riders (follow-ups folded in from Phases 8/10)

- Prefab instantiate resolve pass now receives the registry: `PrefabRuntime.cs:177` (passes `scene.Database`, same as `SceneSerializer.cs:466`).
- `Engine/Runtime/GameManager.cs` — dead usings cleaned (rider from Phase 8).
- Lazy database folder-load path covered: `CrossDatabaseReferenceRewireTests.SceneLazyDatabaseFolderLoadRewiresCrossFileReferences` — the lazy path was cheaply testable.

### Phase 9 deferred decisions (open, for the user)

1. **`IAssetUser` second member (`ReleaseLoadedAssets()`)** beyond the record's `{ EnumerateAssetKeys(); }`. Default choice: single interface, two members — the mark set disposes inactive scenes' assets, and without a release hook those scenes serve disposed instances on re-activation. Alternative (second interface / reflection flag resets) rejected.
2. **Audio pin granularity**: active scenes' bank keys are marked; deactivated scenes' clips sweep after system shutdown. Softer grace-period variant deferred.
3. **`LoadScene`/`LoadManifestScenes` switch path sweeps everything** (empty mark set at that instant). Record named only `DeactivateScene`/`UnloadScene`; the switch paths are scene boundaries by construction. Narrower reading = one-line revert at `GameHost.cs:109/:127/:241`.
4. **On-demand `CollectNow()` + host readout**: deferred per the record; tracker exposes `TrackedAssets`/`TotalApproxBytes` for the future readout.
5. **Prefab-instantiate round-trip test**: not added — needs a serialized `.prefab` fixture with a `DatabaseReference` payload; registry resolve is covered by the cross-database tests (incl. the lazy path). Dedicated fixture = separate small task.

### Phase 9 follow-ups noticed (not landed)

- `UICanvasComponent.cs:90-94` — duplicate `sprite.isSpriteLoaded = true` after `LoadSprite` already sets it (harmless).
- `SpriteRenderSystem.LoadSprites` (~:449-463) — per-render-pass `isSpriteLoaded` re-check; a dirty-mark push model would avoid the per-frame loop.
- `TrackedContentManager` eviction fallback scan could become a direct lookup if MonoGame ever exposes its cache-key normalizer.

## Phase 10 — Serialization / Databases follow-ups

### BF40 — Cross-database DatabaseReference re-wiring registry — outcome

- `Engine/Runtime/IDatabaseRegistry.cs:21,28` — `GetDatabaseById(Guid)` / `FindRowByAssetId(Guid)`; `DatabaseManager : IDatabaseRegistry` — its existing `Databases` list is the by-ID registry, populated on load. Registry injection went through the *existing* instance paths (method params, `GameScene.Database`, `GameHost.LoadScene(database:)`) rather than a new `IEngineContext` collection — `DatabaseManager` already is the per-session registry; a second registry on the context would split state.
- `Engine/Collections/Database.cs:46` — `PendingReferenceRewires` (same pattern as `PendingDataEntries`): rows whose cross-file refs couldn't resolve at import.
- Resolve pass: `ComponentSerializer.cs:743` (Database `$ref` re-wires after the same-file fast path), `:771` (pure row `$ref` falls back to `FindRowByAssetId`); `:855` — unresolved-ref detector (deep-walks lists; scene refs and malformed refs never flagged). Threaded through `DatabaseSerializer.cs:302-307`; deferred rewire pass in `DatabaseManager.cs:76,104-130` after every load (load-order independent; still-dead refs stay dangling without pending buildup); `SceneSerializer.cs:462` passes the registry to scene pass 4.
- Tests: `Engine.Tests/CrossDatabaseReferenceRewireTests.cs` — target-loads-first, owner-first parking, alphabetical folder load order, dead-GUID stays dangling.

### BF41 — Pin ProjectManifest save-path version stamp — outcome

- `ProjectManifestSerializer.cs:66` — save path stamps `manifest.Version = ProjectManifest.FormatVersion` (low-risk pin, consistent with the DTO default), not `SerializationVersion.Current`.
- New source-scan guard `NoSerializerStampsVersionFromSerializationVersionCurrent` in `SerializationSourceScanTests.cs`.

### BF42 — NoiseGraphSerializer version guard — outcome

- `NoiseGraphSerializer.cs:24` — `public const int FormatVersion = GraphSerializer.FormatVersion;` (a `.noise` file is a graph file; alias documents the coupling instead of forking the format — decision below). Load path: `GraphSerializer.Load(path, out var version)` (new overload, `GraphSerializer.cs:136-142`) → `SerializationVersion.Validate(version, "NoiseGraph", path)`. Legacy `.noise` files without a `Version` member read as the pinned default (oldest) and load cleanly.
- Scan set extended: `"NoiseGraphSerializer.cs"` added to `SerializerFilesWithValidate`. Tests in `NoiseGraphSerializerTests.cs` (legacy-load-as-oldest, alias-stays-pinned).

### Phase 10 deferred decisions (open, for the user)

1. **Registry injection vehicle**: implemented on `DatabaseManager` via existing instance injection instead of an `IEngineContext`/`SessionGlobals` collection. If the context surface is wanted anyway, expose it as a property backed by the same manager instance in host wiring (small follow-up).
2. **Dead-reference retry policy**: rows pointing at a database GUID that never loads are retried on every subsequent load (palette-sized cost). Drain-once would break load-order independence. Add a retry cap later if unwanted.
3. **BF42 pin semantics**: `.noise` version is an alias of the graph DTO version, not a distinct schema. A *distinct* noise schema version would be an on-disk format fork.
4. **Cross-file row-ref ambiguity**: a `$ref` carrying only `AssetId` resolves by scanning all loaded databases (first-loaded wins on collision). Theoretical today (engine-generated GUIDs); would need a `DatabaseId` field if AssetIDs ever become user-editable.

### Phase 10 follow-ups noticed (not landed)

- `Editor/DatabaseViewer.cs:25` — creates its own `new DatabaseManager()`, a second registry detached from the project's. WinForms frozen; moot at BF32 deletion.
- `Database.Clone()` (via string round-trip) passes no registry — a clone's cross-file refs can't rewire; fine for self-contained clones, tied to the registry-injection decision.

## BF39 — Document the three version axes — outcome

- `docs/03-projects-and-serialization.md` §2 — new bullet above the BF36 versioning bullet: `SerializationVersion.Current` (=1) is the YAML DTO `Version` ceiling (file-format loadability only); `ProjectManifest.EngineVersion` is a free-form informational string (display data, never validated; `ProjectService.ResolveEngineVersion` prefers the assembly informational version); `GameSpace.EngineVersion` is a serialized runtime DTO string (default `"2026.1"`, not compared against the manifest).
- Noticed (not landed): the same §2 bullet doesn't mention the separate pinned `ProjectManifest.FormatVersion` (`ProjectManifest.cs:60`); `Editor/Utilities/ScriptAssenblyManager.cs` filename typo "Assenbly" is on disk and correctly mirrored by doc anchors.

## Still deferred

- [x] BF31 — Or/Not query indexing — closed 2026-12-11 (`Engine.Tests` 776/776). Implemented rather than left parked, to close the Beta queue. Per-composite-query entity-result cache on `EntityManager` (`_compositeQueryCache`, fields `Engine/ECS/Managers/EntityManager.cs:31-56`, read `:315-329`, scan-fill `:338-359`, helpers `:430-497`), LRU-capped at 64 so ad-hoc query instances can't grow it unboundedly. The cached set is active-agnostic (predicate matches; `GetQuery` filters `isActive` at read, so activation toggles need no reconciliation). Invalidation mirrors BF25's event-driven lifecycle: single-entity reconcile on `AddEntity`/component add/remove (`:73-76`, `:166-170`, `:186-189` — reconcile runs before `OnComponentRemoved` fires so listeners observe a consistent cache); destroy is an unconditional prune (`RemoveEntity` `:137-141`), covering the `GameObject.Destroy` child cascade. Exact-match fast path untouched. Tests: `Engine.Tests/CompositeQueryCacheTests.cs` (13, deterministic via `CompositeQueryScanCount` diagnostic counter). Perf probe (scratch, 2,001 entities): 0.831 → 0.040 ms/eval (~20×; remaining cost is the active-filtered snapshot copy); mutation churn 0.245 ms/mutation including pre-existing bookkeeping. Deferred micro-allocs (reported, not landed): `GetBucketSnapshot` per-call list+HashSet alloc; cache-hit result-copy per `GetQuery`; `SystemsManager.OnEntityChanged` could read the cache but coupling isn't worth it at O(systems) mutation cost.

## Appendix — BF32 / Phase 11 WinForms removal inventory (2026-12-10, read-only)

**Executed 2026-12-11.** Outcome: the `Editor/` project deleted (~60 tracked files incl. `CodeTemplateGenerator.cs`, whose only consumer was inside the removed project); `Editor/Templates/**` moved to `Editor.Backend/Templates/` with csproj/`ProjectFileCommands`/test path updates; `Tesseract2D.sln` (13 projects) + `scripts/build.ps1` drop `Engine.Editor`; `docs/07-editor-internals.md` archived with link re-points across `docs/00–10,16`, `README.md`, and the `t2d-content-build` skill doc; `docs/00` updated to Photino/React sole-editor phrasing. Verification: `Engine.Tests` 763/763, `Editor.Backend.Tests` 590/590; remaining `System.Windows.Forms` hits exactly the two KEEP items. Not-ours note: 1 pre-existing `Engine.Frontend.Tests` `AnimTreeBundleTests` failure from in-flight uncommitted anim-tree work.

Assessment only — removal NOT executed. Bottom line: **removal is clean**; one WinForms project (`Editor/Engine.Editor.csproj`, referenced by nothing else in the solution), no engine/host/test/MockGame dependencies.

- **DELETE (pure WinForms, ports already verified in Editor.Backend):** `Form1.*` (4 files), `Program.cs`, `Tesseract2DLauncher.*` (create/open logic already re-homed at `Editor.Backend/Projects/ProjectService.cs:79-85`), `ComponentCardFactory.cs` (replaced by `PropertySchemaService`), `FilteredPropertyWrapper.cs` + `PropertyWrappers/*` (14), `DatabaseViewer.*`, `DatabaseDialog.cs`, `MGWindowControl.cs`, `MGWindow/Services/*`, `Controls/SampleControl.cs`, `GizmoRenderer.cs`, `TextSearchBarControl.*`, `Theming/*`, `TextBoxExtensions.cs`, `ScriptCompiler.cs` + `ScriptAssenblyManager.cs` (ported to `GameplayScriptService.cs:34-43`), `EditorContextManager.cs` (WinForms-only static shim), `Utilities/ProjectMetaData.cs`, `DatabaseAssetChoice.cs`, `NewProjectOptions.cs`, `Engine.Editor.csproj` + sln entry.
- **MOVE first:** `Editor/Templates/**` → `Editor.Backend/Templates/` (runtime file dependency: `Editor.Backend.csproj:9-12` copies them; `ProjectFileCommands.cs:689-700, 810, 831` read them) — update csproj + fallback path + tests.
- **KEEP-BLOCKED (needs a user call):** `Editor/Content/*` fallback consumers (missing-texture fallback may be referenced by engine/content paths); `docs/07-editor-internals.md` (declared behavioral reference — archive, don't delete); `Engine.Multiplatform.WinForms.DX11` (game *runtime* platform, KNI — not editor; out of BF32's "sole editor" acceptance unless user rules otherwise); backlog item at `docs/15:159` (`EditorRenderService.cs:26-31` overlay caching — re-point to the Editor.Backend viewport renderer or retire with the file).
- **KEEP:** `Engine.Frontend` `System.Drawing` usage (Photino/Win32 interop only, no WinForms package).
- **Delete order:** ① zero-entanglement controls/POCOs → ② ported script/viewport stack → ③ Form1 partials + inspector/launcher → ④ Templates move + path updates → ⑤ sln entry + folder + doc re-points (`docs/00:3,9,29,47`, `docs/15` anchors, archive `docs/07`), confirming `docs/08` Partial/Stub gaps (EyeDropper, public build jobs, tool-window placement, pixel-acceptance) are accepted as React-host backlog, not WinForms blockers.
