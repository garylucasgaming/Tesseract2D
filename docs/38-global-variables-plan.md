# 38 — Global Variables Plan

Plan for exposing the engine's existing global state (`GlobalStateStore`) to users as an authoring tool plus a public runtime access surface: project-authored global variable definitions (achievements, event flags, gravity, volume, seeds, PPM, etc.), live inspection, UI bindings, and engine manager bindings. Status: **Plan (not implemented)**.

## 1. Objective

Give users a first-class way to author **game-wide state** — not scene state — and have every part of a game (scripts, UI, managers, save system) read and write it through one public API.

The runtime foundation already exists and works: a typed, event-driven key/value store owned by `GameRuntime`, wired into `SessionGlobals` so scripts can reach it. What is missing is:

1. **Authoring** — no editor surface to create/organize/edit variables; nothing persists variable *definitions* to the project.
2. **Typed richer values** — the store supports six primitives only; game needs Vector2, Color, lists, dicts.
3. **Bindings** — no way for a UI label or a manager property to be *driven* by a variable without code.
4. **Lifecycle** — nothing initializes a fresh store from project definitions on Play, or maps variables to save/profile/settings persistence.

Design split that must hold throughout: **a variable's definition and default belong to the project; its current value belongs to the running game.** Play mode initializes a runtime store from definitions; stopping Play discards session changes and never rewrites authored defaults.

## 2. Existing infrastructure (surveyed source anchors)

Everything below exists today; the feature reuses it rather than duplicating it.

- **The store:** `GlobalStateStore` (`Engine/Runtime/GlobalStateStore.cs:209`) — typed `Set<T>` (:229, no-op when unchanged), `Get<T>` (:263), `TryGet<T>` (:287), `Remove` (:306), `Clear` (:320), `Subscribe(key, handler)` (:337, returns `IDisposable`, via `KeySubscription` :425), `Values` snapshot for inspectors/serializers (:222), `Count`/`Keys` (:217-219), `ValueChanged` event (:215). Values are `TypedValue` (`:28`) with `TypedValueKind` of `String/Int/Long/Float/Bool/Guid` (`:11`); unsupported types throw (`:79`). Internally static-free by design — scripts reach it through their injected session, not a singleton (`:188`).
- **Ownership & wiring:** `GameRuntime.GlobalState` (`Engine/Runtime/GameRuntime.cs:27`); `GameHost` wires `Session.GlobalState = Runtime.GlobalState` before the first update (`Engine/Runtime/GameHost.cs:69`).
- **Script access:** `SessionGlobals.GlobalState` (`Engine/Runtime/SessionGlobals.cs:50`) with `GlobalStateOrThrow` throwing a targeted message if the host forgot to wire it (`:60-62`); scenes expose it as `GameScene.Session` (`Engine/ECS/GameScene.cs:100`), systems as `SystemsManager.Session` (`Engine/ECS/Managers/SystemsManager.cs:47`).
- **Persistence:** `GlobalStateSerializer` saves/loads a store as a versioned `.gamestate` file (`Engine/Runtime/GlobalStateSerializer.cs:39`; `Save` :72, `Load` :109, corrupt/missing → empty store :115-129).
- **Global managers precedent:** `GlobalManager` (`Engine/Runtime/GlobalManager.cs:14`) — game-wide, no `ContextScene`, `GameRuntime` drives `Initialize`/`Update`/`Shutdown`; its doc comment explicitly cites the global state store as a thing a manager reaches via `Runtime` (:22-27). This is the engine-internal pattern for "things that survive scene transitions"; global variables are the state counterpart, **not** to be merged into the Managers & Systems tool.
- **UI hook for bindings:** `LabelComponent.Text` (`Engine/ECS/Components/UI/LabelComponent.cs:50`) plus `GetDrawLines` (:142).
- **Engine manager hooks for bindings:** `PhysicsManager.PixelsPerMeter` (`Engine/ECS/Managers/PhysicsManager.cs:45`, default 64) and `PhysicsManager.Gravity` (:79); note `CharacterControllerComponent` has its own per-component gravity (`Engine/ECS/Components/CharacterControllerComponent.cs:30`) — engine-level gravity binding must stay explicit, never implicit by variable name.

## 3. Supported variable types

Phase 1 keeps the store's six primitives; later phases extend `TypedValue` (a closed enum — adding kinds is a store change, gated on the serializer round-trip, see §8 GV4).

| Type | Store today | Example |
|---|---|---|
| Bool | ✅ | `Events.BossDefeated` |
| Int | ✅ | `Player.Gold` |
| Long | ✅ | `World.Seed` |
| Float | ✅ | `Audio.MasterVolume` |
| String | ✅ | `Player.Name` |
| Guid | ✅ | `Quests.CurrentQuestId` |
| Vector2 | planned (GV4) | `Physics.Gravity` |
| Color | planned (GV4) | `World.AmbientColor` |
| List\<T\> (typed) | planned (GV4) | `Achievements.Unlocked: List<String>` |
| Dict\<K,V\> (typed) | planned (GV4) | `Player.InventoryCounts: Dict<String,Int>` |
| Database reference | planned (GV4) | `Party.SelectedCharacter` |

Achievement *definitions* live in the existing Database system; the global variable stores unlocked IDs. Keep that separation — variables hold state, databases hold content.

## 4. Variable definition schema (project YAML)

One variable definition, serialized into the project (exact file/placement decided at implementation alongside the project manifest conventions in [03-projects-and-serialization.md](03-projects-and-serialization.md)):

- **Id** — stable `Guid`. All bindings, save data, and generated accessors reference the Id, never the name, so renames never break anything.
- **Name** — display/dotted lookup name (e.g. `Player.Gold`); unique per project, validated at author time.
- **Group** — free-form grouping for the editor tree (e.g. `Physics`, `Audio`, `World Events`).
- **Type** — one of §3.
- **Default** — typed default value.
- **Persistence** — `Session` (reset on game restart) / `SaveGame` (per save slot) / `Profile` (across slots, e.g. achievements) / `Settings` (user preferences, e.g. volume) / `Constant` (authored, read-only at runtime). All persistences survive scene transitions; only the game/session boundary differs.
- **Description** — optional authoring note.
- **Constraints** — optional min/max/step for numerics; drives both editor validation and generated setters.

## 5. Public runtime access surface

Keep the existing string-keyed API (`scene.Session.GlobalStateOrThrow`) as the dynamic path — it already works and is documented behavior:

```csharp
var globals = scene.Session.GlobalStateOrThrow;
globals.Set("Player.Gold", 100);
int gold = globals.Get<int>("Player.Gold");
globals.Subscribe("Player.Gold", key => { ... });
```

Add a convenience layer on top (GV2), resolving against the active session's store — still no statics at the store level:

- `IGlobalVariables`-style facade reachable from the same places scripts already get `SessionGlobals` (scene, systems, global managers via `GlobalManager.Runtime`).
- **Typed lookup by Id:** `Get<T>(Guid variableId)` — bindings and generated accessors use this so renames are safe.
- **Optional generated C# accessors** (`GameVariables.Player.Gold.Value`), emitted from project definitions (GV6, opt-in), giving autocomplete + compile-time type checks; they resolve through the session at runtime, not a global singleton.

Type enforcement: once a variable is declared in the project, `Set` with a mismatched type throws (or logs-and-rejects per the store's existing error style) instead of silently creating a second untyped entry.

## 6. Editor tool: Global Variables

A new built-in tool in `Engine.Frontend` (twelfth→thirteenth built-in tool, DTO/command/event bridge per [08-react-editor-boundary.md](08-react-editor-boundary.md)). No engine→editor dependency: the tool talks to the backend bridge only.

```text
┌─ Global Variables ───────────────────────────────────────────────┐
│ [+ Variable] [+ Group]                     🔍 Search             │
├─────────────────┬───────────────────────────────────────────────┤
│ ▼ All           │ Name            Type      Default    Current  │
│   Achievements  │ Gravity         Float     9.81       9.81     │
│   Audio         │ PixelsPerMeter  Float     64         64       │
│   Game          │ WorldSeed       Long      12345      12345    │
│   Physics       │ MasterVolume    Float     1.0        0.75     │
│   Player        │ Gold            Int       0          450      │
│   World Events  │ TutorialDone    Bool      False      True     │
├─────────────────┴───────────────────────────────────────────────┤
│ Variable Properties                                             │
│  Name [Gold] Group [Player] Type [Integer] Default [0]          │
│  Persistence [Save Game] Description [...]                      │
│  [Reset to Default] [Duplicate] [Delete]                        │
└─────────────────────────────────────────────────────────────────┘
```

- CRUD on variables and groups; rename is safe (Id-stable); delete asks before removing a variable that is referenced by a binding.
- Type-specific default editors; numeric constraint validation.
- Search/filter by name, group, type.
- **Live column:** during Play, shows and edits current runtime values (uses `Values` snapshot + `ValueChanged`); Stop reverts to defaults. Read-only view when no session is running.
- "Reset to Default" per variable and per group.
- Reference finder: lists bindings/serialized components referencing a variable (GV5+).

## 7. Bindings

### 7.1 UI bindings (GV5)

A reusable variable-binding layer in the Inspector, first consumer `LabelComponent`:

```text
┌─ Label Component ────────────────────────┐
│ Text Source    [Global Variable      ▼]  │
│ Variable       [Player.Gold          ▼]  │
│ Format         [Gold: {0:N0}          ]  │
│ Fallback       [Gold: 0               ]  │
│ Preview        Gold: 1,250              │
└─────────────────────────────────────────┘
```

- Driven by `GlobalStateStore.Subscribe` (:337) — event-driven updates, no per-frame polling.
- Serialized as the variable **Id** (+ format string + fallback), not the name.
- Later consumers: progress bars (value), sliders (two-way value), checkboxes (two-way checked), element visibility, sprite tint.
- Two-way bindings only for controls that are explicitly authored as two-way; a slider writing `Audio.MasterVolume` is the model case.

### 7.2 Engine manager bindings (GV6)

Explicit, per-property source selection in the Inspector — creating a variable named `Gravity` must **not** silently drive physics:

```text
┌─ Physics Manager ────────────────────────┐
│ Gravity     Source [Global Variable ▼]   │
│             Variable [Physics.Gravity ▼] │
│ PixelsPerMeter Source [Global Variable ▼]│
│             Variable [Physics.PPM     ▼] │
└─────────────────────────────────────────┘
```

- `PhysicsManager.Gravity` (:79) can be a live binding.
- `PixelsPerMeter` (:45) is **initialization-only** — changing PPM under active bodies requires rescaling sync (see `docs/00-status-and-scope.md` physics row); the binding applies at world init and is locked afterward.
- Audio volume binds to the engine's audio settings path (GV6).

## 8. Implementation phases

| Phase | Scope |
|---|---|
| **GV1 — Definitions** | Variable definition model (§4), stable Ids, groups, defaults, persistence metadata; project serialization + round-trip verification. |
| **GV2 — Runtime** | Initialize a fresh `GlobalStateStore` from project definitions on Play; declared-type enforcement; Id-keyed `Get<T>`/`Subscribe`; session-facade convenience access; Stop/Play lifecycle. |
| **GV3 — Editor tool** | Global Variables tool (§6): CRUD, groups, search, type editors, live inspection via the DTO/command/event bridge. |
| **GV4 — Value types** | Extend `TypedValue`/`TypedValueKind` with Vector2, Color, typed lists, dicts, database refs; serializer round-trips; editor editors for each. |
| **GV5 — Bindings** | Reusable binding layer; Inspector variable picker (by Id); label text binding; visibility; two-way slider/checkbox. |
| **GV6 — Integration** | Physics/audio manager bindings (explicit, §7.2); persistence plumbing to save slots / profiles / settings; opt-in generated C# accessors; reference finder. |

Sequencing note: GV1+GV2 land before any editor work — the tool (GV3) is only worth building once definitions exist and the runtime honors them. Each phase should be independently verifiable (serialization round-trip for GV1/GV4; a Play/Stop smoke for GV2; bridge round-trip for GV3).

## 9. Non-goals

- No implicit name-based auto-binding of engine settings (§7.2).
- No global static store/singleton — the store stays session-owned; statics are only permitted in the *generated accessors* layer, which resolve through the session.
- No networked/replicated globals (networking landed 2026-12, but global-variable replication remains deferred — see [00-status-and-scope.md](00-status-and-scope.md)).
- Achievements as a bespoke engine subsystem: definitions stay in Databases; only unlocked state is a global variable.
