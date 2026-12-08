# Noise Graph — Plan (B3, noise half)

Plan for the `.noise` deterministic seedable sampler and node graph (the noise half of B3). The animation tree is a separate B3 item, out of scope here.

Status: **proposed, not yet implemented** — this doc is a plan, not a status record. Canonical status remains [docs/00-status-and-scope.md](00-status-and-scope.md); the active queue remains [docs/15-beta-todo.md](15-beta-todo.md).

## Background (current state)

- B2 graph framework exists: `graph.*` commands (`Editor.Backend\Graphs\GraphCommands.cs`), `GraphToolService` + `NodeTypeRegistry` with declarative descriptors discovered from `Editor.Backend\Graphs\NodeTypes\*.nodetype.yaml`, React `GraphEditorTool.jsx`, `Engine\Serialization\GraphSerializer.cs` (YAML DTO `.graph` assets), and runtime evaluation via `INodeEvaluator` (`Engine\Runtime\NodeGraphEvaluation.cs:14`) + `NodeEvaluatorRegistry`.
- Built-in math node types (`math.add` etc.) are currently **descriptor-only** — runtime evaluators must be added to satisfy the "math combines" requirement.
- `.curve` assets exist (`Engine\Runtime\Curve.cs`, `Engine\Serialization\CurveSerializer.cs`) with the `CurveComponent` asset-key binding pattern the noise component should copy.
- No noise code exists in the repo yet.

## Decisions

- `.noise` assets are **graph-native**: a serialized node graph in versioned YAML-DTO (like `.graph`), with the `.noise` extension marking it as a sampler. Reuses the shared B2 framework fully.
- The noise core is the **FastNoiseLite library vendored into the engine** (single MIT-licensed C# source file), not a NuGet dependency. Lives in `Engine\Noise\` (namespace `Engine.Core.Noise`, following the `Engine/<Area>` → `Engine.Core.<Area>` convention) so any engine system or component can use it directly.
- Previews are **backend-rendered PNGs** via a `noise.preview` command; React only displays the image (sampling thousands of points over JSON would be too slow).

## Phase 1 — `Engine.Core.Noise` (vendored FastNoiseLite)

- Vendor FastNoiseLite unmodified as `Engine\Noise\FastNoiseLite.cs`.
- Engine-facing wrapper API in `Engine\Noise\`:
  - `Noise.Create(NoiseType.Perlin, seed: 42, frequency: 0.05f)` returns a sampler; chain `.WithFbm(octaves, lacunarity, gain)` for first-class FBM params. Frequency is scaled so callers pass **tile coordinates** (integers need offset/normalization handled internally, else Perlin at integer coords returns 0).
  - Two return flavors per sampler: `Sample` (raw `-1..1`, FastNoiseLite native) and `Sample01` (`0..1`, what tile thresholds want). 2D and 3D overloads (`Sample01(x, y, z)` for z-level slices).
  - Static conveniences for one-off/component use: `Noise.Get(NoiseType, x, y, seed: …)` / `Noise.Get01(...)`; each call uses a pooled generator — no hidden global state, thread-safe.
- Wrapper classes also expose domain warp, remap/invert, and falloff shapes (matching the FastNoiseLite parameter model).

Usage example (the intended flow):

```csharp
var noise = Noise.Create(NoiseType.Perlin, seed: 42, frequency: 0.05f)
                  .WithFbm(octaves: 5, lacunarity: 2.0f, gain: 0.5f);

int width = 128, height = 128;
var heights = new float[width, height];

for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
        heights[x, y] = noise.Sample01(x, y);   // 0..1 normalized

// map heights to tiles (tilemap API illustrative)
for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        float h = heights[x, y];
        var tile = h switch
        {
            < 0.35f => TileId.Water,
            < 0.55f => TileId.Grass,
            < 0.75f => TileId.Forest,
            _       => TileId.Mountain,
        };
        tilemap.SetTile(x, y, tile);
    }
```

Colony-sim z-slices are the same loop extended to 3D:

```csharp
var noise3 = Noise.Create(NoiseType.Simplex, seed: 7, frequency: 0.04f);

for (int z = 0; z < depth; z++)          // z-level slice rendered as a tilemap layer
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            map[x, y, z] = noise3.Sample01(x, y, z);
```

Rule of thumb: `Noise.Get`/`Noise.Get01` for one-off/component code, `Noise.Create(...)` samplers for hot loops and the `.noise` graph runtime.

- Determinism contract: same seed + params → identical values across runs and platforms, verified by golden-value tests.

## Phase 2 — Node types + runtime evaluators

- `noise.*` descriptors in `Editor.Backend\Graphs\NodeTypes\`: `noise.perlin`, `noise.simplex`, `noise.value`, `noise.worley`, `noise.white`, `noise.fbm`, `noise.warp`, `noise.remap`, `noise.invert`, `noise.falloff`, `noise.curve` (`.curve` ref), with `data:number` typed ports.
- `INodeEvaluator` implementations registered into `NodeEvaluatorRegistry` — consumer-owned, no engine→editor coupling. Evaluators build `NoiseSettings` from node properties and sample through the Phase 1 instance path.
- This phase also fills the currently descriptor-only `math.*` evaluators needed for math combines (add/mul/min/max/lerp).
- Validation: required inputs present, seed/property handling, DAG (no cycles).

## Phase 3 — `.noise` asset + serializer

- Versioned YAML-DTO `.noise` asset via the existing graph serialization path (`.noise` extension marks it as a sampler); project `Noises/` folder convention.
- A single root output node defines the final sampler.
- Disk-load/activation through `GameHost` (not `SceneManager`), following the `.curve`/`.graph` patterns in [docs/03-projects-and-serialization.md](03-projects-and-serialization.md).

## Phase 4 — Editor tool + previews

- Noise tool surface reusing `GraphEditorTool.jsx` components with the noise palette + a preview panel.
- `noise.preview` backend command rasterizes to PNG served to React: 2D grayscale slice, 3D z-slice, and z-slice fog preview.
- `.curve` refs resolved before rasterizing; re-preview on graph edits.

## Phase 5 — Runtime consumption

- `NoiseComponent` (asset key binding, modeled on `CurveComponent`) + a sampling API so gameplay/world-gen components evaluate the `.noise` graph per-position, including z-slice evaluation for layered tilemaps.
- The graph runtime plugs into the Phase 1 call pattern as `NoiseGraphSampler.Sample01(x, y, z)` — same loop shape as the primitive samplers.

## Phase 6 — Verification

- Golden-value determinism tests (same seed → identical samples across runs).
- `.noise` serializer round-trip tests.
- Preview command smoke test; build affected `.csproj`s only (no solution build).
- Runtime/serialization round-trip against scratch copies of saved projects only if explicitly requested.

## Guardrails

- No new engine→editor dependencies; runtime stays in `Engine/`, descriptors and preview commands in `Editor.Backend`.
- WinForms frozen; `MockGame` untouched; 2D-only scope (DesktopGL for Alpha targets).
- Doc sync (`t2d-doc-sync`) only if explicitly requested after implementation.
