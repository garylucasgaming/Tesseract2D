# Custom Node Creation Wizard — Plan

Plan for a tool/wizard that lets users create custom node types for the node graph editor (B2).
Status: **proposed, not yet implemented** — this doc is a plan, not a status record. Canonical status remains [docs/00-status-and-scope.md](00-status-and-scope.md); the active queue remains [docs/15-beta-todo.md](15-beta-todo.md).

## Background (current state)

- Node types are declarative YAML descriptors (`Editor.Backend\Graphs\NodeTypes\*.nodetype.yaml`) loaded by `Editor.Backend\Graphs\NodeTypeRegistry.cs` (`NodeTypeDescriptor` at :19; `LoadFile` :35; `RegisterDirectory` :118). Fields: Id, DisplayName, Category, Description, Inputs/Outputs, Properties.
- Runtime behavior is separate and consumer-owned: `INodeEvaluator` (`Engine\Runtime\NodeGraphEvaluation.cs:14`) implementations registered into `NodeEvaluatorRegistry` (:91). Built-ins such as `math.add` are currently **descriptor-only** (no runtime evaluator).
- Graph UI is React/Photino: `Engine.Frontend\frontend\src\components\GraphEditorTool.jsx`, palette served via `graph.*` commands registered in `Editor.Backend\Graphs\GraphCommands.cs` (wired in `Engine.Frontend\Host\EditorBackendHost.cs:141`).
- Graphs serialize via `Engine\Serialization\GraphSerializer.cs` (YAML DTOs, `*.graph` assets).

## Scope decision

Codegen (generating C# `INodeEvaluator` source) was considered and **deferred**:

- The editor still needs the YAML descriptor regardless — codegen is a superset, not a replacement.
- It would require runtime compilation infrastructure (Roslyn/MSBuild in the editor host) or a rebuild-and-restart loop; neither fits a wizard workflow.
- It conflicts with the documented Beta constraint "no codegen" ([docs/15-beta-todo.md](15-beta-todo.md), B2) and full visual scripting is deferred to Full Release v1.
- The evaluation model is still being shaped by B2 (`NodeEvaluatorRegistry` currently only holds sample evaluators), so generated code would churn.

Chosen path: **descriptor-only MVP → composite/behavior binding → revisit codegen later as an explicit scope decision**. Nothing in the descriptor-first design blocks codegen later.

## Phase 1 — Backend: node-type CRUD + validation (`Editor.Backend\Graphs\`)

- New `graph.nodeTypes.*` commands in `GraphCommands.cs`: `create`, `save`, `delete`, `validate` — wrapping `NodeTypeDescriptor` construction, YAML write to the project's node-type directory, and re-registration via `GraphToolService.RegisterNodeTypesDirectory` (GraphToolService.cs:38).
- Validation rules: unique Id, non-empty DisplayName, unique port ids, valid port types (`flow` / `data:string|number|bool|any`), well-formed property definitions.
- Tests: create → save → reload → `NodeTypeRegistry.TryGet` resolves; invalid descriptors rejected.

## Phase 2 — Wizard UI: modal inside GraphEditorTool.jsx

- Wizard as a modal/panel in the graph editor tool with steps:
  1. Identity (Id, display name, category, description)
  2. Ports (add inputs/outputs, pick type, order)
  3. Properties (name, type, default)
  4. Live preview (rendered node + YAML)
  5. Save + palette refresh
- Live validation wired to the Phase 1 commands; created node immediately appears in the `graph.nodeTypes` palette.

## Phase 3 — Behavior binding (follow-up)

- **Composite nodes**: the wizard can optionally point the new node at an existing `.graph` asset; runtime evaluation recurses into the wrapped graph. Engine-side seam stays in consumer-owned `INodeEvaluator` territory (Engine\Runtime\NodeGraphEvaluation.cs) — no engine→editor coupling.
- Simpler alternative: dropdown of evaluators registered in the current session.
- Explicitly out of scope: C# codegen — revisit after B2's evaluation model stabilizes.

## Guardrails

- No new engine-to-editor dependencies; descriptor files live in `Editor.Backend`.
- WinForms frozen; MockGame untouched.
- Doc sync (t2d-doc-sync) only if explicitly requested after implementation.
