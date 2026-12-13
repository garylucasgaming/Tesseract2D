# 18 — Beta TODO Plan

**Status:** `Archived` — implementation plan for the [archive/15-beta-todo.md](archive/15-beta-todo.md) queue, agreed with the user 2026-12-10. This doc records *decisions and approach*; the queue and acceptance criteria remain in [archive/15-beta-todo.md](archive/15-beta-todo.md). **The Beta v1 queue closed 2026-12-13 (BF1–BF42 and the post-Beta residue landed); this plan is historical.**

## Global decisions

- **Order:** doc order with the natural dependency chain (BF19 → BF20; BF36 → BF37; BF24 gates BF25–BF31; BF33 → BF34). Phases 1–3 (BF1–BF14, BF36–BF38) landed 2026-12-10 and are recorded as done in [archive/15-beta-todo.md](archive/15-beta-todo.md); the remaining items follow doc order from Phase 4 onward.
- **BF32 (WinForms removal)** happens after BF23 as its own dependency-separation workstream (workflow below).
- **Standing constraints (every item):** scratch copies of `D:\GameDevelopment\TestFolderEngine\TestProject\` for round-trips (never `HierarchyTest.scene`); `MockGame` untouched; `Engine.Core` stays decoupled from the editor; `./scripts/build.ps1` + targeted `Engine.Tests` after serializer changes.
- **User feedback channel:** recovery surfaces via the built-in `LogBridge` → `LogEntryReceived` editor event plus one aggregate warning per recovered file, and `RecoveredLoadRegistry.PrepareSave` writes `<file>.bak` from the recorded original bytes before overwriting (`EditorSceneSession.cs:1323,1359`; `Editor.Backend/Serialization/RecoveredLoadRegistry.cs:59-81`). Dropped-member warnings surface through the built-in `Log` — the React editor console renders it. Canonical record: BF38 in [archive/15-beta-todo.md](archive/15-beta-todo.md).

## Phase 1 — ECS / Lifecycle (BF1–BF6)

All mechanical, one pass each:

- **BF1** — `Engine/ECS/SystemsManager.cs:355`: thread the loop's actual deltaTime into `EntityUpdate`; verify with an accumulating component in a play-mode smoke scene.
- **BF2** — grep for external `Parent =` assignments first, then make `Parent` getter-only with `SetParent` as the single entry point.
- **BF3** — removal guard for `TransformComponent` in `GameObject.RemoveComponent` with a clear invariant message.
- **BF4** — `OnDestroy` fired symmetrically with `OnEnabled/OnDisabled` in `Destroy()`, including the child cascade; test destroys a parent and asserts child components get the callback.
- **BF5** — the host-owned activation path writes `GameSpace.ActiveScene`.
- **BF6** — non-generic `RemoveComponent` runs the same disable/unhook path as the generic one.

*Sequencing note:* BF4's cascade hook is the natural place to also add BF15's triple sweep — land them in the same edit region.

## Phase 2 — Physics (BF7–BF8)

- **BF7** — `Offset` is applied at body construction (all three `CreateShape` overrides translate the shape geometry; `CreateShape` is called only from `Initialize`, `ColliderComponent.cs:138` — no live-rebuild path exists, so play-mode edits do not rebuild the body). Verify collision shapes move correctly on scratch scenes. The owed manual play-mode check (scratch scenes with non-zero `Offset`) is recorded in the BF7 entry in [archive/15-beta-todo.md](archive/15-beta-todo.md).
- **BF8** — additive `Action<CollisionContact>` overload. The `CollisionContact` record exposes `otherCollider`/`otherFixture`/`otherBody`/`contact` plus `OtherWorldPosition` and `Manifold` (`Engine/ECS/CollisionContact.cs:12-38`); there is no `OtherGameObject` — tilemap fixtures carry no Tag, so `otherCollider` is null there while fixture/body stay populated. The existing `Action<GameObject>` stays for compat (owner-as-sender). The `CollisionContact` type lives in `Engine.Core` so BF28's contact-log gating can reuse it later.

## Phase 3 — Serialization / Databases (BF9–BF14, BF36–BF39)

- **BF9** — `DatabaseReference` serializes on save; `DataReference` writes a real owner ID; `Engine.Tests` round-trip contract test proves save→load identity. A reference to a missing database entry on load resolves to **null/placeholder + warning** (lenient-load philosophy); save never invents dangling IDs.
- **BF10** — unsupported-member skips log via the built-in `Log` (visible in the React console), naming the component type + member.
- **BF11** — `[Ignore]` matched by real attribute type first, name-string check kept as fallback.
- **BF12** — fix `Component.tmpl`/`DataComponent.tmpl` to say public members are serialized.
- **BF13** — `$ref` reads case-insensitively (legacy files), writes canonical full names.
- **BF14** — `GetComponent(string)` case-insensitive; `Clone()` deep via serializer round-trip; unresolved `DataType` creates a **placeholder database + warning** that re-resolves if the type appears later.
- **BF36** — pinned per-format versions as **per-DTO constants**: `public const int FormatVersion = 1;` on each root DTO, mirroring `GameplayInputActionMapSerializer`. A missing `Version` member deserializes as the oldest format version. Contract test covers all 12 root DTOs; existing future-version-throws coverage stays green.
- **BF37** (after BF36) — source-scan guard test over `Engine/Serialization/*.cs`: every serializer must call `SerializationVersion.Validate` on its load path; no root DTO initializer may reference `SerializationVersion.Current`.
- **BF38** — lenient loads that performed recovery trigger a `<file>.bak` of the original bytes before the next save; the recovery is reported through the built-in `Log` (`LogBridge` → `LogEntryReceived` editor event plus one aggregate warning per recovered file). Editor opens stay lenient (no strict-by-default change). Verify: save a scene, hand-edit a `Version`/member to force recovery, load, save, confirm `.bak` holds the original bytes. Canonical record: BF38 in [archive/15-beta-todo.md](archive/15-beta-todo.md).
- **BF39** — doc-only: document the three version axes in `docs/03-projects-and-serialization.md`.

## Phase 4 — GameEvents (BF15–BF18)

Mechanical per their acceptance criteria:

- **BF15** — destroy-time sweep of stale triples (incl. child cascade) + save-time dangling filter as safety net.
- **BF16** — editor descriptor + runtime converter both use full names; legacy short names read as fallback.
- **BF17** — editor dropdown and runtime both search inherited methods (runtime behavior wins; dropdown becomes a superset).
- **BF18** — swallowed exceptions in dispatch log with full detail; dispatch continues.

## Phase 5 — Content / Build (order matters: BF19 → BF20)

- **BF19** — all content paths (builder output `Content/Bin`, `Content.RootDirectory`, `AssetManager` BinPath) **derive from `ProjectPaths`** — one source of truth; the three conflicting roots collapse into it.
- **BF20** — raw-copy wildcard `IncludeCopy` rules in `DynamicBuilder` are generated from a **central extension list** in engine code (`.database`, `.shaderfx`, graphs, curves, noises, timelines, animtrees, tilerules, materials, …). New extensions are added once. Audited against where a *built* game resolves its asset roots. Raw copy only — no XNB.
- **BF21** — delete `Engine.Content/BuildContent.targets` after verifying unimported; mark resolved in `docs/09-build-and-content.md`.
- **BF22** — `AssetPathProvider` resolves paths via `ProjectPaths`/engine context instead of hardcoding `SavedGameProjectData`.
- **BF23** — `CodeTemplateGenerator` accepts both `"cs"` and `".cs"`; empty-file failure mode gone.

## Phase 6 — Performance (BF24 → gated items)

- **BF24** — profiling session on a real scene using an **in-engine per-system frame-timing sampler** added to the engine loop (collects ms per system per frame); deep-dive with `dotnet-trace` where numbers look wrong. Results gate BF25–BF30.
- **BF25–BF30** — design questions deferred until BF24's numbers say which bottlenecks are real.
- **BF31** — stays deferred unless profiling shows real cost.

## Phase 7 — WinForms Removal (BF32, after BF23) — EXECUTED 2026-12-11

Executed per this workflow (dependency scan → reuse audit → separation → delete); outcome recorded in [archive/15-beta-todo.md](archive/15-beta-todo.md) BF32. Historical plan text below.

User-agreed workflow:

1. **Dependency scan** of the WinForms surface (`Form1`, `ComponentCardFactory`, `PropertyGrid` private reflection, `ScriptAssenblyManager`) for anything used elsewhere in the engine → list what must move.
2. **Reuse audit** — identify reusable pieces and their new homes (per the React-host script-loading requirements in the backlog section of [archive/15-beta-todo.md](archive/15-beta-todo.md)).
3. **Separate dependencies** — move/extract what is needed into non-WinForms locations.
4. **Delete** WinForms; the Photino/React host is confirmed as sole editor. WinForms bug-fix items stay dropped.

## Phase 8 — GlobalManager (BF33–BF34)

- **BF33** — new dedicated **`GameRuntime` object**. The game's bootstrap creates it; it owns the global manager registry (game-wide managers with their **own base class** — not derived from `GameManager`), is handed to the host, and scripts reach it via `IEngineContext` — no statics, the editor never touches it. The host updates it next to scene updates. `IsPersistent` stays inert for now. Rationale: the global manager is for *games*, not the editor — the host is built with the game, so game-wide state belongs to the game runtime, not the editor or the host shared surface.
- **BF34** — typed-primitive store owned by `GameRuntime`, reached via `Context.GlobalState`:
  - `Dictionary<string, TypedValue>` where `TypedValue` is a tagged union of `string/int/long/float/bool` (maybe `Guid` for asset refs).
  - `Set` fires per-key change events; GameEvent hooks subscribe ("when `player.gold` changes" becomes a trigger without polling).
  - Missing keys: loud `TryGet`-or-throw policy — no silent defaults.
  - **Persistence: a versioned `.gamestate` YAML file** — a new serializer following the BF36/BF37 conventions (own DTO + `FormatVersion` constant + `SerializationVersion.Validate` + round-trip test).
  - Editor simulation uses its own store instance so editor playtesting never mutates real session state.
  - B2 (dialogue) consumes it: nodes read variables for conditions and write them as action effects.
  - *Open point (resolve when implementing):* exact location/naming of the `.gamestate` file (saved-game data directory via `ProjectPaths`) and whether it is per-save-slot or one-per-game.

## Phase 9 — Asset Lifecycle (BF35)

- `TrackedContentManager : ContentManager` in `Engine/Runtime/` recording `{key, type, instance, approxBytes}` on `Load<T>`.
- Per-asset unload = dispose + evict from the protected `LoadedAssets` dictionary (stock MonoGame has no per-asset unload; disposing without evicting re-serves a disposed instance).
- New `IAssetUser { EnumerateAssetKeys(); }` in `Engine.Core.ECS`, implemented by the lazy-loading components listed in [archive/15-beta-todo.md](archive/15-beta-todo.md).
- Sweep runs only in host scene unload/switch paths: mark = active-scene keys + **pinned globals (audio bank + default font)**, sweep the rest, log a summary. Never sweep mid-scene.
- Hot-reload throwaway managers stay untracked. No editor UI; on-demand `CollectNow()` + host readout deferred.
- Verify: `Engine.Tests` tracker/sweep units + manual scene-switch smoke on a scratch copy (no disposed-texture regressions, counts drop).

## See also

[archive/15-beta-todo.md](archive/15-beta-todo.md) · [00-status-and-scope.md](00-status-and-scope.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md)
