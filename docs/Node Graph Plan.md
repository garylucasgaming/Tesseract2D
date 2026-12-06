# Node Graph Framework — Implementation Plan

**Status:** `Active` — implementation plan for the shared node-graph framework portion of [B2](15-beta-todo.md) (`docs/15-beta-todo.md:8`, `:14`). Dialogue tool and Animation tree are **out of scope** for this plan.

**Goal:** one shared framework — typed-port React graph editor + `graph.*` commands + versioned YAML-DTO `.graph` assets + runtime player — that later consumers (Dialogue, Noise, Animation Tree, Shader Forge) plug into without codegen.

**Explicitly out of scope:** Dialogue tool, Animation tree, Noise sampler/Shader Forge node types. The framework ships with a *generic* graph model and a consumer-extension seam, proven by a sample/echo consumer, not a real tool.

## Architecture decisions to lock first

1. **Two registries, one node-type id.** The hard part of a shared framework is separating *editor shape* from *runtime behavior*:
   - **Node type descriptor** (editor side): declarative data — id, display name, category, input/output ports with type ids, default properties — served to React via a `graph.nodeTypes` command. No codegen; consumers register descriptors in the editor backend.
   - **Node behavior** (engine side): `Engine.Core` evaluation keyed by the same node-type id. Consumers implement evaluators; the framework only provides graph traversal/evaluation plumbing.
   - This is the seam that keeps the framework reusable without `Engine.Core` → editor coupling (see [AGENTS.md](../AGENTS.md) hard rule 2).
2. **No graph library.** `Engine.Frontend/frontend/package.json:13-20` has only `react`/`react-dom` and Canvas precedent exists (`CurveEditorTool.jsx`, `SpriteEditorTool.jsx` with pan/zoom). Hand-roll the graph editor on Canvas/DOM to match tool precedent — no reactflow dependency. *(Open question: adding `@xyflow/react` would change Phase 3.)*
3. **New asset type `.graph`** registered in `Editor.Backend/Assets/AssetKeyCommands.cs:17-23` (`AssetTypes["graph"]` → `Graphs` subfolder).

## Phase 1 — Core graph model + serializer (Engine)

- `Engine.Core` runtime types: `NodeGraph`, `GraphNode`, `NodePort` (direction, type id), `GraphEdge`; ports are *typed* via string type ids with a small builtin type set (`flow`, `exec`, `data:*` hooks for later consumers).
- `Engine/Serialization/GraphSerializer.cs` mirroring `CurveSerializer` (`Engine/Serialization/CurveSerializer.cs:16-39`): `GraphDataDto` with `Version = SerializationVersion.Current`, YAML save/load, version validation (`SerializationVersion.Validate`, `SerializationVersion.cs:12-22`).
- Generic evaluation contract: ordered/exec-flow traversal over typed ports, with `INodeEvaluator` resolved by node-type id — framework provides traversal + cycle detection, not consumer logic.
- **Verify:** round-trip + version-rejection tests in `Engine.Tests` (scratch copies only; no live test projects).

## Phase 2 — Editor backend commands

- New `Editor.Backend/Graphs/`: `GraphToolService` + `GraphCommands` (`graph.list/get/open/save/validate/nodeTypes`), following `CurveToolService.cs:28-33` (recursive `*.graph` enumerate) and `CurveCommands.cs:27` metadata (`MutatesScene:false`, `ProjectFilesChanged` on save only).
- `graph.validate`: dangling ports, type mismatches, unconnected required inputs, cycles, unknown node-type ids.
- `graph.nodeTypes`: serves registered node descriptors (decision 1); framework ships 1–2 sample descriptors as the reference pattern for consumers.
- Register in `Engine.Frontend/Host/EditorBackendHost.cs:96-152` (alongside `CurveCommands` at ~137).

## Phase 3 — React graph editor tool (greenfield)

- `frontend/tools/builtins/graph-editor/tool.json` copying `curve-editor/tool.json:1-19` (surface `react`, dock `center`, allowed `graph.*` commands + events); C# side `BuiltInToolIds`/`BuiltInToolManifests`.
- Body component in `frontend/src/components/GraphEditorTool.jsx`, wired into `ToolHost.jsx:21-35` (`REAL_TOOL_BODIES`), using `sendCommand`/`subscribe` from `bridge.js:7-50`.
- Core editor features: pan/zoom (Canvas precedent), node palette from `graph.nodeTypes`, drag-connect with typed-port matching (reject incompatible links client-side too), node property editing via descriptor metadata, save via `graph.save`, inline validation feedback from `graph.validate`.
- **Verify:** mirror `Engine.Frontend.Tests/CurveBundleTests.cs:27-67` with a `GraphBundleTests`.

## Phase 4 — Runtime player (Engine)

- `Engine/ECS/Components/GraphComponent.cs` on the `CurveComponent` lazy-load pattern (`CurveComponent.cs:32-45`): asset key → `GraphSerializer` load → evaluate; key resolution via `IEngineContext` paths (`Engine/Runtime/Curve.cs:191-205`).
- `GraphSystem` (`GameSystem`, `UsedInEditor=false`) registered in `Engine/ECS/Managers/SystemsManager.cs:59-114`, following the `TimelinePlayer` shape defined in [TIMELINEMVP_PLAN.md](TIMELINEMVP_PLAN.md):25-26 — Play/Stop as `GameEvent` hooks so all consumers get the same trigger contract.
- **Verify:** build `Engine` + `Engine.Tests` with .NET 8 per `.csproj`; no `Engine.Core` editor references (grep check).

## Phase 5 — Wiring & doc surface

- `AssetTypes["graph"]` registration (asset-key pickers get `.graph` for free via `assets.keys`, `AssetKeyCommands.cs:41-50`).
- Update `docs/00-status-and-scope.md` + [15-beta-todo.md](15-beta-todo.md) item B2 only when doc sync is explicitly requested (doc sync is opt-in; `t2d-doc-sync` skipped until then).

## Sequencing / session hygiene

- One session per phase (Phase 1 → 2 → 3 → 4 → 5); each ends with its targeted tests green before moving on.
- Phases 1–2 and 4 are C#-only and independent of Phase 3's React work, so 3 can proceed in parallel with 4 after 2.

## Open questions before implementation

1. Node-type extension mechanism: consumers registering descriptors via a C# registry call (like `CurveCommands.Register`) vs declarative YAML node-type files shipped with the tool. (Registry call is simpler and matches repo patterns — recommended.)
2. Confirm hand-rolled graph editor vs adding a library dependency (Phase 3).
3. File extension preference: `.graph` vs `.nodegraph`?
