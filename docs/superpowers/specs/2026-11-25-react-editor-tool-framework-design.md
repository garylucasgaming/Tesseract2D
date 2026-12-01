# React Editor Tool Framework — Design

**Status:** `Approved design`; host-side portions are `Experimental` — the tool registry, manifest loader, command catalog, eight built-in manifests, generic declarative-view renderer, all eight built-in React bodies, and tier-3 unavailable listing are landed (`Engine.Frontend/Host/EditorBackendHost.cs:52-59`, `Editor.Backend/Tools/ToolManifestLoader.cs:6-10`, `Editor.Backend/Tools/BuiltInToolIds.cs:7-25`, `Editor.Backend/Commands/CommandDispatcher.cs:128-182`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:12-20`, `:87`). The declarative view wizard and executable tier-3 contributed handler ABI remain `Stub`/design; `views.json` is inert metadata for React tools.

**Approved:** 2026-11-25. This spec records the design decision made while planning the React editor. It was written before implementation landed; current status is split as described above.

## Intent

Create one authoring framework for editor tools and use it for both the tools shipped with the engine and tools made by people using the engine.

The same folder shape, manifest, lifecycle, command/event surface, and Create Tool wizard should serve:

1. Built-in tools shipped with Tesseract2D.
2. Project-specific tools made by someone who is not a strong programmer.
3. Shared/forked tools distributed by other engine users.

Built-in tools are reference implementations, not privileged panels. If someone wants to change the database viewer or tilemap editor, the process is the same as creating a new tool: copy the tool folder, edit the manifest/views, and reload the editor.

**Author-stated intent:** the engine will be free or open source, with no monetization plan. Therefore this design deliberately does not require an approval service, license enforcement, paid store, or central distribution service. Sharing a tool should be as simple as copying a folder or repository.

## Why this is being decided now

[08-react-editor-boundary.md](../../08-react-editor-boundary.md) already describes a React/Photino host with a native MonoGame viewport and a JS↔.NET command/event bridge. Its proposed command surface includes `tools.open` and dockable tool surfaces; the Alpha built-ins are hierarchy, database, tilemap, inspector, console, input-actions, and assets; the duplicate project tool was removed, and animation surfaces are Alpha AX1 targets while particles and richer/advanced authoring remain later Beta. The typed bridge, built-in tool commands, and all eight React bodies are implemented; the engine-facing build-job API and tier-3 contributed handlers remain design.

[12-future-roadmap.md](../../12-future-roadmap.md) says tools are a first-class concern and should be dockable surfaces. It also says the missing piece for modding is convention and distribution, with a third-party tool API in Beta and a plugin/tool extension manager in Full Release.

Deciding the contract before the Alpha editor tools are built lets the built-ins use the public surface from the start instead of being bolted on later.

## Goals

- Make tool creation easy enough for a game developer with modest programming skills.
- Use one framework for built-in and third-party tools.
- Make built-in tools readable examples that can be copied and modified.
- Keep all engine access behind the DTO/command/event boundary; never send raw engine objects to React (`docs/08-react-editor-boundary.md:65-75`).
- Version the manifest and command contracts so later plugin support does not require rewriting early tools.
- Keep the first version local, self-contained, and human-readable.

## Non-goals

- No WinForms plugin system. WinForms is frozen.
- No browser-side script compilation, assembly loading, or content building (`docs/08-react-editor-boundary.md:67-68`, `:251`).
- No WebGL viewport in Alpha; the native MonoGame viewport remains a host service (`docs/08-react-editor-boundary.md:217`, `:253`).
- No arbitrary third-party backend code execution in Alpha.
- No plugin store, license enforcement, or monetization layer.
- No drag-and-drop visual tool builder in the first version.
- No GISM, 3D, networking, Lua, Vulkan/other backends, or separate localization system.

## Anti-goals

- A framework that only works if the author knows WinForms internals or private editor fields.
- Built-in tools that call private backend paths unavailable to custom tools.
- A command surface with one bespoke command per built-in tool instead of reusable core/composed commands.
- A “plugin ABI” that is discovered only after third-party tools already depend on accidental behavior.

## Constraints

- The new editor host is a .NET console application hosting a Photino webview for React and a native MonoGame viewport (`docs/08-react-editor-boundary.md:3`, `:20-47`).
- The backend owns project context, active scene, selection, dirty state, play state, script/content jobs, simulation, and type discovery (`docs/08-react-editor-boundary.md:57-69`).
- Commands must be transactional: emit the specific change event plus `DirtyStateChanged`, or `CommandFailed` with a readable error (`docs/08-react-editor-boundary.md:202`).
- Long-running operations are commands with job/status events, not blocking calls (`docs/08-react-editor-boundary.md:81`).
- The tier-3 contributed handler ABI is still a design; the typed editor command/event bridge and built-in tool API now exist (`docs/08-react-editor-boundary.md:49`, `:170`).
- Engine code must not gain editor coupling; the engine knows nothing about the editor (`AGENTS.md:9`, `Engine/Engine_Manifest.txt:4`).

## Approaches considered

### A. Manifest-driven declarative tool bundles — chosen

Each tool is a folder with a manifest, optional declarative views, and an optional React entry. The host scans known folders, validates manifests, and registers dock panels/menu entries. Tools use the public command/event surface.

**Why chosen:** lowest authoring floor, built-ins can be examples, easy to copy/share, and testable without a plugin loader.

**Tradeoff:** a tool can only use commands the host exposes. New backend capabilities require either a core command addition or the later tier-3 handler API.

### B. Remote/module-federation bundles — rejected for now

Shared tools are published as independently versioned JS bundles and loaded dynamically.

**Why rejected:** better distribution story, but it adds build/version/supply-chain machinery that a local Photino host does not need yet. It does not make tools easier to author.

### C. Full plugin packages with .NET backend handlers — reserved, not implemented now

A tool could ship a React surface plus a .NET command handler assembly, allowing new commands and data providers.

**Why deferred:** it brings plugin ABI, permissions, sandboxing, trust, and version compatibility into the current target. Tier-3 handlers are a Beta target; packaged distribution is a Full Release target in [12-future-roadmap.md](../../12-future-roadmap.md).

**Decision:** shape the manifest and command metadata now so tier 3 can be added later without rewriting tools. The Alpha host recognizes tier-3 declarations but does not load or execute handler assemblies.

## Design

### Tool package layout

```text
Tools/ItemCounter/
  tool.json        # identity, apiVersion, dock area, permissions, command needs
  views.json       # optional declarative views
  index.tsx        # optional React surface for advanced customization
  icon.svg
  README.md
```

Built-ins live in `Engine.Frontend/tools/builtins/` (copied to `Tools/builtins` in the host output by `Engine.Frontend/Engine.Frontend.csproj:23`). Project-local/custom tools live in `<Project>/Tools/`. Both use this identical layout.

### Manifest

`tool.json` is JSON with JSON Schema validation and editor autocomplete. JSON is a builder call: Vite/TypeScript tooling gives better schema feedback than the project's YAML serializers, while remaining readable and copyable. YAML project files are unaffected.

Required fields:

```json
{
  "id": "myproject.item-counter",
  "title": "Item Counter",
  "apiVersion": 1,
  "surface": "declarative",
  "dock": "right",
  "permissions": ["database:read"],
  "commands": ["database.rows.query", "database.row.add"],
  "events": ["DatabaseRowsChanged"]
}
```

Optional fields include `icon`, `menu`, `defaultVisible`, and `contributes.commands` for the reserved tier-3 command handler contract.

`apiVersion` versions the tool manifest. Command handlers have a separate `commandApiVersion` so the command ABI can evolve independently.

### Declarative views

`views.json` describes common UI using the command metadata catalog:

```json
{
  "views": [
    {
      "kind": "list",
      "source": "database.rows",
      "database": "Items",
      "refreshOn": ["DatabaseRowsChanged"]
    },
    {
      "kind": "button",
      "label": "Add Item",
      "command": "database.row.add"
    }
  ]
}
```

The host renders supported view kinds. The first version supports buttons, lists, forms, key/value grids, and status text. Anything outside those kinds uses a React surface.

A declarative tool never receives raw engine objects. Data sources resolve to DTOs and stable tokens as required by `docs/08-react-editor-boundary.md:65-75`.

### React escape hatch

An advanced tool sets `"surface": "react"` and provides `index.tsx`. It can use the same command/event client as declarative tools and may implement custom interactions that the declarative renderer does not cover.

When `surface` is `declarative`, `views.json` is authoritative. When it is `react`, `index.tsx` is authoritative and `views.json`, if present, is documentation only.

### Discovery and override

Load order is deterministic:

1. Built-in tools from `Engine.Frontend/tools/builtins/`.
2. Project-local tools from `<Project>/Tools/`.
3. Project-local tools with the same id override built-ins.
4. A project manifest may explicitly disable built-in tool ids.
5. Duplicate ids without an explicit override are load errors with a readable `CommandFailed`/log entry.

Reloading tools does not require recompiling the engine. Manifest/view changes are reloadable; a `.tsx` change uses the existing frontend build/hot path once that exists.

### Create Tool wizard

The wizard is a guided form, not a drag-and-drop canvas. It asks for:

- name/title/id,
- dock area,
- data source,
- actions,
- permissions,
- declarative or React surface.

It generates the folder, `tool.json`, `views.json` or `index.tsx`, `icon.svg`, and `README.md`.

The wizard calls `command.describe` to list available commands and their input schemas, so a non-specialist can pick actions without knowing command names or DTO shapes. It validates required permissions and `apiVersion` before writing files.

### Command tiers

Commands are the product surface of the tool framework.

1. **Core commands** — host-implemented, versioned, documented.  
   Examples: `project.*`, `scene.*`, `entity.*`, `property.set`, `database.rows.query`, `database.row.add`, `map.tile.paint`, `selection.set`, `files.*`, `scripts.*`, `simulation.*`, `command.describe`, `tools.list`, `tools.open`, `tools.reload`.

2. **Composed commands** — project-local recipes built from core commands. No backend code.  
   Example:

   ```json
   {
     "id": "myproject.duplicate-selected-item",
     "compose": [
       { "command": "database.row.add", "args": { "from": "${selection.id}" } },
       { "command": "selection.set", "args": { "id": "${last.createdId}" } }
     ]
   }
   ```

   Interpolation tokens are part of the proposed contract, not implemented behavior.

3. **Authored backend commands** — reserved tier-3 ABI. A tool may declare a handler id, `commandApiVersion`, input schema, emitted events, permissions, and undo semantics. The Alpha host records the declaration, lists it in `command.describe` with `available: false` and `unavailableReason: "Tier3HandlerUnavailable"`, and dispatches `CommandNotFound` if invoked (`Editor.Backend/Commands/CommandDispatcher.cs:46-50`, `:152-178`). No handler assembly is loaded or executed.

Every command needs metadata: id, title, input schema, output shape, permissions, emitted events, undo/dirty behavior, and long-running job status when applicable. Successful commands emit the specific change event plus `DirtyStateChanged`; failures emit `CommandFailed`, matching `docs/08-react-editor-boundary.md:164`.

### Tier-3 ABI reservation

The manifest may contain:

```json
{
  "contributes": {
    "commands": [
      {
        "id": "myproject.count-items",
        "commandApiVersion": 1,
        "handler": "./commands/count-items.dll",
        "input": { "type": "object" },
        "emits": ["ProjectToolDataChanged"],
        "permissions": ["database:read"]
      }
    ]
  }
}
```

Alpha behavior:

- validate field shapes and versions,
- list the command as unavailable in `command.describe`,
- log a clear reason when invoked,
- never load the DLL or execute third-party backend code.

This reserves the ABI shape without claiming plugin support. Permissions are diagnostic metadata in Alpha; enforcement and sandboxing belong to the tier-3 implementation.

### Built-ins as examples

The Alpha built-in tool suite should be implemented through this framework:

- database viewer/editor,
- tilemap editor,
- console/log viewer,
- hierarchy and inspector surfaces,
- assets browser as Alpha closeout, not WinForms parity.

The duplicate project folder browser was removed; Assets is the single file/browser surface.

Basic animation tools are Alpha AX1 targets; particles and richer/advanced authoring remain later Beta.

Each built-in README should state the commands and events it uses and how to copy/fork it. If a built-in needs a private backend path, that is a gap in the command catalog, not an exception in the loader.

The native MonoGame viewport is a host service, not a React tool. Tools inspect and control it through commands/events; they do not own the frame loop or renderer.

## Rollout

| Target / stage | Work |
|---|---|
| Alpha host foundation | Command metadata catalog, `command.describe`, tool registry/discovery, override rules, declarative view renderer, Create Tool wizard, tier-3 ABI reservation. |
| Alpha editor tools | Port built-in tools onto the framework; add missing core/composed commands; use built-ins as examples in docs. |
| Beta | Implement tier-3 .NET command handlers with permissions/trust rules and compatibility checks; add the particle system/authoring and advanced animation authoring beyond the Alpha AX1 basics. |
| Full Release | Packaged tool distribution / extension manager. |

Alpha work is tracked in [14-alpha-todo.md](../../14-alpha-todo.md). Target rationale remains in [12-future-roadmap.md](../../12-future-roadmap.md).

## Acceptance evidence

The design is proven when:

- a tool created by the wizard loads from a project `Tools/` folder without engine recompilation;
- that tool can be copied into another project and still works;
- a project-local tool can override a built-in tool by id;
- a built-in tool uses only documented public commands/events;
- command metadata drives generated forms/buttons with no hand-written command wiring;
- manifest, view, and command API versions are validated with readable errors;
- a tier-3 manifest is recognized, listed as unavailable, and never loads a handler assembly in Alpha;
- built-in tools ship README files showing how to copy and modify them.

## Builder calls made

These are decisions made in this design, not user-approved details beyond the approved approach:

- JSON manifests with JSON Schema instead of YAML.
- Guided wizard instead of drag-and-drop builder for the first version.
- Project-local tools override built-ins by id; explicit disable list is allowed.
- Tier 3 is shaped now but not implemented in Alpha.
- Permissions are metadata now, enforced only when backend handlers land.
- No marketplace, license enforcement, or central registry.

## See also

- [08-react-editor-boundary.md](../../08-react-editor-boundary.md) — proposed host boundary, DTOs, commands, events, and non-goals
- [12-future-roadmap.md](../../12-future-roadmap.md) — target features, exit criteria, and tool/extension tiers
- [14-alpha-todo.md](../../14-alpha-todo.md) — active Alpha work queue
- [07-editor-internals.md](../../07-editor-internals.md) — what the frozen WinForms tools do today
