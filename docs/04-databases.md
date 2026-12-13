# 04 — Databases & DataComponents

**Status:** `Working` — authoring, YAML persistence, runtime loading, and reference round-trips (BF9, 2026-12-10; cross-database re-wiring via BF40, 2026-12) all work; version validation exists with no migration hook. No remaining gaps.

## 1. Purpose & Core Types

Databases are Tesseract2D's data tables (serving both localization swapping and data-driven object templates without a separate localization subsystem). Files live as `<Name>.database` YAML under `Content/Assets/Databases/`.

| Type | Anchor | Role |
|---|---|---|
| `Database` | `Engine/Collections/Database.cs:11-93` | Non-generic container: `Name`, `ID` (`Guid`), `DatabaseType` (short type name), `Dictionary<Guid, DataComponent> ComponentDatabase`, `Tags`. `GetComponent(Guid)` and `GetComponent(string)` (matched `OrdinalIgnoreCase` against `DisplayName`, `:54-64`). `Clone()` is a deep serializer round-trip (`:73-91`). |
| `DataComponent` | `Engine/ECS/Components/DataComponent.cs:13-70` | Abstract row base (`: GameComponent, ICloneable`): `DisplayName`, `[Browsable(false)] Guid AssetID`, `[DatabaseIgnore] DatabaseReference`, `[DatabaseIgnore] DataReference`; row-level `Clone()` is a deep serializer round-trip (BF14, `:52-70`), same trick `Database.Clone()` uses for all rows. |
| `DatabaseIgnoreAttribute` | `Engine/Collections/DatabaseIgnoreAttribute.cs:9-15` | Hides property from editors' database grids only (does **not** omit from YAML—use `[Ignore]` for serialization). |
| `DatabaseManager` | `Engine/Runtime/DatabaseManager.cs:13-71, 89` | Per-scene database list (`LoadAllDatabasesFromFolder(folder, "*.database")`, `GetDatabaseByName`, `GetDatabaseByTypeName`), deduplicated by `Database.ID`. |
| `DatabaseSerializer` | `Engine/Serialization/DatabaseSerializer.cs:14-333` | YAML save/load via `DatabaseDataDTO` (`Version`, `ID`, `DataType`, `Name`, `Tags`, `DataEntries`); placeholder databases for unresolved `DataType` (§3). |

## 2. Runtime Loading & Authoring

- **Runtime (`GameScene.cs:74, 88-93, 131`):** Uses injected `DatabaseManager` if supplied; otherwise creates one and loads `*.database` from `Context.DatabasePath` (`ProjectLayout` resolves `Content.DatabasesRoot` → `Content/Assets/Databases`).
- **Authoring:** Subclass `DataComponent` with a public parameterless constructor and public read/write properties (template `DataComponent.tmpl` states this correctly as of BF12, 2026-12-10 - the earlier "private backing fields serialize" claim was fixed). Edit rows in the React `Database` tool (`database.*` commands).

## 3. YAML Format & Serialization Rules

- **Save (`DatabaseSerializer.cs:54-77`, `BuildDto` `:168`):** Exports each row via `ComponentSerializer.ExportComponent`, injects `AssetID` explicitly into the row's property map, strips spaces from `DisplayName` for the YAML entry key (appending `_1`, `_2`, … on key collision), writes the `Tags` palette, and stamps `Version = FormatVersion` (currently `1`, `:42`).
- **Load (`DatabaseSerializer.cs:86-137, 179-244`):** Validates `Version`, resolves `DataType` via `TypeResolver.FindType(typeName, typeof(DataComponent))`. An unresolved `DataType` no longer drops the database: the loader returns a **placeholder** (`IsPlaceholder = true`, `Database.cs:31`) that keeps the raw rows in `PendingDataEntries` (`:258`) for a later `TryResolvePlaceholder` re-resolve once the row type is available (`:345-364`). Malformed `ID`/`AssetID` recover with a generated `Guid` + warning by default (or throw when `strict: true`). Rows import in pass 1, then `ImportRows` re-wires `DatabaseReference`/`DataReference` in a second pass once every row exists (`:275`, second-pass rewire `:316-319`); unsupported member types are skipped with a `Log.Warning` per member (BF10, `ComponentSerializer.cs:70,87`).

## 4. Reference Round-Trip

- **Same-file references round-trip since BF9 (2026-12-10):** `DatabaseReference` (`Database`) exports `{ $ref: <Database.FullName>, Id: <database guid> }` (`ComponentSerializer.cs:224`) and resolves against the database being loaded (`:880-940`); `DataReference` (`DataComponent`) exports a component `$ref` whose optional `AssetId` key carries the row's `AssetID` (`:245-253`) and resolves against the loaded row map (`:921`, deferred unresolved handling `:1069-1101`). `DatabaseSerializer.ImportRows` runs this resolve pass after every row exists (`DatabaseSerializer.cs:275`, second pass `:316-319`); contract test: `Engine.Tests/DatabaseReferenceRoundTripTests.cs`.
- **Cross-database re-wiring — resolved (BF40):** a `DatabaseReference` pointing at a *different* `.database` file now re-wires at load: `DatabaseManager` implements `IDatabaseRegistry` and runs a deferred rewire pass over pending references (`PendingReferenceRewires`) once all databases are loaded. For explicit cross-database lookup, resolve via `scene.Database.GetDatabaseByName(...)?.GetComponent(...)`; `Map` uses this pattern via `TileDatabaseName` + `TileIndexDataDictionary` (`Engine/Gameplay/Map.cs:133, 476, 665-680`; `TileMapSerializer.cs:57-86, 242-290`).

## 5. Gotchas

- `DynamicBuilder` now copies `*.database` files (BF20 landed; `RawAssetExtensions.cs:30` includes the extension).
- `Database.ID` (file identity) and `DataComponent.AssetID` (row identity) are distinct.
- `GetComponent(string)` matches `DisplayName` with `StringComparison.OrdinalIgnoreCase` (`Database.cs:54-64`). `DataComponent.Clone()` is a deep serializer round-trip (BF14, `DataComponent.cs:52-70`); `Database.Clone()` is a deep serializer round-trip (`Database.cs:73-91`). Collision suffixes on YAML keys do not deduplicate `DisplayName`.
- Checked-in fixture: `Engine.Tests/TestContent/Fonts/Content/Assets/Databases/tiledb.database` (do not use `Editor/bin/.../TileDatabase.yaml`).

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [02-ecs.md](02-ecs.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [06-authoring-guide.md](06-authoring-guide.md) · [10-known-issues.md](10-known-issues.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md)