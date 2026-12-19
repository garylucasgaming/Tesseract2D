# 08 — React Editor Boundary

**Status:** `Working` (typed command/event bridge, 28 built-in tool manifests + React bodies, DTO services, editor-only icon/order/theme-preview settings, auto content build on project open, synchronous Windows DesktopGL `build.run` retained for the AI bridge **plus public async build jobs** `build.jobs.start/status/cancel`, EyeDropper with native GDI snapshot fallback (`eyedropper.capture`/`sampleAt`), tool-window geometry persisted for all built-ins + native `raise`, live scene viewport); `Partial` (scene/selection nav, play/pause/stop with staged `UsedInEditor` gate, metadata-only file preview, native tool windows — relative stacking order between tools not persisted, pixel acceptance). Alpha v1 was realized 2026-12-04; the archived gate queue is [archive/14-alpha-todo.md](archive/14-alpha-todo.md).

## 1. Architecture & Threading

- **Split:** Photino webview (`Engine.Frontend/frontend`) owns UI panels/forms; local .NET console host (`Engine.Frontend` + `Editor.Backend`) owns active scene, command catalog, DTOs, tool registry, and compilers/builders; an owned Win32/DesktopGL `Game` window renders the native viewport (`FrontendGame.cs:113-190`, `ViewportWindowCoordinator.cs:65-94`). `Engine.Frontend` has **no direct `Engine.Core` or `Engine.Content` reference** (`Engine.Frontend.csproj:17-19`).
- **Transport:** Photino message bridge (`BackendBridge.cs:36`, `bridge.js:65`) carrying typed command/event envelopes and viewport-slot geometry (`EditorShell.jsx:95-131`, `EditorShellController.cs:70-99`). Native log delivery quiet-gap dedupes (1s window, max 256 keys; `log.replay` unaffected, `BackendBridge.cs:14-22`, `:127-177`).
- **Threading & State:** Viewport runs on a background thread (`Engine.Frontend/Program.cs:115-172`) calling `GameHost.Update`/`TickUpdate`/`Render`; `CommandDispatcher.DispatchAsync` runs synchronously on the Photino thread (`CommandDispatcher.cs:61`). No locks are added (mirrors the former WinForms host; concurrent mutation tracked in A12). Native tool windows are created/closed on Photino's loop thread and are generation-scoped so stale closes cannot tear down reopened tools (`ToolSession.cs:89-121`, `NativeToolClosePublisher.cs:7-41`).
- **Editor-only state:** Theme preview, entity icons, and sibling order live in `UserSettingsDto` without mutating scene data; tool geometry merges into a freshly loaded settings DTO on write (`ToolSession.cs:273-290`).

## 2. Backend Ownership & DTO Rules

| Responsibility | Owner / Anchor | Boundary Rule |
|---|---|---|
| Project context & scene | `EditorSceneSession` (`Editor.Backend/Scenes/EditorSceneSession.cs:12-81`, `:115-162`, `:588-627`) | Fresh headless context/`GameHost` per activation; exposes live frame snapshot (`ContentRoot` = `<content>/Bin/Content`). |
| Selection & dirty state | `EditorSceneSession` (`:236-242`), `DirtyState` (`DirtyState.cs:18-31`), `TransactionScope` (`TransactionScope.cs:15-52`) | Single `selectedId` in flat ordered `SceneHierarchyDto`; explicit command transactions replace the former WinForms dirty flags. |
| Play state | `SimulationCommands.cs:19-44`, `EditorSceneSession.cs:488-572` | Play saves canonical scene; Stop reloads it; mutating commands blocked while playing (`CommandDispatcher.cs:56-62`). |
| Databases, maps, files, input | `Editor.Backend/{Databases,Maps,Files,Input}/` | Plain records/strings only; canonicalize paths (including reparse points) and hide links (`ProjectFileCommands.cs:28-35`, `:421-435`). |
| Scripts & content build | `GameplayScriptService.cs:109-292`, `EditorContentBuildService.cs:45-127`, `EditorBackendHost.cs:223-298` | Collectible `AssemblyLoadContext` + `TypeResolver`; content build auto-triggers on project open (coalesced per root, failure-isolated). |

**DTO Rules:** Never send `GameObject`, `GameComponent`, `Database`, or `PropertyGrid` instances. Flatten references (`GameObject` → `Guid`, component → owner id + type name, database row → `AssetID`, `GameEvent` → entity id + component type + method). Hierarchy DTO is flat (`SceneEntityDto`: `id, parentId, order, depth, name, isActive, componentTypeNames`).

## 3. Property Metadata (`PropertySchemaService`)

- `PropertySchemaService` (`Editor.Backend/Properties/PropertySchemaService.cs:32-199`, `:328-468`) reflects supported `ComponentSerializer` types into `PropertySchemaDto`/`PropertyValueDto`, hides `[Browsable(false)]`/`[Ignore]`/`[DatabaseIgnore]`, parses primitive/enum/`Vector2` text, and implements `GameEvent` target → component → method choices with cascade clearing.
- `component.add`/`remove` (`ComponentCommands.cs:11-97`) require public parameterless constructors, exclude `TransformComponent`, and return a refreshed hierarchy.
- **Open:** General reference choices outside `GameEvent`, collection element editing, and nested objects (`DatabaseReference`/`Database` omitted).

## 4. Command & Event Surface

**Catalog (`Engine.Frontend/Host/EditorBackendHost.cs:96-150`):**
- **Scene/Hierarchy/Entity:** `scene.list`, `scene.activate`, `scene.save`, `hierarchy.refresh`, `selection.set`, `entity.add`, `entity.delete`, `entity.reparent`, `entity.rename`, `entity.reorder`, `entity.icon.get`, `entity.icon.set`, `prefab.list`, `prefab.create`, `prefab.instantiate`
- **Component/Property:** `component.types.list`, `component.add`, `component.remove`, `property.describe`, `property.get`, `property.set`
- **Database:** `database.create`, `database.describe`, `database.list`, `database.row.add`, `database.row.set`, `database.row.remove`, `database.save`
- **Map/Tile:** `map.list`, `map.select`, `map.tile.select`, `map.tile.size`, `map.tile.type.set`, `map.tile.custom-value.set`, `map.paint.mode.set`, `map.tile.paint`, `map.tile.value.set`
- **Project/Settings/Files/Assets:** `project.create`, `project.open`, `project.recent`, `project.delete`, `project.openCode`, `project.manifest.get`, `project.manifest.save`, `project.rendering.get`, `project.rendering.set`, `settings.load`, `settings.save`, `theme.preview.set`, `theme.preview.clear`, `files.list`, `files.createFolder`, `files.createFile`, `files.createScript`, `files.delete`, `files.rename`, `files.open`, `files.reveal`, `files.import`, `files.preview`, `assets.keys`, `assets.navigate`, `assets.pendingNavigate`, `eyedropper.capture`, `eyedropper.sampleAt`
- **Simulation/Viewport/Transform:** `simulation.play`, `simulation.pause`, `simulation.stop`, `viewport.mode.set`, `transform.translate`, `transform.scale`, `transform.size`
- **Scripts/Lifecycle/Build:** `scripts.reloadTypes`, `lifecycle.list`, `lifecycle.addManager`, `lifecycle.removeManager`, `lifecycle.addSystem`, `lifecycle.removeSystem`, `build.targets.list`, `build.run`, `build.jobs.start`, `build.jobs.status`, `build.jobs.cancel`
- **Audio/Spritesheet/Input:** `audio.preview`, `audio.stopPreview`, `spritesheet.list`, `spritesheet.get`, `spritesheet.save`, `spritesheet.previewTexture`, `spritesheet.textures`, `spritesheet.keys`, `input.actions.list`, `input.action.set`, `input.actions.save`
- **Tools/Log/Introspection:** `tools.list`, `tools.create`, `tools.open`, `tools.close`, `tools.reload`, `log.replay`, `command.describe`
- `tools.create` (`ToolCreationService.cs`, permission `tools:manage`) writes a wizard-created manifest to `<projectRoot>/Tools/<id>/tool.json` (inline views, single-file bundle like the built-ins) plus a stub README, reloads `ToolRegistry`, and emits `ToolManifestsChanged`; project search dirs are set on `ProjectOpened`/`ProjectCreated` and reset to built-ins-only on `ProjectDeleted` (`EditorBackendHost.HandleProjectOpened`/`HandleProjectDeleted`).

**Events (`EditorEventTypes.cs:5-30`):** `ActiveSceneChanged`, `BuildJobCompleted`, `BuildJobUpdated`, `CommandFailed`, `DatabaseChanged`, `DirtyStateChanged`, `LogEntryReceived`, `MapPaintModeChanged`, `MapTileChanged`, `ProjectOpened`, `ProjectCreated`, `ProjectDeleted`, `ProjectFilesChanged`, `ProjectSettingsChanged`, `PropertyChanged`, `SceneHierarchyChanged`, `SceneLifecycleChanged`, `ScriptTypesReloaded`, `SelectionChanged`, `SettingsChanged`, `ThemePreviewChanged`, `SimulationStateChanged`, `ToolOpened`, `ToolClosed`, `ToolManifestsChanged`, `ToolsReloaded`, `TransformChanged`, `ViewportModeChanged`.

Built-in tools (`Engine.Frontend/tools/builtins/`; list kept in the manifests themselves, 25 manifests as of 2026-12-12 incl. `tool-wizard`, `project-settings`): Hierarchy, Inspector, Database, Tilemap, Console, Input Actions, Assets, Preferences, Project Settings, Scripts, Managers & Systems, Build, SpriteEditor, and the later additions (curve-editor, timeline-editor, animation-tree, dialogue-editor, noise-editor, chiptune, juicefx, mixer, profiler, scene-graph, test-runner, tool-wizard). Tier-3 handler assemblies are blocked in Alpha (`CommandDispatcher.cs:128-182`).

## 5. Viewport & Known Limits

- **Viewport:** Native DesktopGL window (`FrontendViewportRenderer.cs:44-168`), `ViewportTools` bar (`viewport.mode.set`), draggable gizmos (`ViewportGizmoController.cs:135-172`), camera pan (`ViewportCameraController.cs:21-27`, no zoom), and 3-term tile-paint gate (`MapToolService.EffectivePaintMode`, `MapToolService.cs:41-54`).
- **Limits:** Async build jobs run one at a time (`build.jobs.*`, `BuildJobService.cs`) and the sync `build.run` path is retained for the AI bridge; `ViewportSimulationState.ShouldRunSystem` has no frontend ECS host; native tool-window geometry persists for all built-ins and the `window-control` action `raise` (`ToolWindowManager.Raise(id)`) brings a window forward, but relative stacking order between tool windows is not persisted and DOM `z-index` cannot cover the native viewport or native Photino tool windows (platform limit); EyeDropper's native fallback is a Windows screen-snapshot modal and still prefers the WebView path when available; local named pipe `t2d-editor-ai-bridge` accepts unauthenticated local JSON-lines (`T2D_DISABLE_AI_BRIDGE=1` opts out, `AiCommandHost.cs:57, 181`); frontend tests are SSR render-smoke + source contracts only.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [01-architecture.md](01-architecture.md) · [05-runtime.md](05-runtime.md) · [archive/07-editor-internals.md](archive/07-editor-internals.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)