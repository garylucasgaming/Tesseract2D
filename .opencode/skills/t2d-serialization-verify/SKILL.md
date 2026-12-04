---
name: Tesseract2D serialization verification
description: Use when changing YAML serialization, DTOs, scenes, databases, or project manifests
---

# Tesseract2D serialization verification

Open `docs/03-projects-and-serialization.md` (or `docs/04-databases.md` for database rows) only when needed for schema context. Use the DTOs in `Engine/Serialization/`—never `HierarchyTest.scene`—as format authority.

## Format rules

- YamlDotNet uses `NullNamingConvention` (member names serialize verbatim).
- Only public instance fields and read-write properties serialize; components require public parameterless constructors.
- `[Ignore]` is detected by attribute *name string*; `[Browsable(false)]` and `[DatabaseIgnore]` affect editor UI only.
- Object references serialize as `$ref` dictionaries; expose stable IDs plus display labels rather than raw engine objects across boundaries.
- New manifest code must still load a literal `{}` manifest with defaults.

## Verification

1. Build the affected project individually.
2. For schema or serializer changes, back up `D:\GameDevelopment\TestFolderEngine\TestProject\` (`AnotherUITest`, `Fonts`, `UITest`) and test load/round-trip YAML diff on a **scratch copy**, confirming `{}` manifests and database `AssetID`/`DisplayName` references still resolve.
