# HULL BREACH — Master Plan (Design & Implementation)

**Status:** Planning (merged 2026-12-28). **Project name: Hull Breach** — engineering/template name `HullBreach`, in-game type prefix `Hull` (e.g. `HullItemDataComponent`, `HullBreachMixer.mixer`). Supersedes the DERELICT working title.
**Supersedes:** `docs/hordeshooterplandoc.md` and `docs/hordeshooterarchitecture.md` (merged into this doc; both deleted). Design content from the plandoc, implementation content from the architecture doc, reconciled against actual engine capabilities and template conventions.
**Engine baseline:** `Templates/Doomlike` (2.5D raycast, newest professionalized template) + `Templates/ArenaShooter` (networking pattern). Copy the Doomlike **working tree**, not HEAD — it carries uncommitted 2026-12-28 floor/ceiling work.

---

## 1. High Concept

Co-op, 2D-raycast first-person survival horror horde shooter with extraction and spatial gear-hoarding. Inspired by *Doom*, *Space Hulk*, *Left 4 Dead*, *Escape from Tarkov*. Built on **Tesseract2D**: 2.5D raycast renderer, Systems Manager ECS, YAML serialization, built-in networking.

- **Setting:** derelict spaceships, near-pitch-black with sparse emergency lighting, cosmic-horror infestation.
- **Core tension:** flashlights and walkie-talkies share one **Battery** pool (`0–100%`). Coordination costs vision.
- **Risk/reward:** dying in a raid drops all equipped gear and unextracted loot; extracting alive converts valuables into **Credits** and **Class XP**.
- **Squad:** up to **4 players** (see D1). Solo play is the same loop with one marine.

## 2. Core Match Loop

1. **Main Menu:** Solo / Host Lobby / Join Lobby.
2. **Hub (Lobby & Stash):** persistent stash; select Class; equip armor/weapons/utility into the spatial grid inventory; choose 1 of 2–3 **derelict ship contracts** (Primary Loot Table, Enemy Density, Difficulty, Mutators).
3. **Deployment & Exploration:** squad spawns in Docking Bay/Airlock; navigates sectors (`Engine Room`, `Command Bridge`, `Sick Bay`, `Armory`, `Cargo Hold`); solves sector puzzles to unlock sealed doors while managing battery, noise, ammo, and inventory.
4. **Extraction Climax:** triggering extraction starts a countdown and spawns an L4D-style horde wave; players at the airlock before departure keep gear/loot; dead players' gear stays on the ship (teammates may haul it if they have space/weight).
5. **Post-Raid:** valuables → **Credits** (buy/repair gear) + **Class XP** (unlock perks).

## 3. Decision Log

Settled decisions the implementation follows. "Default" = adopted by reconciliation (user may veto; doc then updated).

| # | Decision | Resolution |
|---|---|---|
| D1 | Max squad size | **4** (image reference showed 6; 4 chosen for director balancing, replication cost, and ArenaShooter precedent). |
| D2 | Flamethrower tag | `Special (Burn)` — a one-off non-tier weapon; `Chemical` belongs only to Laser/Plasma/elemental casters. |
| D3 | Heavy Gunner vs. tiered Heavy weapons | Tags stack: Laser Shotgun gives the Heavy bonus **and** Technician's Chemical bonus applies to the same shots. Rare overlap is intentional. |
| D4 | Alt names | **Weaver**, **Brute**, **Data Core**, **Flux Coil** (matches the original YAML example ids). |
| D5 | Smart battery pickup | Pickups never add past 100%; spare batteries are `1×1` grid items carried for later. Makes the Overcharge perk meaningful. |
| D6 | Broken Chest effect | **−25% max HP** until repaired (all 6 zones now have consequences). |
| D7 | >120% encumbrance | Hard cap — "inventory full"; cannot take the item. |
| D8 | Sprint | Base mechanic: hold-to-sprint, faster move, louder step-noise events. Perks that reference it now hang off a real system. |
| D9 | Cargo Hold salvage | **Sealed Cargo Pod** (`2×2`): randomized high-value content, gamble flavor. |
| D10 | Downed/bleed-out | L4D-style: downed → crawl + bleed-out timer; teammate hold-to-revive; death permanent for the raid, gear drops on ship. See §11. |
| D11 | Healing | **Field Med** (`2×1` grid item) heals HP, not armor; armor repair uses Salvage Scrap (in-raid repair action or at hub). |
| D12 | Ammo economy | 4 shared ammo types: **Ballistic, Laser Cell, Plasma Cell, Rocket/Fuel**. |
| D13 | Radio/voice | v1 radio = **ping/marker comms + radio SFX** (distance/muffling simulated). Real voice chat explicitly deferred. |
| D14 | Ship generation | **Modular assembly:** hand-authored sector room fragments + connectors stitched into a ship graph per contract seed. Fallback if runtime stitching proves hard: 2–3 pre-stitched ship layouts varied by contract metadata only. |
| D15 | Crouch | **Not in v1.** The kneeling pose in the reference image is an aim animation. Sprint (D8) is the only extra stance. |
| D16 | Co-op scope | **Co-op from day 1** (user decision). Server-authoritative from the start per §13.5. |
| D17 | Numbers authority | All qualitative stats ("High/Medium/Low") become database rows; placeholder values in §13.4, tuned later. |
| D18 | Armor HUD | Aggregate `ARM: n` always visible; the 6-limb mini diagram expands on damage/events and in the Tab overlay. |
| D19 | Project name | **Settled: Hull Breach** (`HullBreach`). Template folder `Templates/HullBreach/`, assemblies `HullBreach.Gameplay` / `HullBreach.Desktop`, type prefix `Hull`, mixer `HullBreachMixer.mixer`. |
| D20 | Placeholder art | User sources sprites. All assets must satisfy the CC0-only template policy (§14). |

## 4. Playable Classes & Perks

### Base Class Matrix (qualitative; numeric values live in `Classes.database`, D17)

| Class | HP | Max Carry Weight | Move Speed | Stealth/Noise | Primary Synergy |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Marine** | High | High | Fast | Standard | Faster reload; balanced all-rounder. |
| **Special Ops** | Medium | Low | Fastest | Silent/Low detection | Bonus damage: `SingleShot` weapons (`Sniper`, `Pistol`). |
| **Heavy Gunner** | High | Highest | Slowest | Loud | Bonus damage: `Heavy` weapons (stacks with Chemical per D3). |
| **Technician** | Low | Normal | Med-Slow | Standard | Bonus damage: `Chemical` weapons; repairs systems, hotwires doors, hacks terminals. |

### Perks (Levels 1–4; Level 1 is the base class, no perk)

| Class | Lv 2 | Lv 3 | Lv 4 |
| :--- | :--- | :--- | :--- |
| **Marine** | **Combat Rig:** +1 backpack row (+6 grid slots). | **Steady Hands:** +15% reload speed. | **Conditioned:** +15 max HP, reduced sprint noise. |
| **Special Ops** | **Ghost Step:** reduced enemy detection radius. | **Deadeye:** +20% single-shot weapon damage. | **Low Power Optics:** −25% flashlight battery drain. |
| **Heavy Gunner** | **Mule Frame:** +25% max carry weight. | **Iron Wall:** −15% armor durability loss. | **Suppressing Fire:** Heavy hits briefly stagger. |
| **Technician** | **Field Jury-Rig:** +30% faster hack/repair/hotwire. | **Overcharge:** battery pickups grant +35% instead of +25%. | **Volatile Payload:** +20% `Chemical` weapon damage. |

## 5. Arsenal, Damage Tags & Ammo

Tiers: **Normal → Laser → Plasma**. `Laser`/`Plasma`/elemental-caster weapons carry the **`Chemical`** tag. Flamethrower is the exception (`Special (Burn)`, D2). Tags stack for class bonuses (D3).

| Family | Tag / Synergy | Normal | Laser (`Chemical`) | Plasma (`Chemical`) |
| :--- | :--- | :--- | :--- | :--- |
| **Combat Rifle** | Standard | Combat Rifle | Laser Rifle | Plasma Rifle |
| **Combat Sniper** | SingleShot (Spec Ops) | Combat Sniper | Laser Sniper | Plasma Sniper |
| **Pistol** | Light/SingleShot | Pistol | Laser Pistol | Plasma Pistol |
| **Shotgun** | Heavy (Heavy Gunner) | Shotgun | Laser Shotgun | Plasma Shotgun |
| **Handheld MG** | Heavy (Heavy Gunner) | Machine Gun | Laser MG | Plasma MG |
| **Rocket Launcher** | Heavy (Heavy Gunner) | Rocket Launcher | Laser Launcher | Plasma Launcher |
| **Flamethrower** | Special (Burn) | Flamethrower | — | — |
| **Arccaster** | `Chemical` (Electric) | Arccaster | — | — |
| **Plasmacaster** | `Chemical` (Plasma) | Plasmacaster | — | — |
| **Acid Thrower** | `Chemical` | Acid Thrower | — | — |

- **Slots:** Primary slot (rifle/sniper/shotgun/MG/rocket/flamethrower/casters) + Sidearm slot (pistols, Acid Thrower). `Acid Thrower` is a sidearm, not a Pistol-family weapon.
- **Ammo types (D12):** Ballistic (rifle/sniper/pistol/shotgun/MG), Laser Cell, Plasma Cell, Rocket/Fuel (rockets, flamethrower, casters). Shared pools per player; looting stays readable in the grid.
- **Status effects:** Burn (flamethrower DoT), Electric (Arccaster chain/stagger), Acid (corrosive puddles/armor shred), Plasma (tier damage). All data-driven rows in `Weapons.database`/`Enemies.database`, no hardcoded effects.

## 6. Armor & 6-Zone Durability

Three tiers scaling up in protection and down in weight: **Marine Armor** (moderate weight, baseline) → **Carbon Fiber** (lighter, higher protection) → **Arc Suit** (lightest, highest).

Six independent durability zones: `Helmet`, `Chest`, `Left Arm`, `Right Arm`, `Left Leg`, `Right Leg`.

Broken-zone effects:
- **Legs:** reduced move speed (stacks with encumbrance and sprint).
- **Arms:** weapon sway / slower reload.
- **Helmet:** HUD flicker / higher crit damage taken.
- **Chest:** −25% max HP until repaired (D6).

## 7. Battery, Lighting & Comms

- **Shared pool:** `Battery` float `0.0–100.0` powers flashlight **and** walkie-talkie.
- **Ship lighting:** near-pitch-black, sparse emergency lights (including alarm-red states during horde waves). Players rely on flashlight cones.
- **Drain:** flashlight ON = continuous passive drain; radio PTT = continuous active drain while transmitting. Proximity "voice" is free (v1: simulated comms, D13) — distance-attenuated, muffled by closed doors/walls.
- **Power states:** `> 25%` normal beam, clean radio; `10–25% (Brownout)` flickering cone, HUD warning, radio crackle; `0% (Blackout)` flashlight dies, radio cuts out until recharged.
- **Battery pickups:** +25% on pickup, clamped to 100%; never wasted (spares become `1×1` carryable grid items, D5). `RechargeAmount` field supports future +50%/+100% industrial cells; Technician's Overcharge perk reads the same field.

## 8. Inventory, Salvage & Encumbrance

Dual constraint: items must fit the 2D grid (`W × H`) **and** the player's max carry weight (kg).
- Base backpack grid `6×8` cells + primary/sidearm weapon slots + 6 armor slots.
- Overlay (`Tab`/`I`) **does not pause the game** (co-op requirement).
- Drag-and-drop, rotate (`R`), quick-drop to floor, quick-use.
- **Encumbrance:** `100–120%` allowed at heavy move/noise penalty; above 120% is a hard cap (D7).

### Salvage Table

| Item | Sector | Grid | Weight | Value/Purpose |
| :--- | :--- | :--- | :--- | :--- |
| **Salvage Scrap** | Everywhere | `1×1` stackable | Light | Credits & armor repair material. |
| **Xeno Tissue Sample** | Sick Bay | `1×1` | Light | High credit/XP. |
| **Encrypted Chip** | Armory | `2×1` | Light | Unlocks higher-tier stash items. |
| **Data Core** | Command Bridge | `2×2` | Moderate | Very high credit/XP. |
| **Flux Coil** | Engine Room | `1×3` | Heavy | Massive payout; rewards Heavy Gunner. |
| **Sealed Cargo Pod** | Cargo Hold | `2×2` | Moderate | Randomized high-value content (D9). |

Utility items: **Standard Battery** (`1×1`, stackable, RechargeAmount 25), **Field Med** (`2×1`, heals HP), **ammo pickups** (per D12 types).

## 9. Enemies & AI Director

Paced by an **AI Director** tracking squad stress, noise events, squad HP, and time elapsed.

- **Swarm:**
  - *Skitterer:* fast, ceiling-vent jump scares, attacks legs.
  - *Husk:* slow, hallway-blocking swarmer.
- **Specials (L4D-style disruptors):**
  - *Weaver:* drops from vents, pins one player until shot off.
  - *Shrieker:* wails on detection, immediately triggers a horde wave.
  - *Acid Spitter:* corrosive puddles shred armor durability.
  - *Brute:* armored heavy requiring Heavy or Chemical focus fire.

### Director Spec (fills the gap; numbers in `Director.database`)

- **State machine:** `Respite → Buildup → Peak → Respite…`; extraction trigger forces an immediate `Peak` until countdown ends.
- **Stress inputs:** accumulated noise events, time-since-last-encounter, squad average HP, contract difficulty.
- **Spawn budget:** enemies drawn against a per-Peak budget from `Enemies.database` costs; swarm units stream from vents/out-of-line-of-sight, specials spawn at most N concurrently (contract difficulty scales budget and concurrent-special cap).
- **Spawn placement:** only out of player LOS or from ceiling vents (`IsCeilingMounted` spawns); never in a player's flashlight cone.
- **Death spiral protection:** at low squad HP the director shortens Peaks and lengthens Respites (L4D-style pity timer).

## 10. Ships, Sectors & Contracts

- **Sectors (hand-authored map fragments):** Docking Bay/Airlock, Engine Room, Command Bridge, Sick Bay, Armory, Cargo Hold + connector corridors/vents.
- **Assembly (D14):** a contract seed picks and stitches sector fragments into a ship graph (sealed doors between sectors, vent placements, loot spawns, extraction airlock). Contract metadata varies Enemy Density, Difficulty, Mutators, Primary Loot Table.
- **Fallback:** if runtime stitching proves too costly, ship layouts are pre-stitched (2–3 variants) and contracts vary metadata only. Decision point recorded in §18.
- **Hazards:** acid puddles, broken emergency lights, sealed doors requiring Technician interaction.

## 11. Squad Rules: Downed, Healing, Extraction

- **Downed (D10):** HP 0 → downed state: crawl, bleed-out timer, teammate hold-to-revive (hold `Interact`); revived with partial HP. Second downed before healing → faster bleed-out.
- **Pinned:** Weaver pin; pinned player cannot move/act, teammates must kill the Weaver.
- **Death:** bleed-out expiry or mid-death second down = dead for the raid; gear drops as a lootable container on the ship.
- **Solo fallback:** solo raids have no revive; downed → bleed-out without rescue (grace timer shortened).
- **Extraction:** countdown + forced Director Peak; all living players at the airlock extract; dead players' gear stays behind.

## 12. HUD & UI

Per the reference screenshot and §9 of the original plandoc:

- **Bottom-left:** `HP`, aggregate `ARM` (D18: limb diagram expands on damage/events), weapon icon, `AMMO` as `mag / reserve`, battery bar.
- **Bottom-center:** squad status panel — helmet portraits, names, HP % color-coded with `LOW` callout; states `Alive / Pinned / Downed / Dead / Radio`.
- **Bottom-right:** fog-of-war minimap — explored room outlines, colored dots per player, objective/extraction marker.
- **Overlays:** Tab/I Tetris inventory (no pause), hub screens (stash/loadout/contract), pause shell (Doomlike's shell/rebind pattern is reused).
- Floating name tags over teammate billboards; teammate flashlight cones; muzzle-flash lights.

## 13. Tesseract2D Implementation

### 13.0 Constraints for coding agents

- Use the engine's **Systems Manager** (`Engine/ECS/Managers/SystemsManager.cs:330` `AddSystem`, `:795` `RemoveSystem`). Do **not** invent a `ComponentManager` or `TileDatabase`.
- **Scenes do not inherit from `GameComponent`**; keep scene lifecycle separate from entity components. `GameHost` owns disk loading/activation (`Engine/Runtime/GameHost.cs` `LoadManifestScenes`); `SceneManager` has no serialized disk-loading methods.
- `Engine.Gameplay` is a placeholder sample assembly — game code lives in `<Project>.Gameplay` referencing `Engine.Core`.
- Game data lives in **`.database` files** (typed `DataComponent` rows), not free-form YAML item files. YAML is the serialization layer beneath scenes/databases, not a hand-rolled `data/items/` folder.
- Keep `Engine/` decoupled from the game; all gameplay scripts are template-side (`Content/Assets/Scripts`, global namespace, `ScriptComponent` subclasses with serialized public fields).

### 13.1 Project layout (template skeleton, cloned from Doomlike/ArenaShooter)

```
Templates/HullBreach/
├── HullBreach.sln
├── README.md, CREDITS.md (generated — never hand-edit), Licenses/
├── ProjectSettings/ProjectConfig.json      { ProjectName, AssetDirectory, ScriptDirectory, TargetPlatform: DesktopGL }
├── Content/
│   ├── ProjectManifest.db                  scenes, rendering 1280×720 DesktopGL, AudioMixer, Multiplayer block
│   ├── GameplayInput.inputactions          beside the manifest (not under Assets)
│   └── Assets/
│       ├── Scripts/   (global-namespace .cs, compiled into HullBreach.Gameplay via csproj glob)
│       ├── Scenes/    (Lobby.scene, Hub.scene, Ship.scene)
│       ├── Databases/ (see §13.4)
│       ├── Textures/, Spritesheets/, PixelArt/, Audio/, Fonts/, Effects/, Curves/
└── Source/
    ├── HullBreach.Gameplay/  (net8.0 lib; refs Engine\Engine.Core.csproj + Engine.Networking\Engine.Networking.csproj; globs ..\..\Content\Assets\**\*.cs)
    └── HullBreach.Desktop/   (WinExe net8.0; refs Engine.Desktop.Host + HullBreach.Gameplay; custom host like ArenaShooter for networking)
```

`Program.cs` sets `GameplayAssemblyName = "HullBreach.Gameplay"`; because of co-op (D16), model the Desktop host on `Templates/ArenaShooter/Source/ArenaShooter.Desktop/Program.cs` (custom `DesktopGame` subclass wiring `NetworkSession.Host/Connect`, `GameHost` access, and the OS text-input bridge). Manifest includes the `Multiplayer` block like `Templates/ArenaShooter/Content/ProjectManifest.db:48-49` (tick 20; max players per D1 = 4).

Input actions: `MoveForward`, `Strafe`, `Turn`, `Fire`, `Interact`, `Reload`, `Flashlight`, `Radio`, `Inventory` (Tab/I), `RotateItem` (R), `QuickDrop`, `QuickUse`, `Sprint`, `Restart`, `Menu`.

### 13.2 Core ECS components (game-side, `ScriptComponent`/plain component classes)

- **Player & loadout**
  - `PlayerComponent`: `PlayerId`, `ClassType`, `Level`, `XP`, `MaxHP`, `CurrentHP`, `NoiseRadius`, `IsDowned`, `BleedOutTimer`, `IsAlive`.
  - `BatteryComponent`: `CurrentCharge` (0–100), `FlashlightOn`, `IsTransmittingRadio`, `FlashlightDrainPerSec`, `RadioDrainPerSec` (perk-modified).
  - `InventoryComponent`: `GridWidth`, `GridHeight`, `GridItemInstance[] Items`, `CurrentWeight`, `MaxCarryWeight`.
  - `ArmorComponent`: 6 slots (`Helmet`, `Chest`, `LeftArm`, `RightArm`, `LeftLeg`, `RightLeg`) each with `ItemId`, `ArmorRating`, `CurrentDurability`, `MaxDurability`.
  - `WeaponEquipComponent`: `PrimaryItemId`, `SecondaryItemId`, `ActiveSlot`, `AmmoInMag`, `ReserveAmmo` (per `AmmoType`), `ReloadTimer`.
  - `AmmoPoolComponent`: per-player shared pools keyed by `AmmoType` (D12).
- **World & objectives**
  - `InteractableComponent`: `InteractType` (`Door`, `Terminal`, `BatteryPickup`, `LootPickup`, `ExtractionSwitch`, `RepairTarget`), `RequiresTechnician`, `HoldDuration`, `Progress`.
  - `PickupComponent`: `ItemId`, `StackCount`, `RechargeAmount` (default 25).
- **AI & combat**
  - `EnemyComponent`: `ArchetypeId`, `IsSpecial`, `DetectionRadius`, `IsCeilingMounted` (Z-offset billboard), `State` (`Idle/Alert/Chase/Attack/Stagger/Pinned`).
  - `NoiseEventComponent`: transient entity — `Position`, `Radius`, `OwnerId`.
  - `StatusEffectComponent`: `Burn/Electric/Acid/Stagger` stacks with data-driven magnitudes (§5).
  - `DirectorStateComponent`: current director state, budget, stress accumulators.
  - `FogOfWarComponent`: explored-room bitmask feeding the minimap.
- **Squad/replication:** per-player state is authoritative on the host and replicated (§13.5); use engine `[Sync]` field replication where available rather than hand-rolled snapshots.

### 13.3 Core systems (registration order per tick)

1. `NetworkSyncSystem` — incoming client inputs / outgoing snapshots (co-op from day 1, D16).
2. `MovementSystem` — class speed, leg-damage penalty, encumbrance multiplier, sprint, emits step-noise events.
3. `BatterySystem` — drains charge for flashlight/PTT; brownout/blackout flags.
4. `InteractionSystem` — server-validated raycast/distance checks for doors, terminals, battery pickups (+25% clamped), loot pickups, revive/repair holds.
5. `CombatSystem` — hitscan/projectile checks, class tag bonuses (`SingleShot`, `Heavy`, `Chemical`), weighted 6-zone armor damage routing, status-effect application, ammo pools/reload.
6. `AIDirectorSystem` — stress tracking, budgeted spawns out of LOS or from ceiling vents (§9).
7. `EnemyAISystem` — LOS + noise detection, 2D-grid pathfinding, attack states, pin/weave behaviors.
8. `RaycastRenderSystem` — 2.5D pass: ambient darkness floor, per-player flashlight cones, Z-offset billboards for ceiling crawlers, replicated teammate cones + muzzle-flash lights. This is the **engine's** built-in system (`Engine/ECS/Systems/RaycastRenderSystem.cs:47`); the game drives it via `RaycastViewComponent`/`RaycastCameraComponent` and scene lights, it is not rewritten.
9. `HudRenderSystem` — §12 layout + Tab inventory overlay + minimap fog.

Notes:
- Collision/pathfinding ride on engine built-ins: role-based solidity for `IsRaycastGeometry` maps (`Engine/Gameplay/TileMapColliderSystem.cs:577` `TryMoveRaycastCircle`; `Engine/Gameplay/Map.cs:444` `IsRaycastGeometry`) and the registered pathfinding systems (flow field/grid A*; `docs/00-status-and-scope.md:24`).
- Server-authoritative rule: inventory mutations, battery pickup consumption, door locks, damage, and extraction resolve on the host; clients send intents (D16).

### 13.4 Data layer — databases

All content data as typed-row `.database` files under `Content/Assets/Databases/` (pattern: `Templates/ArenaShooter/Content/Assets/Databases/Waves.database:3` → `DataType: ArenaWaveDataComponent`; every row needs a unique non-empty `AssetID`; sprite refs are `<sheet>:<slice>`).

| Database | `DataType:` | Rows |
|---|---|---|
| `Items.database` | `HullItemDataComponent` | salvage (§8), batteries, Field Med, ammo pickups |
| `Weapons.database` | `HullWeaponDataComponent` | 22 weapons: tags, tier, slot, damage, mag size, ammo type, reload, status effects |
| `Armor.database` | `HullArmorDataComponent` | 3 tiers × 6 zone pieces: rating, durability, weight |
| `Enemies.database` | `HullEnemyDataComponent` | 6 archetypes: HP, speed, damage, target zone, director cost, spawn mode (floor/vent/ceiling) |
| `Director.database` | `HullDirectorDataComponent` | state thresholds, budget curves, concurrent-special caps, pity timer |
| `Classes.database` | `HullClassDataComponent` | 4 classes: HP/weight/speed/noise values (D17), perk rows |
| `Contracts.database` | `HullContractDataComponent` | ship seeds/variant, enemy density, difficulty, mutators, loot table |
| `HullTiles.database` | `TileDataComponent` | wall rows (`RaycastRole: Wall`, colliders) |
| `DeckSurfaces.database` | `TileDataComponent` | floor/ceiling rows (`RaycastRole: Floor/Ceiling`) |

Stash/persistence: hub stash and progression persist via the engine's runtime state pattern (per-session global state à la TopDownRpg's `RpgRunState` — see `Engine.Tests/TemplateStateIsolationTests.cs`), serialized to the project's save location, not scene files.

### 13.5 Networking (co-op from day 1, D16)

- Use `Engine.Networking` as-is (listen-server host/connect, `[Sync]` 20 Hz snapshots, owner-writes `ClientSync` with server validation, RPCs, interest management — `docs/00-status-and-scope.md:35`), wired through the ArenaShooter pattern: manifest `Multiplayer` block + `NetworkSession.Host/Connect` + template-owned Desktop host.
- **Authoritative on host:** inventory, battery pickups, door locks, damage/armor zones, extraction, director state.
- **Owner-predicted:** local movement/camera; reconcile via the engine's prediction/reconciliation.
- **Replicated visuals:** every player's flashlight cone state (spot light params), muzzle flashes (temporary light entities), radio pings, squad panel state.
- Follow the `docs/40-template-promotion-and-cleanup-plan.md` discipline: engine-side fixes land in the engine with tests; game-specific authority logic stays template-side (§E of doc 40).

### 13.6 Engine feature map (exists vs. build)

**Exists (use, don't rebuild):**
- Raycast 2.5D renderer, billboard sprites with Z anchoring, per-column spot-cone lighting: `Engine/ECS/Systems/RaycastRenderSystem.cs:47`; gating on square `IsRaycastGeometry` maps (`Engine/Gameplay/Map.cs:444`); `RaycastViewComponent` (`ViewDistance` `:58`, `EnableLighting` `:128`).
- Raycast collision: `Engine/Gameplay/TileMapColliderSystem.cs:577`.
- Pathfinding stack: `NavigationGrid`/`AStarPathfinder` + registered flow-field/path-follow/avoidance systems (`docs/00-status-and-scope.md:24`).
- Built-ins to reuse: `HealthComponent`, `InteractionSystem`, `TriggerVolumeSystem` (`:25`), `AudioSystem` + buses, UI widget set (Panels/Labels/Images), `CurveTweenSystem`, particle pool, YAML strict serialization, databases.
- Template conveniences already solved by Doomlike: pause/rebind shell, settings (FOV/sensitivity/volumes/path budget), spatial one-shots, cached per-scene runtime lookups (`DoomRuntimeUtil` pattern), `raycast_floor.fx` (copy unchanged from `Editor.Backend/Templates/.fx/`).

**Build (custom, template-side):**
- All §13.2 components and §13.3 systems 1–7, 9; Tetris grid inventory + UI; fog-of-war minimap; noise events; 6-zone armor routing; status effects; director; class/perk bonuses; stash/progression; hub/lobby screens; muzzle-flash temporary lights.
- Per-player flashlight cone replication: drive scene `SpotLight2D` params per player from replicated state (not automatic).

### 13.7 Template registration checklist (from template conventions)

1. `scripts/build.ps1:31-37` — add `<Templates/HullBreach/Source/HullBreach.Gameplay/HullBreach.Gameplay.csproj>`.
2. `Engine.Tests/TemplateProfessionalizationRoundTripTests.cs:248-273` — add `HullBreachScenes_LoadStrictWithZeroRecoveryNotes`.
3. New `Engine.Tests/HullBreachTemplateTests.cs` on the `DoomlikeTemplateTests.cs` pattern (`TemplateBuildGate.BuildLock` harness, manifest/input assertions, scene/map/database/entity assertions, assets/credits/licenses assertions, e2e gameplay facts).
4. `docs/templates/30-licensing-and-credits.md` §3 asset rows + §4 presence list; copy licenses to `Licenses/`; regenerate `CREDITS.md`.
5. Root `README.md` template gallery + `docs/00-status-and-scope.md:53` game-templates row.
6. `docs/templates/<NN>-<project>-template.md` + template `README.md` with **valid** relative links (existing template READMEs contain broken links — don't replicate).

## 14. Content & Placeholder Assets

User sources placeholders (D20). Rules:

- **CC0-only policy** (`docs/templates/30-licensing-and-credits.md:7-10`): every asset gets a row in doc 30 §3 **before** landing, license copies under `Licenses/`, `CREDITS.md` regenerated from doc 30. AI-generated assets need a policy ruling recorded in doc 30 first (CC0 wording doesn't cover them).
- Authoring chain for tiles: `.pxgrid.yaml` (PixelArt) → PNG atlas; sprites via `.sprsheet` metadata referencing bare asset keys.
- Copy unchanged from Doomlike: `Effects/raycast_floor.fx` (must stay identical to `Editor.Backend/Templates/.fx/raycast_floor.fx`), `Kenney Future.ttf` (credited), optionally the CC0 synthesized audio set (credited).

### Placeholder asset list (everything the design implies; the sourcing checklist)

- **First-person viewmodels:** 22 weapon sprites (§5) + hands/base viewmodel layer; HUD weapon icons ×22.
- **Class billboards:** 4 squad suits (per reference image), with aim/kneel pose, downed pose, pinned pose.
- **Enemies ×6:** Skitterer (+ ceiling-vent variant), Husk, Weaver (ceiling-mounted), Shrieker, Acid Spitter, Brute.
- **Armor:** 3 tier sets; 6-limb HUD status diagram (healthy/damaged/broken).
- **Items:** salvage ×6, battery, Field Med, ammo pickups ×4, dropped-gear container, extraction switch, terminals.
- **Effects/projectiles:** muzzle flash, laser/plasma bolts + impacts, rocket + explosion, flamethrower stream/burn, arc/electric, acid glob + corrosive puddle decal, vent-breach effect, brownout flicker.
- **Tiles:** ship wall atlas, floor/ceiling surface atlas (6 sectors' vocabulary: grates, panels, organic corruption decals, hazard-striped door frames, breaker panels, emergency light fixtures with normal + alarm-red states, vent grates).
- **UI:** helmet portraits ×4 + class icons, perk icons ×12, Credits/XP icons, battery bar states (normal/brownout/blackout), squad-state indicators, minimap room outlines + dots, inventory grid cells, crosshair, panel accents.

## 15. Audio

- **Mixer:** `HullBreachMixer.mixer` — buses Master / Music / SFX / Radio (Doomlike's `DoomMixer.mixer` is the shape to copy).
- **SFX list (synthesized/CC0 placeholders):** weapon families (rifle/sniper/pistol/shotgun/MG/rocket/flame/arc/plasma/acid), reload, flashlight toggle, battery pickup, brownout flicker + radio crackle, blackout cut, radio ping, Shrieker wail, acid spit, vent breach, alarm during horde, extraction countdown + departure, footsteps metal (walk/sprint), door open/sealed deny, terminal hack, revive, downed heartbeat, enemy hurt/die, player hurt, UI clicks.
- **Music:** ambient engine-hum loop (Doomlike's `music_engine_loop` pattern) + intensity layer during Peaks/horde waves.

## 16. Milestones

1. **Skeleton:** clone Doomlike working tree → rename to `HullBreach`; add `Engine.Networking` + ArenaShooter-style host; project boots co-op empty Lobby scene. Registration checklist §13.7 (1)–(3) done with a stub test suite. *Verify: strict scene load round trip + headless host/join.*
2. **Solo sim core:** Ship scene with raycast geometry; player controller (§13.3.2 movement + sprint), flashlight/battery system, one swarm enemy (Husk) with pathfinding, hitscan shooting + `HealthComponent`. *Verify: harness facts for movement/battery/kill.*
3. **Co-op session:** host/join lobby, movement + flashlight replication, server-authoritative damage, squad panel live. *Verify: two simulated clients in headless test.*
4. **Systems layer:** Tetris inventory, ammo pools, 22 weapons via `Weapons.database`, 6-zone armor + break effects, classes/perks, pickups. *Verify: database row resolution + combat routing facts.*
5. **Director & specials:** remaining 5 enemy archetypes, vent/ceiling spawns, director state machine, extraction countdown + horde. *Verify: director budget facts + full extraction e2e.*
6. **Meta & UI:** Hub/stash/contracts, post-raid credits/XP, HUD polish (limb diagram, minimap fog), inventory overlay UX, full audio pass. *Verify: stash persistence across runs.*
7. **Polish & promotion:** balance pass on D17 numbers, placeholder→final assets, template docs + credits/licenses complete, gallery/status rows, full test suite green.

## 17. Testing & Verification

- `Engine.Tests/HullBreachTemplateTests.cs` — harness per `DoomlikeTemplateTests.cs:32-183` (`TemplateBuildGate.BuildLock`, scripted `ScriptedInputSource`, strict scene loads).
- Strict-load round trip entry in `TemplateProfessionalizationRoundTripTests.cs`.
- Co-op harness: headless host + simulated client connections (ArenaShooter-style), asserting replication of battery/flashlight/damage/extraction.
- Assets/credits/licensing assertions mirror `DoomlikeTemplateTests.cs:838-931` (pixel sizes, slice names, wav headers, CREDITS coverage).
- Never hardcode volatile counts in docs; keep test totals in the suite itself.
- Verification runs against scratch copies of saved projects; back up `D:\GameDevelopment\TestFolderEngine\TestProject\` before schema changes (AGENTS rule 6).

## 18. Open Questions

- **Runtime sector stitching** (D14) — proceed with the assembler, or fall back to pre-stitched ships? Decide at Milestone 5 start.
- **Max level** — perks end at Lv 4; is Lv 4 the cap or do further levels grant stat-only gains? Decide during Milestone 4 balance.
- **Mutator list** — contract mutators are named but never enumerated; needs a list (e.g. blackout ship, doubled specials, cargo scramble). Decide in Milestone 5.
- **Real voice chat** — deferred (D13); revisit post-v1 if Steamworks voice becomes cheap to add.
- **Balance numbers** — all D17 placeholder values need a tuning pass; do not encode them in tests.
