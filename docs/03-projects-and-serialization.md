# 03 — Projects, Scenes, and Serialization

**Status:** `Working` (canonical project tree, version-1 JSON manifest, `TypeResolver`, prefabs, `.sprsheet` runtime/editor) · `Partial` (YAML serializers, tile-data round-trip, content copy rules).

## 1. Project Tree & Manifest

`ProjectDirectoryFactory.CreateNewProject` (`Engine/Serialization/ProjectDirectoryFactory.cs:22-110`) creates the project layout (note: `globalSystemsGo` at `:103-106` is never added to `Main.scene`); `SolutionGenerator.GenerateUserSolution` (`Engine/Serialization/SolutionGenerator.cs:23-190`) generates `<Project>.sln`, `Source/<Name>.Gameplay`, and `Source/<Name>.Desktop`:

```text
<ProjectName>/
  Content/
    Assets/{Scripts,Textures,Fonts,Audio,Scenes,Prefabs,Databases,Spritesheets}/
    ProjectManifest.db          # JSON manifest (NOT SQLite)
  ProjectSettings/ProjectConfig.json
  Source/<ProjectName>.{Gameplay,Desktop}/
  Temp/
```

- **Manifest (`ProjectManifest.cs:16-118`, `ProjectManifestSerializer.cs:13-67`):** Version-1 JSON (`Version`, `EngineVersion`, `ProjectName`, `LastUsedScene`, `TargetPlatforms`, `AssetRegistry`, `Rendering` [`TargetWidth`/`TargetHeight` default `1280x720`], `Editor`, `RegisteredScenes`, `StartupScene`, `Content`). `ProjectLayout` (`Engine/Runtime/ProjectLayout.cs:31-50, 176-233`) rejects absolute or root-escaping content/scene paths in the manifest.
- **Recent projects:** Stored in `%AppData%\Tesseract2D\recent_projects.json` (`Engine/Serialization/ProjectManager.cs:21-70`).
- **Dead path helper:** `AssetPathProvider` (`Engine/Utilities/AssetPathProvider.cs:20-56`) hardcodes `SavedGameProjectData` and has no callers—use `IEngineContext`/`ProjectLayout`.

## 2. YAML Serializers, Versioning & Type Resolution

All YAML serializers (`SceneSerializer`, `TileMapSerializer`, `DatabaseSerializer`, `PrefabSerializer`, `SpritesheetSerializer`) use YamlDotNet `NullNamingConvention` + `IgnoreUnmatchedProperties()` (`TileMapSerializer` also calls `IgnoreFields()` on write).
- **Versioning (`SerializationVersion.cs:12-22`):** DTOs default to `Version = 1` (missing `Version` reads as `1`). Future versions throw `SerializationVersionException`; stale versions warn; no migration hook exists.
- **Strict vs. Default Load:** `LoadScene(..., strict: true)`, `LoadMap(..., strict: true)`, and `LoadDatabase(..., strict: true)` throw on malformed GUIDs, unknown types, missing maps, or unresolved tile rows; default loads warn and recover (`SceneSerializer.cs:143-279`, `TileMapSerializer.cs:106-212`, `DatabaseSerializer.cs:87-162`).
- **Type Resolution (`Engine/Utilities/TypeResolver.cs:14-237`):** Cached by `(typeName, requiredBaseType)` with `IsAssignableFrom`. Checks preferred gameplay assembly first (simple-name match so hot-reloaded versions win), then exact assembly identity across loaded assemblies, then short name (rejecting ambiguous matches). Cleared on gameplay assembly load/reload/unload (`Editor/Utilities/ScriptAssenblyManager.cs:44-72`).
- **Scene Load/Save (`SceneSerializer.cs:86-337`):** Writes `<Scene>.scene` + `<SceneName>_<MapName>.yaml` (clamping `ActiveMapIndex`, excluding 7 built-in systems from `Systems`). Load runs 4 passes after maps/managers/systems: (1) instantiate `GameObject`s & primitives, (2) rebuild `ParentId` hierarchy, (3) `scene.AddGameObject`, (4) resolve `$ref`s by DTO/entity index pair → `GameScene.FinalizeInitialization()`.

| DTO | Anchor | Key Fields |
|---|---|---|
| `SceneDataDto` | `SceneSerializer.cs:18-38` | `Version`, `SceneName`, `Id`, `TileMapFiles`, `ActiveMapIndex`, `Managers`, `Systems`, `Entities` |
| `EntityDataDto` | `SceneSerializer.cs:41-61` | `Version`, `Name`, `Id`, `ParentId`, `Tags`, `Components` (keyed by short type name) |
| `MapDataDto` | `TileMapSerializer.cs:13-43` | `Version`, `MapName`, `Width`, `Height`, `TileSize`, `LayerOrder`, `TilesetPath`, `IsEnabled`, `TileDatabaseName`, `GridFlattened`, `TileProperties`, `TileIndexDataDictionary` |
| `DatabaseDataDTO` | `DatabaseSerializer.cs:14-32` | `Version`, `ID`, `DataType`, `Name`, `DataEntries` |

## 3. Component Serialization & `$ref` Payloads

`ComponentSerializer` (`Engine/Serialization/ComponentSerializer.cs:15-350`) exports public instance fields and read/write properties (skipping `gameObject`/`Parent` and attributes named `"IgnoreAttribute"`).
- **Supported values:** Primitives, enums (as names), `Vector2`/`Vector3`/`Vector4` (`{X, Y, ...}`), `List<int>`, itemized lists, and three `$ref` shapes (`ComponentSerializer.cs:91-123`):
  - `GameObject`: `{ $ref: GameObject, Id: <guid> }`
  - `GameComponent`: `{ $ref: Component, GameObjectId: <guid>, ComponentType: <shortName> }` (matched case-insensitively on load)
  - `GameEvent`: `{ $ref: GameEvent, TargetGameObjectId: <guid>, TargetComponentTypeName: <name>, MethodName: <method> }`
- **Unsupported values** return `null` on export and are silently omitted (`:138`).
- **Replacement rule (`GameObjectSerializer.cs:72-97`):** When deserializing a component type already present on the entity (e.g., auto-added by `AnimationComponent.OnEnabled`), `ImportGameObject` swaps it and **must** set `isEnabled = true`.

## 4. Prefabs & Spritesheets

- **Prefabs (`PrefabSerializer.cs:15-69`, `PrefabRuntime.cs:27-184`, `PrefabInstanceComponent.cs:11-39`):** Versioned `.prefab` YAML under `Content/Assets/Prefabs` storing `Version`, `PrefabId`, `Name`, `RootId`, and `Entities`. `ExportPrefab` serializes subtree, clears root `ParentId`, attaches `PrefabInstanceComponent` (`PrefabId`, project-relative `SourcePath`), and preserves `PrefabId` on re-export. `InstantiatePrefab` remaps all GUIDs/parents, strips old markers, resolves internal `$ref`s, and sets `IsRuntimeCreated` (`false` in editor `prefab.instantiate` so it saves with scene; `true` for runtime spawners so Stop destroys it). Nesting/overrides are out of scope in Alpha. Backend commands: `prefab.list`, `prefab.create`, `prefab.instantiate` (`Editor.Backend/Scenes/PrefabCommands.cs:32-165`).
- **Spritesheets (`SpritesheetSerializer.cs:15-101`, `Spritesheet.cs:40-166`, `SpriteComponent.cs:73-157`):** Versioned `.sprsheet` YAML under `Content/Assets/Spritesheets` (`Version`, `Name`, `TexturePath`, `CellWidth`, `CellHeight`, `Spacing`, `Margin`, `Slices`). Runtime `Spritesheet.TryLoad` resolves from `SpritesheetsPath` (pass live `IEngineContext` so hosts find source files). On `SpriteComponent`, `SpriteSheetPath` + `SliceIndex >= 0` override texture and `SourceRectangle`; `[Ignore]` `OverrideTexture`/`OverrideSourceRectangle` carry runtime animation frames. Backend commands: `spritesheet.{list,get,previewTexture,textures,save}` (`Editor.Backend/Spritesheets/SpritesheetCommands.cs:27-86`, PNG-only preview in Alpha).

## 5. Map, Database & Content Gotchas

- `TileMapSerializer` round-trips `TileIndexDataDictionary` (stamped with `AssetID`) and rebuilds the derived tile grid on load (`TileMapSerializer.cs:57-86, 145-200`).
- `DynamicBuilder` (`Engine.Content/Builder/DynamicBuilder.cs:29-55`) copies `*.yml`, `*.cs`, `*.scene`, `*.prefab`, `*.data`, and compiles `*.spritefont`, but **omits `*.database`**. `Engine.Content/BuildContent.targets` is dead.
- **Format references:** Never use `SavedGameProjectData/Content/Scenes/HierarchyTest.scene` (stale JSON) or `Editor/bin/.../TileDatabase.yaml`. Use `Engine.Tests/TestContent/Fonts/Content/Assets/Scenes/Main.scene` and `.../Databases/tiledb.database`.

## See also

[02-ecs.md](02-ecs.md) · [04-databases.md](04-databases.md) · [05-runtime.md](05-runtime.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md)