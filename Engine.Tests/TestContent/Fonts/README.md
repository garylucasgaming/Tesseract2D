# Fonts test fixture

Portable, current-format content for `Engine.Tests`. Copied from the author's
`D:\GameDevelopment\TestFolderEngine\TestProject\Fonts` project. That saved
project is now a maintained Alpha integration fixture; changes there should be
backed up and additive, and this portable copy should be refreshed when the
shared format changes.

## Checked-in files

- `Content/Assets/Scenes/Main.scene` — 7 entities, `$ref: Component` and
  `$ref: GameEvent` payloads, and the short-name `ListboxPopulater` script.
- `Content/Assets/Scenes/Main_TestMap.yaml` — 25×19 tile grid and a populated
  `TileIndexDataDictionary`.
- `Content/Assets/Databases/tiledb.database` — four populated
  `TileDataComponent` rows with stable `AssetID`s.
- `Content/Assets/Scripts/ListboxPopulater.cs` — compiled into the test assembly
  so short-name component resolution is exercised without a gameplay assembly.
- `Content/ProjectManifest.db` — sanitized version-1 manifest with rendering,
  editor preferences, content roots, `RegisteredScenes`, and `StartupScene`.

## Deliberately omitted

- `Content/Bin`, `.xnb`, textures, `.spritefont`, `.vs`, `obj`, and `bin`.
- `ProjectConfig.json` because it contains absolute developer paths.
- The original literal `{}` manifest; the version-1 fixture uses relative asset
  paths and a registered startup scene.

All asset references in this fixture are relative. No graphics device, editor
path, or saved project is required to read these files.
