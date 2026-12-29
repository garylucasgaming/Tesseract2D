# ArenaShooter Template

Top-down wave-survival arena shooter: aim with the mouse, fight escalating enemy waves (Crawler, Skitterer, Bruiser, Bomber), collect health/ammo/weapon/upgrade pickups, upgrade and reload, chase a high score. Multiplayer supports code-over-internet and one-click LAN play (see [Networking](#networking)). See [docs/templates](../../docs/templates/) for the template-series plan.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root.
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/ArenaShooter.Desktop -- --project <path to this folder>`.
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `ArenaShooter.Gameplay`.

Target platform: DesktopGL (1280x720 windowed).

## Controls

From `Content/GameplayInput.inputactions` (every action has a gamepad binding; Aim uses the mouse or the right stick):

| Action | Keyboard / Mouse | Gamepad |
|---|---|---|
| MoveX / MoveY | `WASD`, arrows | Left stick (Axis0/Axis1) |
| AimX / AimY | — (mouse aims at the absolute cursor) | Right stick (Axis2/Axis3) |
| Shoot | Mouse left | Right trigger |
| Reload | `R` | X |
| Confirm | `Enter` | A |
| Cancel | `Escape` | B |
| Menu | `Escape` | Start |

Lobby Host/Join is driven by the on-screen buttons (Confirm/Escape); no separate input actions are bound yet.

## Networking

Hosting works out of the box on the local network, and over the internet when your router allows UPnP/IGD. There are two supported connection paths; punch/NAT traversal is not one of them (see [Appendix: advanced NAT punch](#appendix-advanced-nat-punch-opt-in)).

### 1. Join by room code over the internet

1. **Host:** press **HOST** in the lobby. The engine asks your router (UPnP/IGD) to map the game's UDP port (default `27015`, from the project manifest `Multiplayer` block) and learns the router's external IPv4 address. Hosting never waits on the router — LAN play works immediately.
   - `Hosting — checking your router…` means discovery/mapping is still running.
   - `Hosting — share the room code` means the mapping succeeded and the displayed room code/address is the router's public endpoint. Press **Copy Code** and send the room code to the other player.
   - The mapping uses a short lease (300 s) renewed while you host and is deleted when hosting stops; a crashed process leaves only a mapping that expires.
2. **Join:** paste the room code into the join-code field (the address field also accepts an `ARENA…` code or a plain `ip`, `ip:port`, or hostname) and press **JOIN**.
3. On a new build, allow the app through Windows Firewall if prompted.

If your router has UPnP disabled or refuses the mapping, the lobby reports `Your router blocked automatic hosting — forward UDP <Port> once, or play on LAN`. **Manual port-forward fallback:** in your router's port-forwarding settings, forward UDP `27015` (or your manifest `Multiplayer.Port`) to this machine's LAN IPv4 address once, then have the joiner enter your public IP and port in the Join fields. On the LAN, the one-click list below needs no setup.

If your ISP shares one public address across customers (CGNAT, `100.64.0.0/10`) or the mapping cannot be verified, the lobby reports `Your ISP prevents direct hosting`. Direct internet hosting is not possible in that case; play on LAN (a relay service is deferred).

### 2. One-click LAN

While hosting, the game broadcasts a LAN discovery beacon every ~2 s (game name, host player name, player count, game port) and stops when hosting ends. In another player's lobby on the same network, nearby hosts appear in the **LAN games** list (up to three entries showing host name and player count, or `No LAN games found`). Click an entry to join — no room code and no router setup.

### Appendix: advanced NAT punch (opt-in)

NAT hole-punching is probabilistic and is no longer a default path; the lobby status lines and default flow do not mention it. It remains available as an opt-in tool when automatic mapping fails and LAN is not an option:

1. Run the punch introducer: `dotnet run --project tools/punch/PunchServer -- --port 27016` (see [`tools/punch/PunchServer/README.md`](../../tools/punch/PunchServer/README.md); pass `--advertise-host <public-ip>:<game-port>` when it runs on the host's LAN).
2. Enable `Multiplayer.NatPunch: true` and set `Multiplayer.PunchServerAddress` in the project manifest. The lobby then generates and registers a punch room code instead of showing the UPnP status/room-code flow.

Punching is NAT-dependent and can still fail behind symmetric NAT or CGNAT; see [docs/39-native-p2p-networking-plan.md](../../docs/39-native-p2p-networking-plan.md) for the full design and history.

## Architecture

- **Scenes:** `Content/Assets/Scenes/Arena.scene` (combat) and `Lobby.scene` (menus).
- **Scripts (7):** `ArenaWeaponDataComponent`, `ArenaEnemyDataComponent`, `ArenaPickupDataComponent`, `ArenaWaveDataComponent` (database row types), `ArenaRuntimeUtil` (shared helpers).
- **Data:** `Databases/` — `Weapons` (fire rate/spread/pellets/magazine), `Enemies` (HP/speed/contact behavior/scale), `Pickups` (health/ammo/weapon/upgrade kinds), `Waves` (per-wave enemy counts, spawn interval, spawner count). No prefabs; actors are script/scene-authored.

## Gameplay rules

- **Waves:** `Waves.database` rows chain Wave01..Wave08; each row sets enemy counts, spawn interval and spawner count. Enemies scale via the `Scale` field.
- **Weapons:** each row defines damage, fire interval, spread cone, pellets, projectile speed, magazine size and reload time; the projectile visual is shared (`ProjectileSprite`).
- **Pickups:** kinds `Health`, `Ammo` (refills `TargetWeapon`), `Weapon` (grants `WeaponGrant`), `Upgrade` (applies `UpgradeModifier` = Pierce/Explosive/Enlarged). `Lifetime` despawn is per row.

## Assets and content

All visual/audio assets live under `Content/Assets/`:

- `Textures/` — atlas PNGs (`players`, `enemies`, `weapons`, `projectiles`, `pickups`, `tiles`, `ui`) plus `particles/` individual emitter textures.
- `Spritesheets/` — `.sprsheet` files cutting the atlases into named slices (schema: `Version/Name/TexturePath/CellWidth/CellHeight/Spacing/Margin/Slices`).
- `Audio/` — `sfx_*.wav` sound effects (see `Licenses/arenashooter-synthesized-audio_CC0.txt` for the mapping and intended use of each clip).

**Sprite key convention:** the database sprite fields (`EnemySprite`, `ProjectileSprite`, `PickupSprite`) are single strings encoded as `<sheetName>:<sliceIndex>` — e.g. `enemies:0` is slice 0 of `enemies.sprsheet`, resolved relative to `Content/Assets/Spritesheets/` exactly like `SpriteComponent.SpriteSheetPath` + `SliceIndex`. `DeathParticles` holds a semantic effect key (`death_explosion_small` / `death_explosion_large`) that the particle-emitter scene wiring resolves to `ParticleEmitterComponent` entities using the `Textures/particles/*` textures.

**Audio convention:** audio is wired per-entity with `AudioComponent.SoundPath` (asset key relative to `Content/Assets/Audio/`, e.g. `sfx_shoot_pistol`), matching the Survival template. There are no audio fields on the database row types; per-weapon/per-enemy sounds map as documented in `Licenses/arenashooter-synthesized-audio_CC0.txt` (Pistol=`sfx_shoot_pistol`, Shotgun=`sfx_shoot_shotgun`, SMG=`sfx_shoot_smg`, Bomber/Bruiser deaths=`sfx_explosion_large`, etc.).

## Adding content

1. **Sprites:** add a slice to the relevant `.sprsheet` (and, for new art, extend or add an atlas under `Textures/`), then reference it as `<sheetName>:<sliceIndex>` in a database field.
2. **Weapons/enemies/pickups:** add a row to `Databases/*.database` (unique, nonempty `AssetID`) with a valid `*Sprite` key.
3. **Audio:** drop a `.wav` into `Audio/` (the content pipeline compiles `.wav` as SoundEffect; `.ogg` compiles to Song and is not usable for `AudioComponent` sfx), wire an `AudioComponent` entity with `SoundPath = <filename without extension>`, and record it in `Licenses/`.
4. **Particles:** point `ParticleEmitterComponent.TexturePath` at one of `Textures/particles/{muzzle_flash,spark,smoke_puff,flash_circle,dust,fire}` (individual 128px textures; the `particles.sprsheet` atlas exists for preview/frame use, not emitters).
5. Rebuild `Content/Bin` and the `ArenaShooter.Gameplay` project.

## Known limitations

- Direct internet hosting depends on a UPnP/IGD-capable router; without one, forward UDP 27015 manually or play on LAN. CGNAT/ISP-blocked connections need a relay (not built yet).
- Reload feedback plays `sfx_reload.wav` on reload start; dry fire reuses `sfx_ui_error.wav` (see the audio license note).
- All engine clips are one-shot `.wav` SFX; there is no music loop yet — add one under `Audio/` and wire it via an `AudioComponent` (`IsLooping`) if wanted.

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (Kenney Desert Shooter Pack, Pixel UI Pack, Particle Pack, plus the derived-assets and audio provenance notes).
