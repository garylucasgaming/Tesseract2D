# Archive — Editor Internals (WinForms)

**Status:** archived and historical (2026-12-11). The WinForms editor it describes was removed in BF32 (Phase 11); the Photino/React host (Engine.Frontend + Editor.Backend, [08-react-editor-boundary.md](../08-react-editor-boundary.md)) is now the sole editor. Kept as the behavioral reference for the original editor's engine touchpoints; do not treat its commands or paths as current.

## Original — 07 — Editor Internals (WinForms)
**Status:** `Partial` — **WinForms is frozen.** It is the behavioral reference for the React/Photino replacement ([08-react-editor-boundary.md](../08-react-editor-boundary.md)), not an active feature target.

## Architecture & Boot

- **Project:** `Editor/Engine.Editor.csproj` (`net8.0-windows`, `UseWindowsForms`, `MonoGame.Forms.DX 3.2.1`).
- **Boot:** `Program.cs` runs `Tesseract2DLauncher` (`Editor/Program.cs:10-19`). New projects call `ProjectDirectoryFactory.CreateNewProject` + `SolutionGenerator.GenerateUserSolution` (`Editor/Tesseract2DLauncher.cs:44-59`). `OpenAndLaunchEditor` mounts `Content/ProjectManifest.db` via `EditorContextManager.OpenProjectContext` (bridging to `EngineContext.Current`), opens `Form1`, and triggers `InitializeAndLoadGameplayAssemblyAsync` + background `DynamicBuilder` content build (`Editor/Tesseract2DLauncher.cs:87-134`, `Editor/Form1.cs:327-420`, `:981-1024`).
- **Live Mutation Model:** UI panels mutate the live `GameScene` in `EditorContextManager.ActiveLoadedScene`; `SceneSerializer` and `DatabaseManager` are the disk boundaries.

## Subsystem Map

| Subsystem | Behavior & Anchors | Status |
|---|---|---|
| Viewport & Gizmos | `MGWindowControl : MonoGameControl` (`Editor/MGWindowControl.cs:19`) owns `SessionGlobals` + `GameHost` + `EditorFrameRenderer` (`:50-129`, `:269-289`). `EditorInputService` maps keys `1`–`4` (`Translate`, `Scale`, `Size`, `TilePaint`), right-drag/WASD/wheel/`F` camera, and writes directly to transforms/colliders/map tiles (`Editor/MGWindow/Services/EditorInputService.cs:150-642`). `EditorRenderService` draws grid, pivots, colliders, and handles (`EditorRenderService.cs:20-164`). | Partial |
| Simulation | Play compiles/reloads scripts, saves `.scene`, runs 60 Hz physics accumulator; Stop resets state, cleans runtime entities, and reloads `.scene` from disk (`Editor/Form1.cs:2201-2283`, `Editor/MGWindowControl.cs:80-118`, `:171-216`). | Experimental |
| Scene Hierarchy | `SceneHierarchyTreeView` rebuilds from `activeScene.Entities.GetSerializableEntities()` (`Editor/Form1.SceneHierarchy.cs:63-123`). Supports reflection clone duplicate (`:139-242`), reparent with descendant guard (`:361-409`). Prefab menu items (`:37-47`) have no handlers. | Partial |
| Inspector & Metadata | `ComponentCardFactory` builds collapsible `Panel` + `PropertyGrid` cards (`Editor/ComponentCardFactory.cs:53-199`) and reflects into private `PropertyGrid` fields (`gridView`, `edit`, `dropDownHolder`, `MoveSplitterTo`, `:201-338`). `FilteredPropertyWrapper` + `Editor/PropertyWrappers/*` handle reference dropdowns, cascade clears (`DatabaseReference` → `DataReference`; `GameEvent` target → component → method), and inline `IList`/array resizing (`Editor/FilteredPropertyWrapper.cs:23-187`). | Partial / Experimental |
| Tabs & Databases | Maps (`DataGridView` over `scene.SceneMaps`), Managers/Systems (reflection add menus; blocks removing 7 core systems), Tileset (`PictureBox` + per-tile data bindings) (`Editor/Form1.cs:1032-2106`). `DatabaseViewer` edits `{DatabasePath}/{Name}.database` via `DatabaseManager` (`Editor/DatabaseViewer.cs:84-366`). Pyxel JSON import (`:2287-2331`) is a layer-0 stub. | Partial |
| Project Explorer & Scripts | Disk-backed `TreeView` (`Editor/Form1.ProjectExplorer.cs:18-965`). `FileSystemWatcher` on `Content/Assets` (`*.cs`, 1s throttle) triggers `ScriptCompiler` + `ScriptAssemblyManager` collectible `AssemblyLoadContext` reload (`Editor/Form1.cs:173-249`, `Editor/Utilities/ScriptAssenblyManager.cs:23-80`). | Partial / Experimental |
| Theming | `SynthwaveTheme` exists but is commented out in launcher (`Editor/Tesseract2DLauncher.cs:24`). | Unused/WIP |

## Key Gotchas & Boundary Facts

- **Dirty tracking is inconsistent:** Set by `PropertyGrid` edits, tile paint, map/manager/system/tile edits, and component removal; **missed** by component add, hierarchy create/duplicate/rename/destroy/reparent, and gizmo drags. `SaveScene()` sets `_needsToBeSaved = false` directly, bypassing the setter's title refresh (`Editor/Form1.cs:78-92`, `:642`, `:2108-2170`, `Form1.SceneHierarchy.cs:139-345`).
- **Two inspector build paths:** `RebuildInspectorPanel` (`Editor/Form1.cs:832-925`) and hierarchy `AfterSelect` (`Editor/Form1.SceneHierarchy.cs:549-586`) duplicate card-building logic.
- **Metadata is load-bearing:** Replacing `PropertyGrid` requires preserving `FilteredPropertyWrapper`/`PropertyWrappers` semantics (filtering, reference resolution, cascade resets, collection resizing).
- **Misspelled filename:** Keep `ScriptAssenblyManager.cs` when referencing.

## See also

[00-status-and-scope.md](../00-status-and-scope.md) · [01-architecture.md](../01-architecture.md) · [04-databases.md](../04-databases.md) · [05-runtime.md](../05-runtime.md) · [06-authoring-guide.md](../06-authoring-guide.md) · [08-react-editor-boundary.md](../08-react-editor-boundary.md) · [09-build-and-content.md](../09-build-and-content.md) · [10-known-issues.md](../10-known-issues.md)