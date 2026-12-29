# Template-to-Engine Promotion & Cleanup Plan

> Status: **Planned** (2026-12-21) — not started. Follow-up to the ArenaShooter
> template build ([docs/00-status-and-scope.md](00-status-and-scope.md) networking entry)
> and the live-playtest fix round of 2026-12-21/22. Connection-UX redesign lives in
> [39-native-p2p-networking-plan.md](39-native-p2p-networking-plan.md); this document
> covers a different debt class: **generic code that currently lives in the template and
> belongs in the engine**, plus template code made redundant by engine fixes.

## Why

During the template build, several engine-shaped utilities were necessarily written as
template scripts (no engine home existed yet). Others became redundant the same night
when engine fixes landed. Left unmanaged, this drifts in two bad directions: templates
copy-paste the same helpers, and engine fixes bypass template copies.

## A. Already promoted (record — nothing to do)

| Item | Landed in engine |
|---|---|
| `SessionGlobals.Host` gameplay→GameHost bridge (replaced the template's `ArenaNetHostLink` bridge) | `Engine/Runtime/SessionGlobals.cs:62`, wired by `GameHost` ctor |
| `OwnerWritable` enforcement + transform owner-writable tagging | `NetworkComponentSystem` send/receive gates |
| `SpriteComponent.SpriteSheetPath`/`SliceIndex` replication (appearance) | `[Sync]` tags, existing string wire format |
| Scene-authored `NetworkComponent` RPC targets (replaced the template hub-entity pattern) | `NetworkComponentSystem.RegisterSceneAuthoredNetworkIds` |
| `NetworkSession.SwitchAllPeers` control message (replaced RPC self-switch) | `NetworkSession.cs:400` |
| Lag-compensation query API (replaced live-position hit checks) | `NetworkSession.TryGetHistoricalPosition` / `NetworkComponentSystem` |
| `GameRuntime` snapshot iteration (safe `Unregister` during `Update`) | `GameRuntime.Initialize/Update/Shutdown` |
| Input focus-loss clearing + compatibility-session façade hijack fix | `InputManager`, `SessionGlobals`, `ViewportInputForwarder`, EditorShell |
| Clipboard service + UI copy/paste shortcuts + editor WebView bridge | `Engine/Utilities/Clipboard.cs`, `UIInputSystem`, `EditorClipboardBackend` |
| Punch-server host-endpoint advertisement (`--advertise-host`) | `LiteNetLibTransport.StartNatPunchServer(port, advertisedHostEndpoint)` |

## B. Promotion candidates (template → engine)

Ordered by value/urgency. Each row: what to promote, the generic engine shape, what the
template deletes afterwards.

### B1. Desktop text-input bridging (small, high leverage)

- **Now:** `Window.TextInput → Session.InputManager.QueueTextInput` lives only in
  `Templates/ArenaShooter/Source/ArenaShooter.Desktop/Program.cs`; every other game host
  has keyboard-polling-only typing (noted by the clipboard agent).
- **Promote:** move the bridge into `Engine`'s desktop bootstrap (`GameBootstrap` /
  `DesktopGame`) so all desktop games receive OS text input; keep it idempotent.
- **Template deletes:** its `Program.cs` bridge.

### B2. One-shot SFX helper (small, used by every game)

- **Now:** `ArenaSounds.Play` lazily creates a `Sfx_<key>` runtime entity with
  `AudioComponent.SoundPath` and re-triggers `.Play()` — a hand-rolled pooled one-shot.
- **Promote:** `AudioSystem.PlaySound(scene, key)` (or a small static helper on
  `AudioComponent`) implementing the same pooled re-trigger pattern; document volume/loop
  defaults.
- **Template deletes:** the entity-spawning half of `ArenaSounds`, keeping only its
  key constants + semantic mapping (weapon→sound), which are game data.

### B3. Fire-and-forget particle bursts (small, showcases the particle system)

- **Now:** `ArenaParticles` builds pooled emitter "rigs" (flash + directional jets +
  smoke sub-emitters) and re-triggers burst playback round-robin; discovered constraints
  are real engine facts (one `ParticleEmitterComponent` per entity, velocity = +X ×
  rotation, Play-on-awake=false burst playback).
- **Promote:** `ParticleEmitterSystem.SpawnOneShot(scene, texturePath, position, rotation,
  config…)` or a reusable `ParticleBurstRig` component — encode the pooled rig pattern
  once, parameterized (sub-emitter list, blends, bursts, lifetimes).
- **Template deletes:** the rig/pool machinery, keeping only the named-effect *recipes*
  (explosion_small/large, muzzle flash…) as data/config.

### B4. Mouse world position (tiny, universally needed)

- **Now:** `ArenaRuntimeUtil.MouseWorldPosition(scene)` resolves the active camera and
  unprojects the mouse.
- **Promote:** `GameCameraComponent.ScreenToWorld(point)` (or a static `Camera.MouseWorldPosition(scene)`)
  using the same post-camera-update ordering the template validated (`CameraSystem` runs
  before script ticks).
- **Template deletes:** its helper body (keep a one-line wrapper or call the engine API
  directly in `PlayerController`/`ArenaCrosshair`).

### B5. Room codes (medium — any multiplayer game wants this)

- **Now:** `JoinCode.cs` (encode/decode, unambiguous 32-char alphabet, 5-bit checksum
  with the blind-spot fix, IP + punch-key modes, aggressive input normalization and
  structured verdicts) + 18-case tests.
- **Promote:** `Engine.Networking/RoomCodes/RoomCode.cs` with the same public surface
  (`Encode`, `Decode`, `DecodeFailure` verdict enum, normalizer). Room codes pair
  naturally with the future relay/discovery work
  ([39-native-p2p-networking-plan.md](39-native-p2p-networking-plan.md)).
- **Template deletes:** its `JoinCode.cs`, referencing the engine type; verdict-message
  text (plain-language strings) stays template-side since wording is game UX.

### B6. Replica draw-order/scale preservation (medium — engine design decision)

- **Problem (observed, worked around):** client-side spawn apply recreates synced
  components with default values, so replicated entities lose `SortingLayer`,
  `LayerDepth`, and authored `Transform.Size`; the template re-applies them in
  `DressReplicas`/`ArenaNetIdentity.ReplicaBodySize`.
- **Options (design before implement):** (a) add `[Sync]` to draw-order fields on
  `SpriteComponent`/`TransformComponent.Size`, or (b) spawn apply copies a named authored
  prototype. Option (a) is consistent with the appearance-sync decision already made;
  bandwidth cost is a few ints per snapshot.
- **Template deletes:** `DressReplicas` ordering/scale re-application once the engine
  carries the values.

### B7. Active-session accessor (tiny QoL)

- **Promote:** `GameHost.ActiveSession` (or `NetworkSession.Get(host)`) resolving the
  registered session from the runtime manager registry — today the template's
  `ArenaNetRuntime.SessionOf/DirectorOf` do this manually per game.
- **Template deletes:** those resolvers.

## C. Redundant template code to delete now (cleanup, no engine work needed)

| Item | Reason |
|---|---|
| `LobbyMenu` pending-detach state machine | The engine `GameRuntime` snapshot-iteration fix makes mid-update `Unregister` safe; the deferred-detach workaround is no longer required (verify with `NetworkDisconnectTests` before removing). |
| `PlayerController`/`ArenaCrosshair` duplicated aim math | Already consolidated in-template; after B4, fold into one engine-API consumer. |

## D. Sequencing & verification

1. **Batch 1 (small, independent):** B1, B2, B4, B7 + section C deletions — one agent
   pass, engine + template builds green, `Engine.Tests` filters for the touched systems.
2. **Batch 2:** B3 (particle rig API — needs a small design review of the config shape)
   and B5 (room codes move + test relocation).
3. **Batch 3:** B6 (design decision first: sync fields vs prototype copy; then implement
   + `NetworkLoopbackTests` extension asserting replicas inherit draw order/scale).
4. Every promotion keeps the template's behavior byte-identical (screenshots/log evidence
   from a boot run after each batch), and every engine addition ships with tests.
5. Update this document's status lines per batch; `docs/00-status-and-scope.md` gets one
   summary line when all batches land.

## E. Explicitly out of scope

- `ArenaVisuals` scale policy, `ArenaNetDirector` authority logic, enemy AI, wave
  director: game design, stays in the template.
- Connection-UX redesign: see
  [39-native-p2p-networking-plan.md](39-native-p2p-networking-plan.md).
