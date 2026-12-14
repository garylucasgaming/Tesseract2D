// Pure helpers for the tilemap tool's tileset-binding section: the grouped
// dropdown options (project .sprsheet assets + texture asset keys) and a
// human-readable summary of the map's current binding (the picker DTO's
// texturePath / spr* fields). Plain functions so the tools/*.test.mjs node
// tests can cover them without a render harness.

// Returns the two option groups for the binding dropdown, in dropdown order:
// spritesheets first (sheet.path is the project-relative .sprsheet path the
// backend binds through map.tileset.set), then texture asset keys.
export function buildTilesetOptions(sheets, textureKeys) {
  const sheetItems = (Array.isArray(sheets) ? sheets : [])
    .filter((sheet) => Boolean(sheet) && typeof sheet.path === 'string' && sheet.path)
    .map((sheet) => ({
      value: sheet.path,
      label: `${typeof sheet.name === 'string' && sheet.name ? sheet.name : sheet.path}${sheet.error ? ' (unreadable)' : ''}`,
    }));

  const textureItems = (Array.isArray(textureKeys) ? textureKeys : [])
    .filter((key) => typeof key === 'string' && key)
    .map((key) => ({ value: key, label: key }));

  return [
    { group: 'Spritesheets', items: sheetItems },
    { group: 'Textures', items: textureItems },
  ];
}

// The dropdown value representing the map's current binding (picker DTO is
// the source of truth): the spritesheet path when sheet-bound (TileSetPath
// then holds the sheet's texture path), else the texture key, else the empty
// string that matches the dropdown's None option.
export function tilesetBindingValue(picker) {
  const sheetPath = typeof picker?.sprSheetPath === 'string' ? picker.sprSheetPath : '';
  if (sheetPath) {
    return sheetPath;
  }

  return typeof picker?.texturePath === 'string' ? picker.texturePath : '';
}