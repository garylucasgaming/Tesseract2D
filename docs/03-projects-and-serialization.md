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
- **Three version axes (BF39) — not the same thing:** (1) `SerializationVersion.Current` (`Engine/Serialization/SerializationVersion.cs:14`) is the integer ceiling for YAML DTO file `Version` fields — `Validate` (`SerializationVersion.cs:16-28`) throws on files above it and warns on older ones, so it governs file-format loadability only. (2) `ProjectManifest.EngineVersion` (`Engine/Serialization/ProjectManifest.cs:63`) is a free-form informational string (default `"1.0.0"`, re-normalized when blank at `:85`) recording the engine build associated with the project; `ProjectService.ResolveEngineVersion` (`Editor.Backend/Projects/ProjectService.cs:184-196`) actually prefers the assembly informational version and only falls back to it, so it is display data and never validated. (3) `GameSpace.EngineVersion` (`Engine/ECS/GameSpace.cs:13`) is a serialized string on the runtime game-space DTO (default `"2026.1"`, distinct from the manifest default); nothing compares it against the manifest or gates YAML loading on it.
- **Versioning (BF36 contract, `SerializationVersion.cs:6-28`):** Each serializer DTO pins its own per-file `FormatVersion` constant (e.g., `SceneSerializer.cs:71,74`, `TileMapSerializer.cs:72`, `DatabaseSerializer.cs:41`, `GameplayInputActionMapSerializer.cs:64-65`) and its `Version` property defaults to that constant — a file missing `Version` deserializes as that format's **oldest supported version**, never a future `Current`. Future versions throw `SerializationVersionException`; stale versions warn (`SerializationVersion.Validate`, `SerializationVersion.cs:16-28`); no migration hook exists.
- **Strict vs. Default Load:** `LoadScene(..., strict: true)`, `LoadMap(..., strict: true)`, and `LoadDatabase(..., strict: true)` throw on malformed GUIDs, unknown types, missing maps, or unresolved tile rows; default loads warn and recover (`SceneSerializer.cs:185-458`, `TileMapSerializer.cs:148-219`, `DatabaseSerializer.cs:86-137, 179-244`).
- **Type Resolution (`Engine/Utilities/TypeResolver.cs:14-237`):** Cached by `(typeName, requiredBaseType)` with `IsAssignableFrom`. Checks preferred gameplay assembly first (simple-name match so hot-reloaded versions win), then exact assembly identity across loaded assemblies, then short name (rejecting ambiguous matches). Cleared on gameplay assembly load/reload/unload (`Editor.Backend/Scripts/GameplayScriptService.cs:145-250`).
- **Scene Load/Save (`SceneSerializer.cs:86-458`):** Writes `<Scene>.scene` + `<SceneName>_<MapName>.yaml` (clamping `ActiveMapIndex`, excluding 11 built-in systems from `Systems` via the `SaveScene` skip list, `SceneSerializer.cs:80-93`, check at `:153`). Load runs 4 passes after maps/managers/systems: (1) instantiate `GameObject`s & primitives, (2) rebuild `ParentId` hierarchy, (3) `scene.AddGameObject`, (4) resolve `$ref`s by DTO/entity index pair → `GameScene.FinalizeInitialization()` (`SceneSerializer.cs:499`).

| DTO | Anchor | Key Fields |
|---|---|---|
| `SceneDataDto` | `SceneSerializer.cs:19-43` | `Version`, `SceneName`, `Id`, `TileMapFiles`, `ActiveMapIndex`, `VisibleMaps`, `Managers`, `Systems`, `Entities` |
| `EntityDataDto` | `SceneSerializer.cs:46-66` | `Version`, `Name`, `Id`, `ParentId`, `Tags`, `Components` (keyed by short type name) |
| `MapDataDto` | `TileMapSerializer.cs:14-67` | `Version`, `MapName`, `Width`, `Height`, `TileSize`, `LayerOrder`, `TilesetPath`, `IsEnabled`, `TileDatabaseName`, `TileRulesetPath`, `OriginX`/`OriginY`, `ScrollFactorX/Y`, `GridType`, `CollisionEnabled`, `GridFlattened`, `TileProperties`, `TileIndexDataDictionary` |
| `DatabaseDataDTO` | `DatabaseSerializer.cs:14-36` | `Version`, `ID`, `DataType`, `Name`, `Tags`, `DataEntries` |

## 3. Component Serialization & `$ref` Payloads

`ComponentSerializer` (`Engine/Serialization/ComponentSerializer.cs:17-731`) exports public instance fields and read/write properties (skipping `gameObject`/`Parent` and `[Ignore]`).
- **Supported values:** Primitives, enums (as names), `Vector2`/`Vector3`/`Vector4` (`{X, Y, ...}`), `List<int>`, itemized lists, `List<ShaderParameterValue>`, and four `$ref` shapes. Canonical `$ref` values are `typeof(T).FullName` (`:21-26`); the load path matches case-insensitively and still accepts the legacy short names from older files (`IsRefType`, `:667-675`):
  - `GameObject`: `{ $ref: <GameObject.FullName>, Id: <guid> }` (`:134-141`)
  - `GameComponent`: `{ $ref: <GameComponent.FullName>, GameObjectId: <guid>, ComponentType: <shortName> }` (`:144-160`) — database rows carry no owning GameObject, so `DataComponent` refs add the fourth key `AssetId` (the row's `AssetID`) and resolve by it first (`:154-157`)
  - `GameEvent`: `{ $ref: <GameEvent.FullName>, TargetGameObjectId: <guid>, TargetComponentTypeName: <name>, MethodName: <method> }` (`:162-173`)
  - `Database`: `{ $ref: <Database.FullName>, Id: <database guid> }` (`:224`; resolves only against the database being loaded, `:880-940`)
- **`[Ignore]` matching (`:28-46`):** `typeof(IgnoreAttribute)` identity check first, with the `"IgnoreAttribute"` type-name string kept as a fallback for attribute types loaded in collectible ALCs.
- **Unsupported values** return `null` on export and skip the member with a `Log.Warning` naming the component type, member, and value type (`:70` fields, `:87` properties; BF10).
- **Replacement rule (`GameObjectSerializer.cs:72-97`):** When deserializing a component type already present on the entity (e.g., auto-added by `AnimationComponent.OnEnabled`), `ImportGameObject` swaps it and **must** set `isEnabled = true`.

## 4. Prefabs & Spritesheets

- **Prefabs (`PrefabSerializer.cs:15-69`, `PrefabRuntime.cs:27-184`, `PrefabInstanceComponent.cs:11-39`):** Versioned `.prefab` YAML under `Content/Assets/Prefabs` storing `Version`, `PrefabId`, `Name`, `RootId`, and `Entities`. `ExportPrefab` serializes subtree, clears root `ParentId`, attaches `PrefabInstanceComponent` (`PrefabId`, project-relative `SourcePath`), and preserves `PrefabId` on re-export. `InstantiatePrefab` remaps all GUIDs/parents, strips old markers, resolves internal `$ref`s, and sets `IsRuntimeCreated` (`false` in editor `prefab.instantiate` so it saves with scene; `true` for runtime spawners so Stop destroys it). Nesting/overrides are out of scope in Alpha. Backend commands: `prefab.list`, `prefab.create`, `prefab.instantiate` (`Editor.Backend/Scenes/PrefabCommands.cs:32-165`).
- **Spritesheets (`SpritesheetSerializer.cs:15-101`, `Spritesheet.cs:40-166`, `SpriteComponent.cs:73-157`):** Versioned `.sprsheet` YAML under `Content/Assets/Spritesheets` (`Version`, `Name`, `TexturePath`, `CellWidth`, `CellHeight`, `Spacing`, `Margin`, `Slices`). Runtime `Spritesheet.TryLoad` resolves from `SpritesheetsPath` (pass live `IEngineContext` so hosts find source files). On `SpriteComponent`, `SpriteSheetPath` + `SliceIndex >= 0` override texture and `SourceRectangle`; `[Ignore]` `OverrideTexture`/`OverrideSourceRectangle` carry runtime animation frames. Backend commands: `spritesheet.{list,get,previewTexture,textures,save}` (`Editor.Backend/Spritesheets/SpritesheetCommands.cs:27-86`, PNG-only preview in Alpha).

## 5. Map, Database & Content Gotchas

- `TileMapSerializer` round-trips `TileIndexDataDictionary` (stamped with `AssetID`) and rebuilds the derived tile grid on load (`TileMapSerializer.cs:57-86, 145-200`).
- `DynamicBuilder` (`Engine.Content/Builder/DynamicBuilder.cs:13`, BF20, landed) copies `*.yml`, `*.cs`, `*.scene`, `*.prefab`, `*.data`, **`*.database`** (`RawAssetExtensions.cs:28-42` is the central list; `:30` includes the extension), and compiles `*.spritefont`; it also emits generated `IncludeCopy` rules for generated assets (`DynamicBuilder.cs:62-69`). `Engine.Content/BuildContent.targets` is dead.
- **Format references:** Never use `SavedGameProjectData/Content/Scenes/HierarchyTest.scene` (stale JSON). Use `Engine.Tests/TestContent/Fonts/Content/Assets/Scenes/Main.scene` and `.../Databases/tiledb.database`.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [02-ecs.md](02-ecs.md) · [04-databases.md](04-databases.md) · [05-runtime.md](05-runtime.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md)