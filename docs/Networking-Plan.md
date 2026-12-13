# Networking Plan

> Status: **Plan only** — nothing here is implemented yet. Networking is new scope for the
> engine (currently out of scope per `docs/00-status-and-scope.md`); landing any of this
> means adding items to `docs/archive/15-beta-todo.md` (the Beta v1 queue — closed 2026-12-13; new scope needs a fresh queue) and status entries to `docs/00`.

## Goal

Make multiplayer as close to zero-code as possible:

1. A **`NetworkComponent`** attaches to any `GameObject` and takes a list of component types.
2. A **`[Sync]`** attribute on properties marks exactly what gets replicated — the system
   never syncs unflagged members.
3. Everything is **server-authoritative by default**.
4. A **"Host Multiplayer"** flow runs a server (listen server in the player's own process)
   and connects the host's client to it via loopback; remote players connect peer-to-peer.
5. The transport layer leaves room for a **Steam** transport (SteamNetworkingSockets) later.

## Decisions made

| Decision | Choice | Rationale |
|---|---|---|
| Transport library | **LiteNetLib** | MIT, MonoGame-proven, built-in NAT punch (needed for P2P), reliability layer, encryption. Runner-up Riptide has a friendlier API but no NAT traversal. |
| Synced built-in components | **Tag built-ins directly with `[Sync]`** | No picklists. Properties any game would want (Transform, Sprite, etc.) are flagged by the engine; users flag their own scripts for anything else. Keeps the editor UI to a simple component picklist. |
| P2P model | **Listen server + NAT punch** | Host runs the server inside their game process, client connects via loopback; remote players connect directly to the host using LiteNetLib's NatPunchModule assisted by a tiny punch server. No relay, no mesh. |
| Milestone scoping | **Phases, not milestones** | See phases below. |

## Architecture

### Attributes (in `Engine.Core`, next to `[Ignore]`)

- **`[Sync]`** on properties — lives in `Engine\ECS\Components\` beside
  `Engine\ECS\Components\IgnoreAttribute.cs` (same pattern). Options:
  `[Sync(OwnerWritable = true)]`, `[Sync(Interpolate = true)]`. Purely additive; the
  member-scan pattern to copy is `ComponentSerializer.ShouldIgnore`
  (`Engine\Serialization\ComponentSerializer.cs:28-46`).
- **`[ServerRpc]`, `[ClientRpc]`, `[TargetRpc]`** on methods — dispatched by the RpcSystem.
  Server-authoritative by construction: only the server executes `[ServerRpc]` bodies;
  only the server broadcasts `[ClientRpc]`; `[TargetRpc]` reaches a single connection.
- **Built-ins get tagged by us** — `TransformComponent` (Position, Rotation, Scale) as the
  baseline; Sprite color/visibility where sensible; collider enabled state, animation state,
  etc. Users tag their own scripts beyond that.

### `NetworkComponent` (a `GameComponent`)

Attaches to any `GameObject` and holds:

- **List of component type names** on that GameObject whose `[Sync]` properties are
  replicated (editor picklist reuses the `component.types.list` command pattern,
  `Editor.Backend\Scenes\ComponentCommands.cs:29-65`).
- **Ownership**: `Server` (default — clients cannot write it) or `PlayerOwner`
  (one player may write it locally; the server still corrects via snapshot).
- Sync interval override (per object, for things that do not need the full tick rate).

### `Engine.Networking` project — references only `Engine.Core`

Mirrors how `Engine.Content` / `Engine.Gameplay` sit beside Engine.Core. Engine.Core gets
**zero** new dependencies — only the marker attributes above.

```
Engine.Networking/
  Transport/      ITransport, LiteNetLibTransport  (SteamTransport slot later)
  Session/        NetworkSession, NetworkPlayer, Host()/Connect()/Join flow
  Replication/    NetworkComponentSystem, snapshot writer/reader,
                  delta + quantization, NetworkId map
  Rpc/            RpcSystem — reflection dispatch, server validation hooks
  Id/             NetworkId assignment, spawn/despawn tracking
```

Key mechanics:

- **Replication tick**: existing `TickUpdate` fixed-tick policy
  (`Engine\ECS\SystemUpdatePolicy.cs`) at 20 Hz default, decoupled from 60 Hz simulation.
  Reflection schema built once at start, never per-frame.
- **Binary, not YAML**: reuse the type-whitelist discipline of
  `ComponentSerializer.ExportValue` (`Engine\Serialization\ComponentSerializer.cs:94+`) but
  emit compact binary (Vector2/3 quantized). No new serialization format.
- **Client authority model**: `PlayerOwner` properties are client-predicted and
  server-corrected — one mechanism, no client trust. Server always wins.
- **Registration**: hook the planned **BF33 `GameRuntime`** global-manager seam
  (`docs/archive/15-beta-todo.md`) instead of editing the hard-coded `SystemsManager` constructor
  (`Engine\ECS\Managers\SystemsManager.cs:85-160`). Land BF33 first — it is small and
  already decided. Session-scoped Guid→ushort `NetworkId` map also fits the BF33/BF34
  global-state seam.

### Hosting

- **Listen server**: `NetworkSession.Host()` / `.Connect(ip, port)` called from a user
  script button. Server runs on the normal game loop; host's client connects via loopback.
- **Dedicated server**: `SolutionGenerator` (`Engine\Serialization\SolutionGenerator.cs:23-190`)
  gains an optional **`Source/<Name>.Server`** console template — a headless `GameHost` run.
  Already viable: `GameHost` supports renderless frames via `NullFrameRenderer`
  (`Engine\Runtime\GameHost.cs:348-392`). Loads the same scenes from the manifest, no
  rendering, no content rebuild.
- **Steam path**: `SteamTransport` implementing the same `ITransport` via
  Facepunch.Steamworks (SteamNetworkingSockets P2P). Later phase; no design lock-in now.

### Editor tooling

- **NetworkComponent inspector** (React path only — WinForms is frozen, no new UI there):
  component picklist + ownership dropdown. New DTO records + commands following the
  `ComponentDtos.cs` pattern in `Editor.Backend\Scenes\`.
- **Multiplayer settings panel** (the engine tool): tick rate, max players, port,
  NAT punch toggle, default authority, join scene. Persisted in the project manifest.

## Phases

### Phase 1 — Foundation (greenfield build)

1. Land BF33 `GameRuntime` seam (prerequisite, small).
2. `[Sync]` attribute + tag built-in components' baseline properties.
3. `Engine.Networking` project: `ITransport` + LiteNetLib implementation; **pump its event
   queue on the main thread** (its polling runs on an internal thread — the #1
   integration trap).
4. `NetworkComponent` + `NetworkComponentSystem` with full-state snapshots, dirty
   tracking, quantized binary encoding.
5. `NetworkSession.Host/Connect` listen-server flow; spawn replication for late joiners.
6. Editor inspector UI for `NetworkComponent`.
7. Loopback integration tests: two headless `GameHost`s exchanging synced values
   (`GameHost` is already headless-capable).
8. `docs/archive/15-beta-todo.md` (archived; closed 2026-12-13) + `docs/00-status-and-scope.md` entries (networking is new scope).

### Phase 2 — Authority & distribution

9. `[ServerRpc]` / `[ClientRpc]` / `[TargetRpc]` + server-side validation.
10. Ownership rules: `PlayerOwner` predictions with server correction.
11. Dedicated server template in `SolutionGenerator`; server settings panel in the editor.
12. NAT punch P2P + packet encryption (LiteNetLib XTEA).
13. In-built-game "Host Multiplayer / Join" user-facing API surface.

### Phase 3 — Commercial polish

14. Client-side prediction + reconciliation for `PlayerOwner` movement (non-negotiable for
    action games).
15. Lag compensation: server transform history buffer for hit checks.
16. Interest management (spatial relevance culling) for larger scenes.
17. Netgraph overlay (ping, packet loss, kbps) for in-editor debugging.
18. Disconnect/rejoin handling, timeout policy.
19. `SteamTransport` behind `ITransport` via Facepunch.Steamworks.

## Risks

| Risk | Mitigation |
|---|---|
| LiteNetLib thread vs. main thread | Pump events into a queue consumed on the frame loop; enforce in the transport wrapper. |
| `SystemsManager` hard-codes systems | Use the BF33 seam, not constructor edits. |
| Guid bandwidth | Session-scoped Guid→ushort map (fits BF33/BF34 global store). |
| Scope creep into Engine.Core | Only marker attributes go in Engine.Core; all logic stays in `Engine.Networking`. |
| Editor play mode | Networking stays out of React play-mode simulation; testing happens in the built game (loopback test mode is a later nicety). |
