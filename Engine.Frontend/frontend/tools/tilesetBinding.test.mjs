import test from 'node:test';
import assert from 'node:assert/strict';
import { buildTilesetOptions, tilesetBindingValue } from '../src/tilesetBinding.js';

test('buildTilesetOptions groups sheets then textures and drops malformed entries', () => {
  const options = buildTilesetOptions(
    [
      { name: 'Dungeon', path: 'Assets/Spritesheets/Dungeon.sprsheet' },
      { name: '', path: 'Unnamed.sprsheet' },
      { name: 'Broken', path: 'Broken.sprsheet', error: 'bad yaml' },
      null,
      { name: 'NoPath' },
    ],
    ['Textures/tiles_a', 'Textures/kenney/Tilemap/pack', '', 42, null],
  );

  assert.deepEqual(options, [
    {
      group: 'Spritesheets',
      items: [
        { value: 'Assets/Spritesheets/Dungeon.sprsheet', label: 'Dungeon' },
        { value: 'Unnamed.sprsheet', label: 'Unnamed.sprsheet' },
        { value: 'Broken.sprsheet', label: 'Broken (unreadable)' },
      ],
    },
    {
      group: 'Textures',
      items: [
        { value: 'Textures/tiles_a', label: 'Textures/tiles_a' },
        { value: 'Textures/kenney/Tilemap/pack', label: 'Textures/kenney/Tilemap/pack' },
      ],
    },
  ]);
});

test('buildTilesetOptions tolerates missing or failed command payloads', () => {
  assert.deepEqual(buildTilesetOptions(null, undefined), [
    { group: 'Spritesheets', items: [] },
    { group: 'Textures', items: [] },
  ]);
});

test('tilesetBindingValue prefers the spritesheet path when sheet-bound', () => {
  // Sheet-bound maps carry the sheet's texture path on TileSetPath; the
  // dropdown must show the sheet key so it matches a Spritesheets option.
  assert.equal(
    tilesetBindingValue({
      texturePath: 'Textures/dungeon_atlas',
      sprSheetPath: 'Assets/Spritesheets/Dungeon.sprsheet',
      sprCellWidth: 16,
      sprCellHeight: 16,
    }),
    'Assets/Spritesheets/Dungeon.sprsheet',
  );
});

test('tilesetBindingValue falls back to the texture key, then to the None value', () => {
  assert.equal(tilesetBindingValue({ texturePath: 'Textures/tiles_a' }), 'Textures/tiles_a');
  assert.equal(tilesetBindingValue({ texturePath: '' }), '');
  assert.equal(tilesetBindingValue(null), '');
});
