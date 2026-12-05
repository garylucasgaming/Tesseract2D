# 04 — Databases & DataComponents

**Status:** `Partial` — authoring, YAML persistence, and runtime loading work; generic component→database object references do **not** round-trip in scene YAML; version validation exists with no migration hook.

## 1. Purpose & Core Types

Databases are Tesseract2D's data tables (serving both localization swapping and data-driven object templates without a separate localization subsystem). Files live as `<Name>.database` YAML under `Content/Assets/Databases/`.

| Type | Anchor | Role |
|---|---|---|
| `Database` | `Engine/Collections/Database.cs:10-42` | Non-generic container: `Name`, `ID` (`Guid`), `DatabaseType` (short type name), `Dictionary<Guid, DataComponent> ComponentDatabase`. `GetComponent(Guid)` and case-sensitive `GetComponent(string displayName)`. |
| `DataComponent` | `Engine/ECS/Components/DataComponent.cs:12-53` | Abstract row base (`: GameComponent, ICloneable`): `DisplayName`, `[Browsable(false)] Guid AssetID`, `[DatabaseIgnore] DatabaseReference`, `[DatabaseIgnore] DataReference`, shallow `MemberwiseClone()`. |
| `DatabaseIgnoreAttribute` | `Engine/Collections/DatabaseIgnoreAttribute.cs:9-15` | Hides property from `DatabaseViewer` grid only (does **not** omit from YAML—use `[Ignore]` for serialization). |
| `DatabaseManager` | `Engine/Runtime/DatabaseManager.cs:12-71` | Per-scene database list (`LoadAllDatabasesFromFolder(folder, "*.database")`, `GetDatabaseByName`, `GetDatabaseByTypeName`), deduplicated by `Database.ID`. |
| `DatabaseSerializer` | `Engine/Serialization/DatabaseSerializer.cs:14-174` | YAML save/load via `DatabaseDataDTO` (`Version`, `ID`, `DataType`, `Name`, `DataEntries`). |

## 2. Runtime Loading & Authoring

- **Runtime (`GameScene.cs:74-83, 105-124`):** Uses injected `DatabaseManager` if supplied; otherwise creates one and loads `*.database` from `Context.DatabasePath` (`ProjectLayout` resolves `Content.DatabasesRoot` → `Content/Assets/Databases`).
- **Authoring:** Subclass `DataComponent` with a public parameterless constructor and public read/write properties (template `DataComponent.tmpl:36-38` falsely claims private backing fields serialize). Edit rows in WinForms `DatabaseViewer` (`Editor/DatabaseViewer.cs:84-366`) or React `Database` tool (`database.*` commands).

## 3. YAML Format & Serialization Rules

- **Save (`DatabaseSerializer.cs:45-85`):** Exports each row via `ComponentSerializer.ExportComponent`, writes `AssetID`, strips spaces from `DisplayName` for the YAML entry key (appending `_1`, `_2`, … on key collision), and writes `Version = 1`.
- **Load (`DatabaseSerializer.cs:87-174`):** Validates `Version`, resolves `DataType` via `TypeResolver.FindType(typeName, typeof(DataComponent))` (unresolved `DataType` drops the **entire database**), recovers malformed `ID`/`AssetID` with a generated `Guid` + warning by default (or throws when `strict: true`), and imports supported member types (`ComponentSerializer.ExportValue`—unsupported nested objects are silently omitted).

## 4. Reference Limitation & String Workaround

- **Broken object round-trip:** `ComponentSerializer` has no database `$ref` format (`ComponentSerializer.cs:72-139, 255-272`). `DatabaseReference` (`Database`) exports `null` and is omitted; `DataReference` (`DataComponent`) exports as a component `$ref` with an empty owner `GameObjectId` and fails to resolve on load.
- **Recommended pattern:** Store explicit `string` names or `Guid` `AssetID`s on components/maps and resolve via `scene.Database.GetDatabaseByName(...)?.GetComponent(...)` at runtime. `Map` uses this pattern via `TileDatabaseName` + `TileIndexDataDictionary` (`Engine/Gameplay/Map.cs:96-104, 183-189, 328-344`; `TileMapSerializer.cs:57-86, 140-180`).

## 5. Gotchas

- `DynamicBuilder` does **not** copy `*.database` files (`Engine.Content/Builder/DynamicBuilder.cs:43-55`).
- `Database.ID` (file identity) and `DataComponent.AssetID` (row identity) are distinct.
- `GetComponent(string)` is case-sensitive; `Clone()` is shallow; collision suffixes on YAML keys do not deduplicate `DisplayName`.
- Checked-in fixture: `Engine.Tests/TestContent/Fonts/Content/Assets/Databases/tiledb.database` (do not use `Editor/bin/.../TileDatabase.yaml`).

## See also

[02-ecs.md](02-ecs.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [06-authoring-guide.md](06-authoring-guide.md) · [10-known-issues.md](10-known-issues.md)