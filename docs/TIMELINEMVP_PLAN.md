# TIMELINEMVP_PLAN — B1 Timeline MVP (event chains + waits)

**Status:** Implemented (Timeline MVP vertical slice: editor lane tool → versioned asset → runtime player → verification; play-once chains + waits only)
**Scope:** The Timeline MVP portion of [B1](15-beta-todo.md): a versioned `.timeline` asset representing **event chains + waits** — not a cutscene/tween timeline. Shipped as a vertical slice: editor lane tool → versioned asset → runtime player → verification.

## Design decisions (agreed)

1. **Action-based chain model.** A `.timeline` file under `Assets/Timelines/` contains **named free-form chains**; each chain is a flat sequence of **actions** with a type discriminator:
   - `Wait(seconds)` — advances accumulated time (the "delay from previous entry" mechanic).
   - `Event(GameEvent)` — fires a `GameEvent` (`TargetGameObject` + `TargetComponentTypeName` + `MethodName`, `Engine/Runtime/GameEvent.cs:16`), reusing the same serialized shape the inspector GameEvent widget produces (e.g. for `InputActionComponent`).

   ```yaml
   chains:
     intro:
       actions:
         - type: wait      # seconds: 1.5
         - type: event     # gameEvent: { target, componentType, method }
         - type: event
         - type: wait      # seconds: 0.5
         - type: event
   ```

   Delay-from-previous-entry emerges naturally from Wait placement; no delay arithmetic on insert/move/duplicate. A chain with no leading Wait fires immediately on `Play`.
2. **Runtime = ECS system + component** (no "player" classes; exemplar chain: `InputActionSystem` → component → reflective `GameEvent` invocation):
   - `TimelineComponent` — asset key, lazy-loads the `.timeline` like `CurveComponent.TryGetCurve` (`Engine/ECS/Components/CurveComponent.cs:32`); exposes `Play(chainName)` / `Stop()` callable as GameEvents.
   - `TimelineSystem` — `GameSystem` with `RequiredComponents = [TimelineComponent]`, `FrameUpdate`, `UsedInEditor = false`; walks active chains, firing `Event` actions via the existing cached-delegate invocation as accumulated time crosses each `Wait`.
3. **Play-once semantics for MVP.** A chain fires each event once; re-invoking `Play(chainName)` restarts it. No looping, no pause, no curve/easing integration.
4. **Lane editor UX:**
   - Chains as horizontal lanes; event actions as blocks labeled with target/method; Wait actions as gray spacer blocks labeled with the duration.
   - Blocks position left-to-right by accumulated time, so lane length reads as chain duration.
   - Event action editing **reuses the inspector GameEvent widget** (`InspectorWidgets.GameEvent`, `Engine/ECS/Attributes/ComponentInspectorSchemaBuilder.cs:233`) in a click-to-edit panel — no new event-editing UI.
   - Free-form chain names; add/remove/rename chains and actions.

## Phases

### Phase 1 — Asset + serializer (Engine)

- `Engine/Serialization/TimelineSerializer.cs`: `TimelineDataDto` with `Version` defaulted to `SerializationVersion.Current`, YAML round-trip — mirror `Engine/Serialization/CurveSerializer.cs` (DTO line 16, `Save`/`Load` line 52); version validation via `SerializationVersion.cs` like `CurveSerializer`/`SceneSerializer`.
- `Engine/Runtime/Timeline.cs`: runtime form (`Timeline`, `TimelineChain`, `TimelineAction` = Wait | Event, lookup-by-key helper mirroring `ResolveCurvePath` at `Engine/Runtime/Curve.cs:186-217`).
- Reuse the GameEvent serializable shape; add a DTO shim if GameEvent is not directly serializable.
- **Tests:** `Engine.Tests/TimelineTests.cs` — round-trip, Wait/Event ordering, immediate-fire with no leading Wait (mirror `Engine.Tests/CurveTests.cs`, e.g. `SerializerRoundTripsCurve` line 200).

### Phase 2 — Editor backend

- `Editor.Backend/Timelines/TimelineToolService.cs`: `List/Get/Save`, `RequireTimelinesRootPath()` off `EditorSceneSession`, emits `ProjectFilesChanged` on save — mirror `Editor.Backend/Curves/CurveToolService.cs`.
- `Editor.Backend/Timelines/TimelineCommands.cs`: `timeline.list` / `timeline.get` / `timeline.save` with `CommandMetadata` — mirror `Editor.Backend/Curves/CurveCommands.cs:27`; register in `Engine.Frontend/Host/EditorBackendHost.cs:137`.
- Asset registry: add `["timeline"] = ("Timelines", [".timeline"])` to `Editor.Backend/Assets/AssetKeyCommands.cs:17-23` so `.timeline` is pickable in inspector asset-reference pickers (`assets.keys`).
- **Tests:** `Editor.Backend.Tests` for the service (save/list + `ProjectFilesChanged`, following `Editor.Backend.Tests/ProjectFileCommandsTests.cs:133`).

### Phase 3 — React lane editor

- `Engine.Frontend/frontend/src/components/TimelineEditorTool.jsx` — lane view per the UX decisions above; self-refresh on `timeline.save` and `ProjectFilesChanged`; model on `frontend/src/components/CurveEditorTool.jsx`.
- `Engine.Frontend/tools/builtins/timeline-editor/tool.json` — copy the `curve-editor` manifest shape (id, dock, permissions, allowed commands/events, `defaultGeometry`).
- Wire `frontend/src/components/ToolHost.jsx` (`REAL_TOOL_BODIES` line 21) + import; no `BuiltInToolIds` entry needed (manifest-driven).
- **Tests:** `Engine.Frontend.Tests/TimelineBundleTests.cs` mirroring `Engine.Frontend.Tests/CurveBundleTests.cs` — ToolHost body registered, all three `timeline.*` commands wired, manifest/README parity.

### Phase 4 — Runtime wiring

- Register `TimelineSystem` in the default system set (`Engine/ECS/Managers/SystemsManager.cs:59-114`).
- Inspector: `TimelineComponent` with an asset-reference property (`.timeline` key) so it is authorable in the inspector.
- Smoke path: a GameObject with `TimelineComponent` → `Play("chain")` (e.g. from an InputAction GameEvent) fires the chain's events with waits honored.
- **Tests:** engine-side evaluation test for the system loop (wait accumulation, event firing order, `Play`/`Stop`).

### Phase 5 — Wrap-up

- Update the `B1` status line in `docs/15-beta-todo.md` (Timeline MVP portion).
- Optional: `t2d-doc-sync` / `t2d-reviewer` pass — only if explicitly requested.

## Verification strategy

- Targeted builds: `Engine`, `Engine.Tests`, `Editor.Backend.Tests`, `Engine.Frontend.Tests` (`-v q --nologo`, capped output).
- Serialization round-trip on a scratch copy under `D:\GameDevelopment\TestFolderEngine\TestProject\` only if explicitly requested.

## Precedents referenced

- Curve asset slice: `Engine/Serialization/CurveSerializer.cs`, `Engine/Runtime/Curve.cs`, `Editor.Backend/Curves/CurveToolService.cs`, `Editor.Backend/Curves/CurveCommands.cs`, `Engine.Frontend/tools/builtins/curve-editor/tool.json`, `frontend/src/components/CurveEditorTool.jsx`.
- Runtime GameEvent chain: `Engine/ECS/Systems/InputActionSystem.cs:13`, `Engine/Runtime/GameEvent.cs:16`.
- Tool surfaces: `Editor.Backend/Tools/ToolManifestLoader.cs:12`, `frontend/src/components/ToolHost.jsx:21`.
