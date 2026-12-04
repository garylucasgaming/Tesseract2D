# 15 — Current TODO: Beta v1

**Status:** `Planned`. Beta starts only after Alpha v1 acceptance ([12-future-roadmap.md](12-future-roadmap.md) §5). This document is the Beta task list; per the planning-document convention ([12-future-roadmap.md §Planning document map](12-future-roadmap.md)), it becomes the only active task list when the target flips. Until then it is planning material — do not start B-series implementation before B0 (Alpha closeout) completes.

Target definitions live in [12-future-roadmap.md](12-future-roadmap.md) §5. The Alpha task list lives in [14-alpha-todo.md](14-alpha-todo.md); its acceptance gates Beta.

## Design context — what the engine is being built for (author, 2026-12-02)

The engine is primarily built so its author can ship their games; the first post-Alpha project is porting the author's colony game (Dwarf Fortress / RimWorld-like) from a pure-code MonoGame prototype into this engine. That game generates a **3D voxel world from 3D noise and renders z-level slices** through layered tilemaps (the reason `GameScene` supports multiple `SceneMaps`), with open-air visibility into lower layers through a special fog generator. Beta tooling is prioritized by what that game needs; other users benefiting is welcome but secondary.

## How the node tools fit together

Four Beta tools are node-graph editors. Build the framework once, then each tool is a palette + node types + a runtime player:

- **Editor**: one shared React node-graph component (pan/zoom canvas, typed nodes, ports, edges) over a **versioned graph serialization format** (same YAML-DTO pattern as scenes/spritesheets) and a generic `graph.*` command surface.
- **Asset**: each tool saves a versioned asset (`.timeline`, `.dialogue`, `.noise`, later shader graphs).
- **Runtime**: each tool pairs with an engine-side player/sampler (`TimelinePlayer`, dialogue player, noise graph sampler) so game code consumes the saved asset — no codegen, no recompile; asset hot reload picks up edits.

Tool authoring is layered, not game-specific: the engine provides noise, curves, combine nodes, and events; each game provides the graph that wires them (e.g., the colony game's continentalness/erosion/peaks-and-valleys chains are game-specific graphs built from engine primitives).

## B-series tasks

### [ ] B0 — Alpha v1 closeout (gate for everything else)

**Criterion:** Alpha v1 accepted and clean. **Status:** open.

- [x] Commit the landed Alpha cycle (everything since `2e177bd`: A19 → A38 + the AI command bridge) — commit `6a9dfc5`, three-suite gate **201/201 Engine.Tests, 369/369 Engine.Frontend.Tests, 376/376 Editor.Backend.Tests**, render smoke PASS, link check PASS, diff-check clean.
- [x] DesktopGL standalone verification (A39, 2026-12-02): `Engine.Desktop.Host` + generated `Source/<Name>.Desktop` built and launched on a copy of the `Fonts` project; discovery, `<content>/Bin/Content`, gameplay assembly, manifest scene, tile database/map, UI font, and custom script types all loaded (`<project>/Temp/desktop.log`). Post-A39 gate: **212/212 Engine.Tests, 369/369 Engine.Frontend.Tests, 377/377 Editor.Backend.Tests**, render smoke PASS. Pixel acceptance and packaging stay Beta.
- [ ] Author GUI smoke of A27–A38 (the A21–A26 smoke drove A27–A32; the A33–A38 fixes still need a pass: created-script navigation into the Assets tree, `project.openCode`, hot-reload adding a fresh system via Managers & Systems, AI bridge via a pipe client, editor-window resizing below the target resolution, camera FOV gizmo, live Transform drag, launcher open speed).
- [ ] End-to-end Alpha acceptance run: create/open/edit/save a project from the editor, build its generated Desktop host, and launch outside the editor; author visual acceptance.
- Fold this B-series into [12-future-roadmap.md §5](12-future-roadmap.md) at acceptance; when the target flips, [14-alpha-todo.md](14-alpha-todo.md) is archived/replaced per the planning-document convention.

### [ ] B1 — Inspector display attributes, Timeline MVP, Curve editor

**Criterion:** readable, intent-revealing Inspector inputs; event-chain authoring; reusable curve assets. **Status:** planned.

- **Inspector display attributes (B1.1).** Define real attributes in `Engine.Core` (do NOT copy the `[Ignore]`-by-attribute-*name-string* quirk — new attributes are real attribute types): proposed starter set to walk against the author's real components (Audio, Physics, UI, …): `[EditorSlider(min, max, step)]`, `[EditorRange]`, `[EditorToggle]`, `[EditorColor]`, `[EditorMultiline]`, `[EditorAssetReference("png|sprsheet|…")]`, `[EditorDropdown(values)]`, `[EditorReadOnly]`. `PropertySchemaService` exposes a per-field `DisplayHint` in the schema DTO (plumbing exists end-to-end); the React Inspector renders specialized inputs per hint — the custom `ColorPicker` is reused for colors, and `[EditorAssetReference]` reuses the two-command navigation primitive (`tools.open` + `assets.navigate`/`assets.pendingNavigate`, landed A27) so clicking an asset field opens the Assets browser right on that file. Purpose (author): the Inspector currently reads as "a lot of text" with identical inputs; a `Speed: int` field should be able to display as a slider or other control chosen per component via attribute.
- **Timeline MVP (B1.2).** Lane-list editor (rows: fire GameEvent → wait N seconds → mode) over a versioned `.timeline` asset + a runtime `TimelinePlayer` engine component. Covers cutscenes/scripted events: chains trigger events one after another or simultaneously. Built on the working `GameEvent` wiring ([12-future-roadmap.md §3.6](12-future-roadmap.md): the `Editor/PropertyWrappers/` resolution layer is load-bearing). Keyframed transform/property tracks are deliberately a later timeline version, not B1.2.
- **Curve editor (B1.3).** `.curve` assets — **one curve per file** (author decision 2026-12-02; grouping can come later as a v2 container without breaking the default). Draggable control points on a rendered graph; interpolation modes (linear / monotone cubic / smooth); input domain → output range. Smallest tool of the cycle (2D canvas + draggable points, no node framework needed), and it unblocks B3's noise Spline node plus timeline easing later. Generalizes the recorded "curve/tween editor" roadmap item; the Minecraft-style terrain use (continentalness/erosion/peaks-and-valleys) is a game-specific graph composed from engine curves.
- **Viewport gizmo tooling (B1.4).** A gizmo wizard/creator for user-defined custom gizmos, plus toggles for which built-in gizmos are active in the viewport (author request 2026-12-02). Builds on the landed gizmo stack (`ViewportGizmoController`/`ViewportGizmoLayout`, A36's camera-FOV overlay as a first example of a non-transform overlay).
- **Camera background sprite (B1.5, awaiting author decision).** Render an authored background sprite behind everything for a `GameCameraComponent`. Deferred rather than faked because render order is explicit in both hosts (clear → tilemaps → entities → systems → UI), so a background must be a dedicated render stage, and runtime parity needs care. Recommended shape: a general render-layer/priority stage (which the colony game's z-slice layering wants anyway) instead of a camera-specific field; the author has not chosen yet (asked 2026-12-02).

### [ ] B2 — Node-graph framework + Dialogue tool

**Criterion:** one reusable graph editor; dialogue authored against databases. **Status:** planned.

- **Node-graph framework (B2.1).** Shared React node-graph editor component + versioned graph serialization + `graph.*` commands (list/open/save/validate), following the tool-framework conventions (stable ids, manifest, permissions). Every later node tool (B3, B4) is a palette on this base.
- **Dialogue tool (B2.2).** Branching dialogue nodes that reference **database rows** for text (rows addressable by `AssetID`/`DisplayName` — the recorded "Dialogue/quest tree editor backed by database strings" roadmap item) with choice edges and game-event hooks per node. Runtime dialogue player component. **Variables ride the save-state/global-variables system** ("global variables owned by `GameManager`, serialized alongside modified scenes" — the recorded roadmap prerequisite); dialogue does not invent its own store, so B2.2's variable nodes land with or after that system.

### [ ] B3 — Noise graph + Animation tree

**Criterion:** procedural generation authoring with live preview; event-driven animation switching. **Status:** planned.

- **Noise graph (B3.1).** Node tool over the B2 framework producing a versioned `.noise` asset plus an engine-side **deterministic, seedable graph sampler** (runtime evaluates the saved graph; world-gen code samples at coordinates without codegen). Node families: sources (Perlin, Simplex, Value, Worley, White — seedable), transforms (domain warp, remap/threshold, invert, falloff), combines (add, multiply, lerp, min/max, blend), **Curve nodes referencing `.curve` assets** (B1.3), and preview nodes. **FBM nodes expose amplitude, octaves, lacunarity, persistence** (plus seed, dimensionality, fractal type) as first-class node properties — every change re-renders the attached preview live. **2D and 3D sampling are first-class** (ports declare dimensionality). **Previews render 2D heatmaps, 1D cross-sections, and z-level slices with under-layer fog** — mirroring the author's colony-game rendering so generators are designed against exactly what the game displays. Upgrades the recorded "random-number and noise generators with preview tooling" roadmap item.
  - Open decision at B3 start: noise implementation source — vendor FastNoiseLite (single-file MIT, 3D-capable) behind a thin engine-owned interface vs. hand-rolling in `Engine.Core`. Lean: FastNoiseLite behind the interface so node types do not marry a library.
- **Animation tree (B3.2).** Node graph with state nodes (one per `.sprsheet` — A16 assets) and GameEvent-labeled transition edges; runtime engine piece: an animation-switching component that listens for events and changes the active sheet (the author's example: player controller listens for input, fires an event, switches the animation sheet). Cross-fade is optional/late. The engine gap is current-sheet switching in `AnimationSystem`, not authoring (`.sprsheet` authoring already exists).

### [ ] B4 — Shader prerequisites + Shader Forge

**Criterion:** custom shader authoring for MonoGame. **Status:** planned, late Beta.

- Prerequisites are substantial: `.fx` → `mgfx` compilation through the Content Pipeline, shader-preview viewport, and pipeline registration — **shader builds go through the author's dev-branch pipeline** (the same workflow that owns `.mgcb`/content; the editor never spawns mgfxc itself — author default).
- The tool itself is a node graph on the mature B2 framework (Shader-Forge-style: output-shape nodes, sampler/texture inputs, math nodes), compiling to effects consumed by the pipeline. Sits last so the framework and the pipeline relationship are both proven.

### [ ] B5 — 2D lighting (falloff map + normal-mapped)

**Criterion:** runtime lighting for tilemaps and sprites in two deliberately separate tiers — a simple falloff-map pass and a normal-map-aware pass. **Status:** planned, late Beta; tier 2 depends on B4's `.fx`/`mgfx` pipeline, tier 1 does not.

- **Tier 1 — falloff map (B5.1).** Accumulate authored 2D lights into a render target: each light contributes a radial/spot falloff (color, radius, intensity, falloff curve), composited additively and multiplied over the scene. Configurable ambient/darkness level, camera-relative light list, and light culling. No shader authoring required — this tier runs on plain render targets and fits the explicit render order in both hosts (clear → tilemaps → entities → systems → UI).
- **Tier 2 — normal-mapped (B5.2).** Per-pixel lighting that samples a normal map alongside the albedo and evaluates N·L against the same light set, with optional specular/rim terms. Depends on B4's effect pipeline; if B4 slips, this tier slips and tier 1 still ships. Normal-map textures are an authoring concern (companion texture key/asset) — the engine consumes them, it does not generate them.
- **Scope boundary:** these are runtime lights plus a minimal `Light2D` component/Inspector path; a full lighting editor (light placement/painting, occlusion or shadow authoring) remains the Full Release "2D lighting editor" in [12-future-roadmap.md §6](12-future-roadmap.md). Occlusion/shadows are not part of either B5 tier.

## Explicitly not in Beta (unchanged from the roadmap)

3D rendering, networking, Lua, Vulkan/other backends, localization-as-a-new-feature ([12-future-roadmap.md](12-future-roadmap.md) scope boundaries). Pathfinding, particles, pixel-art editor, atlas packer, bitmap font generator, sound editor, localization tooling, and YAML diff/merge stay in [12-future-roadmap.md §5](12-future-roadmap.md), interleaved by author priority. The AI bridge hardening (allowlist/auth token + MCP SDK wrapper) is recorded in [14-alpha-todo.md](14-alpha-todo.md)'s Beta backlog.

## Decision log

- 2026-12-02 — phasing: B1 attributes + timeline + curves; B2 framework + dialogue; B3 noise + animation tree; B4 shaders (author: "confident in your choices of ordering").
- 2026-12-02 — `.curve` assets: one curve per file (grouping may come later as a v2 container).
- 2026-12-02 — FBM parameters (amplitude, octaves, lacunarity, persistence) are first-class node properties; splines are an engine-level curve asset, not game-specific; continentalness/erosion/PV chains are game-specific graphs.
- 2026-12-02 — timeline MVP is event chains + delays; keyframed tracks deferred to a later timeline version.
- 2026-12-02 — dialogue variables ride the save-state/global-variables system (no separate store).
- 2026-12-02 — shader builds stay in the author's dev-branch pipeline; the editor does not spawn mgfxc.
- 2026-12-02 — inspector attributes are real attribute types in `Engine.Core` (not name-string detection like `[Ignore]`).
- 2026-12-02 — viewport gizmo wizard/creator and per-gizmo toggles added as B1.4 (author request).
- 2026-12-03 — 2D lighting added as B5 at the author's request, split into two tiers: a basic falloff map and a normal-map-interacting pass. The full "2D lighting editor" stays Full Release scope in [12-future-roadmap.md §6](12-future-roadmap.md).

## See also

- [12-future-roadmap.md](12-future-roadmap.md) — target definitions (§5 Beta v1) and hard-won constraints (§3.6 GameEvent wiring, §3.3 tools first-class)
- [14-alpha-todo.md](14-alpha-todo.md) — Alpha task list; A27's navigation primitive reused by B1.1
- [docs/00-status-and-scope.md](00-status-and-scope.md) — current status matrix
