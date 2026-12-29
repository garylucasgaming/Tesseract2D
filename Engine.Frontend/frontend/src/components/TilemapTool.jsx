import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import { buildTilesetOptions, tilesetBindingValue } from '../tilesetBinding.js';

const REFRESH_EVENTS = new Set(['MapTileChanged', 'MapPaintModeChanged']);
const SELF_SOURCES = new Set([
  'map.list',
  'map.select',
  'map.setActive',
  'map.create',
  'map.delete',
  'map.duplicate',
  'map.rename',
  'map.resize',
  'map.reorder',
  'map.setEnabled',
  'map.gridType.set',
  // R1 raycast sector commands: outputs are consumed via refresh() directly.
  'map.raycastGeometry.setEnabled',
  'map.sector.set',
  'map.tile.select',
  'map.tile.size',
  'map.paint.mode.set',
  'map.tool.set',
  'map.tool.brush',
  // Phase 3c row data write: its output is read directly, so its own
  // MapTileChanged event must not re-trigger a refresh.
  'map.tile.row-data.set',
  // Phase 4b ruleset lifecycle: outputs are read directly as well.
  'map.ruleset.create',
  'map.ruleset.set',
  'map.ruleset.family.add',
  'map.ruleset.family.update',
  'map.ruleset.family.remove',
  'map.ruleset.family.override.set',
  'map.ruleset.family.override.remove',
  'map.ruleset.family.variant.set',
  'map.ruleset.family.variant.remove',
  // Phase 5 tile animations: outputs are read directly too.
  'map.ruleset.animation.set',
  'map.ruleset.animation.remove',
  // Tileset binding: the returned list DTO is consumed by refresh() directly.
  'map.tileset.set',
  'map.tileset.clear',
  // Tile database binding: same pattern — the command's MapTileChanged echo
  // must not trigger a second refresh racing the one changeDatabase runs.
  'map.database.set',
]);
const TEXTURE_DATA_URL_PREFIX = 'data:image/png;base64,';

// Phase 3c: TileDataComponent's TileType enum (Engine/ECS/Components/
// TileDataComponent.cs). Plain data; Phase 6 owns the runtime consumers.
const TILE_TYPES = ['Water', 'Air', 'Grass', 'Stone'];

// Map-row checkbox glyphs (16x16 stroke shapes; stroke colors live in
// styles.css under .tilemap-tool, same theme-token pattern as the assets
// tree icons) so the visibility and collision controls read apart.
function mapRowGlyph(kind) {
  const shape = kind === 'collision'
    ? 'M2.5 2.5h11v11h-11zM2.5 8h11M8 2.5v11'
    : 'M1.5 8s2.8-4.5 6.5-4.5S14.5 8 14.5 8 11.7 12.5 8 12.5 1.5 8 1.5 8zM8 6a2 2 0 1 0 0 4 2 2 0 0 0 0-4z';
  return (
    <svg
      className={`tilemap-map-glyph tilemap-map-glyph--${kind}`}
      viewBox="0 0 16 16"
      aria-hidden="true"
      focusable="false"
    >
      <path d={shape} strokeWidth="1.4" strokeLinejoin="round" />
    </svg>
  );
}

// Phase 4b smart tiling. The dir8 slot table mirrors Engine's
// TileRulesetResolver exactly: slots 0-15 are the cornerless edge masks
// (N=8, E=4, S=2, W=1), slots 16-46 are the corner variants enumerated
// ascending by (edge mask, corner nibble NE=1, SE=2, SW=4, NW=8) under the
// standard blob corner rule (a corner counts only with both adjacent edges).
// The table is the inverse used to label the preview and override editor.
function dir8SlotMasks() {
  const EDGE_N = 8;
  const EDGE_E = 4;
  const EDGE_S = 2;
  const EDGE_W = 1;
  const CORNER_NE = 1;
  const CORNER_SE = 2;
  const CORNER_SW = 4;
  const CORNER_NW = 8;
  const masks = [];
  for (let cardinal = 0; cardinal < 16; cardinal += 1) {
    masks.push(cardinal);
    let allowed = 0;
    if ((cardinal & EDGE_N) !== 0 && (cardinal & EDGE_E) !== 0) allowed |= CORNER_NE;
    if ((cardinal & EDGE_S) !== 0 && (cardinal & EDGE_E) !== 0) allowed |= CORNER_SE;
    if ((cardinal & EDGE_S) !== 0 && (cardinal & EDGE_W) !== 0) allowed |= CORNER_SW;
    if ((cardinal & EDGE_N) !== 0 && (cardinal & EDGE_W) !== 0) allowed |= CORNER_NW;
    for (let corners = 1; corners < 16; corners += 1) {
      if ((corners & ~allowed) !== 0) continue;
      masks.push(
        cardinal
        | ((corners & CORNER_NE) !== 0 ? 16 : 0)
        | ((corners & CORNER_SE) !== 0 ? 32 : 0)
        | ((corners & CORNER_SW) !== 0 ? 64 : 0)
        | ((corners & CORNER_NW) !== 0 ? 128 : 0));
    }
  }
  return masks;
}
const DIR8_SLOT_MASKS = dir8SlotMasks();

// Human label of one slot's neighbor configuration (the inverse table above).
function slotLabel(mode, slot) {
  const parts = [];
  if (slot & 8) parts.push(mode === 'Dual' ? 'TL' : 'N');
  if (slot & 4) parts.push(mode === 'Dual' ? 'TR' : 'E');
  if (slot & 2) parts.push(mode === 'Dual' ? 'BL' : 'S');
  if (slot & 1) parts.push(mode === 'Dual' ? 'BR' : 'W');
  if (mode === 'Dir8') {
    if (slot & 16) parts.push('NE');
    if (slot & 32) parts.push('SE');
    if (slot & 64) parts.push('SW');
    if (slot & 128) parts.push('NW');
  }
  return parts.length > 0 ? parts.join('+') : (mode === 'Dir4' ? 'isolated' : 'empty');
}

// Template region math (row-major), mirroring
// TileRulesetResolver.TrySlotToSheetTileIndex.
function slotSheetIndex(family, slot, sheetColumns) {
  return (family.templateY + Math.floor(slot / family.templateColumns)) * sheetColumns
    + family.templateX + (slot % family.templateColumns);
}

// Slots rendered by the preview: dir4/dual 16, dir8 the full 47-slot table.
function previewSlots(mode) {
  if (mode === 'Dir8') {
    return DIR8_SLOT_MASKS.map((mask, slot) => ({ slot, mask }));
  }
  return Array.from({ length: 16 }, (_, slot) => ({ slot, mask: slot }));
}

// Canonical neighbor mask from the override checkboxes, mirroring
// TileRulesetResolver.CanonicalNeighborMask: dir4 uses the 4 edge bits only;
// dir8 filters corner bits with the standard corner rule so invalid
// combinations can never reach the backend; dual reinterprets the four
// checkboxes as the logical corners TL/TR/BL/BR in reading order.
function overrideMask(mode, edges) {
  if (mode === 'Dual') {
    return (edges.n ? 8 : 0) | (edges.e ? 4 : 0) | (edges.s ? 2 : 0) | (edges.w ? 1 : 0);
  }

  let mask = (edges.n ? 8 : 0) | (edges.e ? 4 : 0) | (edges.s ? 2 : 0) | (edges.w ? 1 : 0);
  if (mode === 'Dir8') {
    if (edges.ne && edges.n && edges.e) mask |= 16;
    if (edges.se && edges.s && edges.e) mask |= 32;
    if (edges.sw && edges.s && edges.w) mask |= 64;
    if (edges.nw && edges.n && edges.w) mask |= 128;
  }
  return mask;
}

// Comma-separated tag text <-> trimmed tag list (the palette autocomplete
// fills the datalist; the backend registers unknown tags on write).
function splitTags(text) {
  if (typeof text !== 'string') return [];
  return text
    .split(',')
    .map((tag) => tag.trim())
    .filter((tag) => tag.length > 0);
}

// Phase 3b viewport tools; ids match the backend MapViewportTool parse names.
const PAINT_TOOLS = [
  { id: 'brush', label: 'Brush', short: '✚' },
  { id: 'eraser', label: 'Eraser', short: '⌫' },
  { id: 'rectangleFill', label: 'Rectangle fill', short: '▭' },
  { id: 'line', label: 'Line', short: '╱' },
  { id: 'eyedropper', label: 'Eyedropper', short: '◎' },
];

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function numberValue(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export default function TilemapTool() {
  const [list, setList] = useState(null);
  const [picker, setPicker] = useState(null);
  const [mapName, setMapName] = useState('');
  const [renameTarget, setRenameTarget] = useState(null);
  const [renameValue, setRenameValue] = useState('');
  // Inline map-row resize editor: the row's WxH label opens width/height
  // inputs (same pattern as rename) that commit through the backend's
  // existing map.resize command.
  const [resizeTarget, setResizeTarget] = useState(null);
  const [resizeWidth, setResizeWidth] = useState(0);
  const [resizeHeight, setResizeHeight] = useState(0);
  const [tileSize, setTileSize] = useState(32);
  const [scale, setScale] = useState(1);
  const [gridType, setGridType] = useState('Square');
  // R1 raycast sector draft (world-px origin/floor/ceiling heights + the
  // HasCeiling open-sky flag), seeded from the active map's picker payload.
  const [sector, setSector] = useState({
    originX: 0,
    originY: 0,
    floorHeight: 0,
    hasCeiling: false,
    ceilingHeight: 32,
  });
  const [selectedTileIndex, setSelectedTileIndex] = useState(-1);
  const [selectedRowId, setSelectedRowId] = useState('');
  const [value, setValue] = useState(0);
  // Auto-commit for the tile value input: the last host-round-tripped value
  // is remembered so a re-sync echo never re-triggers the debounced push.
  const lastPushedValueRef = useRef(0);
  // Phase 3c per-tile-type row defaults (the selected tile's database row).
  const [rowTileType, setRowTileType] = useState('Stone');
  const [rowHasCollider, setRowHasCollider] = useState(false);
  const [rowTags, setRowTags] = useState('');
  const [paintMode, setPaintMode] = useState(false);
  const [tool, setTool] = useState('brush');
  const [brushSize, setBrushSize] = useState(1);
  // Phase 4b smart tiling: ruleset state, family editor, override checkboxes,
  // variant inputs and the armed sheet-pick mode (region corners / variant).
  const [ruleset, setRuleset] = useState(null);
  const [rulesetPath, setRulesetPath] = useState('');
  const [rulesetName, setRulesetName] = useState('');
  const [familyValue, setFamilyValue] = useState(-1);
  const [famName, setFamName] = useState('');
  const [famValue, setFamValue] = useState(0);
  const [famMode, setFamMode] = useState('Dir4');
  const [famTx, setFamTx] = useState(0);
  const [famTy, setFamTy] = useState(0);
  const [famTc, setFamTc] = useState(4);
  const [famTr, setFamTr] = useState(4);
  const [newFamName, setNewFamName] = useState('');
  const [newFamValue, setNewFamValue] = useState(1);
  const [newFamMode, setNewFamMode] = useState('Dir4');
  const [ovN, setOvN] = useState(false);
  const [ovE, setOvE] = useState(false);
  const [ovS, setOvS] = useState(false);
  const [ovW, setOvW] = useState(false);
  const [ovNE, setOvNE] = useState(false);
  const [ovSE, setOvSE] = useState(false);
  const [ovSW, setOvSW] = useState(false);
  const [ovNW, setOvNW] = useState(false);
  const [ovTile, setOvTile] = useState(0);
  const [varTile, setVarTile] = useState(0);
  const [varWeight, setVarWeight] = useState(1);
  const [pickMode, setPickMode] = useState(null); // null | 'region' | 'variant' | 'frames'
  const [regionAnchor, setRegionAnchor] = useState(null);
  // Phase 5 animated tiles: pending frame sequence + fps/loop of the selected
  // sheet tile (seeded from the committed ruleset animation), the preview
  // frame stepper, and the 'frames' pick mode on the tilesheet.
  const [animFrames, setAnimFrames] = useState([]);
  const [animFps, setAnimFps] = useState('8');
  const [animLoop, setAnimLoop] = useState(true);
  const [previewFrame, setPreviewFrame] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // Presentation-only: collapsible section chevron headers. Maps + tile value
  // start open; animation / smart tiling start collapsed and are revealed when
  // their active context appears (effects below).
  const [openMaps, setOpenMaps] = useState(true);
  const [openTileValue, setOpenTileValue] = useState(true);
  const [openAnimation, setOpenAnimation] = useState(false);
  const [openSmartTiling, setOpenSmartTiling] = useState(false);
  // Tileset binding editor: project-wide option lists (loaded once per tool
  // mount). The displayed binding derives from the picker DTO (source of
  // truth); there is no persistent local selection state.
  const [sheetOptions, setSheetOptions] = useState([]);
  const [textureOptions, setTextureOptions] = useState([]);
  // Tile database binding options: project databases (database.list). The
  // displayed binding derives from the picker DTO's DatabaseName; rows in the
  // Tile Type dropdown only exist once a database is bound to the map.
  const [databaseOptions, setDatabaseOptions] = useState([]);
  const mountedRef = useRef(true);
  // The tool's edit target: chooseMap writes it ahead of the backend round-trip
  // so a concurrent refresh (tile-changed during paint) cannot snap the radio
  // back to the stale active map while a switch is in flight.
  const mapNameRef = useRef('');
  const tileSizeRef = useRef(tileSize);
  const scaleRef = useRef(scale);

  tileSizeRef.current = tileSize;
  scaleRef.current = scale;

  // map.list and map.select already carry the full picker DTO. Reading it here must
  // never send map.tile.size, the explicit size/scale write; row binding is map.tile.type.set.
  const readPicker = useCallback((dto) => {
    const nextPicker = dto?.picker ?? dto ?? null;
    if (!mountedRef.current) return nextPicker;

    setPicker(nextPicker);
    if (nextPicker) {
      const nextTileSize = numberValue(nextPicker.tileSize, 32);
      const nextScale = numberValue(nextPicker.scale, 1);
      setTileSize(nextTileSize);
      setScale(nextScale);
      tileSizeRef.current = nextTileSize;
      scaleRef.current = nextScale;
      setGridType(typeof nextPicker.gridType === 'string' && nextPicker.gridType
        ? nextPicker.gridType
        : 'Square');
      setSector({
        originX: numberValue(nextPicker.originX, 0),
        originY: numberValue(nextPicker.originY, 0),
        floorHeight: numberValue(nextPicker.floorHeight, 0),
        hasCeiling: nextPicker.hasCeiling === true,
        ceilingHeight: numberValue(nextPicker.ceilingHeight, 32),
      });
      const nextTileIndex = nextPicker.selectedTileIndex == null
        ? -1
        : numberValue(nextPicker.selectedTileIndex, -1);
      setSelectedTileIndex(nextTileIndex);
      setSelectedRowId(nextPicker.selectedRowId ?? '');
      // Host round-trip: record the authoritative value first so the
      // debounce effect treats the echo as a no-op instead of a fresh edit.
      const nextValue = numberValue(nextPicker.values?.[nextTileIndex], nextTileIndex);
      lastPushedValueRef.current = nextValue;
      setValue(nextValue);
      // Phase 3c: prefill the per-tile-type editor from the selected row's
      // TileDataComponent defaults; absent payloads keep the current inputs.
      const rowData = nextPicker.selectedRowData ?? null;
      if (rowData) {
        setRowTileType(typeof rowData.tileType === 'string' && rowData.tileType
          ? rowData.tileType
          : 'Stone');
        setRowHasCollider(rowData.hasCollider === true);
        setRowTags(Array.isArray(rowData.tags) ? rowData.tags.join(', ') : '');
      } else {
        setRowTags('');
      }
      setPaintMode(nextPicker.paintMode === true);
      // Phase 3b tool state rides every picker payload.
      setTool(typeof nextPicker.tool === 'string' && nextPicker.tool
        ? nextPicker.tool.charAt(0).toLowerCase() + nextPicker.tool.slice(1)
        : 'brush');
      setBrushSize(numberValue(nextPicker.brushSize, 1));
    }
    return nextPicker;
  }, []);

  const refresh = useCallback(async (preferredMap) => {
    const maps = await sendCommand('map.list');
    if (!mountedRef.current) return maps;

    setList(maps);
    const name = preferredMap || mapNameRef.current || maps?.activeMapName || maps?.maps?.[0]?.name || '';
    setMapName(name);
    mapNameRef.current = name;
    readPicker(maps);
    // map.list already carries the full picker DTO, so map.select is only
    // needed when the backend's active map actually differs from the edit
    // target shown here. Re-issuing it on every tile-changed refresh reset
    // backend paint state mid-stroke and fought an in-flight map switch.
    if (name && name !== maps?.activeMapName) {
      const selected = await sendCommand('map.select', { mapName: name });
      if (mountedRef.current) readPicker(selected);
    }
    return maps;
  }, [readPicker]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (envelope?.name === 'MapPaintRejected') {
        // Viewport paint attempts route outside the command pipeline, so their
        // failures never surface as command errors. The host republishes them
        // as this event; the message is the only user-visible feedback.
        const message = envelope?.payload?.message;
        if (mountedRef.current && typeof message === 'string' && message) {
          setError(message);
        }
        return;
      }
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      refresh().catch((failure) => {
        if (mountedRef.current) setError(failureMessage(failure, 'Failed to refresh the tilemap.'));
      });
      // Phase 4b: keep the ruleset panel in sync with external events (map
      // switches rebind the working ruleset on the backend). Non-fatal: the
      // panel just keeps its last state when the command fails.
      if (mountedRef.current) {
        sendCommand('map.ruleset.get', {}).then((dto) => {
          if (mountedRef.current) setRuleset(dto);
        }).catch(() => {});
      }
    });

    refresh().catch((failure) => {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to load maps.'));
    });
    sendCommand('map.ruleset.get', {}).then((dto) => {
      if (mountedRef.current) setRuleset(dto);
    }).catch(() => {});
    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [refresh]);

  const run = useCallback(async (action, fallback) => {
    setError('');
    setBusy(true);
    try {
      await action();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, fallback));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  // Tileset binding options: spritesheet.list gives the project's .sprsheet
  // assets (path/name/error), spritesheet.textures the texture asset keys.
  // Both are project-wide and cheap enough to load once per tool mount; the
  // tool component remounts on every tool switch, which re-loads them.
  const loadTilesetOptions = useCallback(async () => {
    const [sheets, textures] = await Promise.all([
      sendCommand('spritesheet.list'),
      sendCommand('spritesheet.textures').catch(() => null),
    ]);
    if (!mountedRef.current) return;
    setSheetOptions(Array.isArray(sheets?.sheets) ? sheets.sheets : []);
    setTextureOptions(Array.isArray(textures?.keys) ? textures.keys : []);
  }, []);

  useEffect(() => {
    loadTilesetOptions().catch((failure) => {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to load tileset options.'));
    });
  }, [loadTilesetOptions]);

  // Tile database options: project-wide like the tileset options above. The
  // map binds one by bare name (map.database.set); Map.ResolveDatabase matches
  // it against the scene's auto-loaded database registry.
  const loadDatabaseOptions = useCallback(async () => {
    const databases = await sendCommand('database.list');
    if (!mountedRef.current) return;
    setDatabaseOptions(Array.isArray(databases?.databases)
      ? databases.databases.map((database) => String(database?.name ?? '')).filter(Boolean)
      : []);
  }, []);

  useEffect(() => {
    loadDatabaseOptions().catch((failure) => {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to load database options.'));
    });
  }, [loadDatabaseOptions]);

  // Tileset binding commits on change, like an inspector asset dropdown: the
  // picker DTO is the source of truth for the displayed binding, the None
  // option sends map.tileset.clear, and the select is disabled while a
  // request is in flight so a rapid second change cannot race. On error
  // nothing refreshes, so the select keeps showing the old binding.
  const changeTileset = useCallback((nextValue) => {
    if (!mapName || nextValue === tilesetBindingValue(picker)) return;
    run(async () => {
      if (nextValue) {
        // The backend's sidecar save IS the serialization write.
        await sendCommand('map.tileset.set', { mapName, tilesetPath: nextValue });
      } else {
        await sendCommand('map.tileset.clear', { mapName });
      }
      // refresh() re-reads the picker so the displayed binding follows the
      // backend's source of truth (also picks up external changes).
      await refresh(mapName);
    }, nextValue
      ? `Failed to bind tileset '${nextValue}'.`
      : `Failed to unbind the tileset from map '${mapName}'.`);
  }, [mapName, picker, refresh, run]);

  // Tile database binding commits on change, like the tileset binding above:
  // the picker DTO's DatabaseName is the source of truth, and the backend
  // rejects blank names, so "None" is display-only (unbinding needs a backend
  // clear command and does not exist yet). Binding re-resolves the database
  // immediately (Map.TileDatabaseName's setter) and rebuilds the data grid,
  // so the Tile Type rows follow after refresh().
  const changeDatabase = useCallback((nextValue) => {
    if (!mapName || !nextValue || nextValue === (picker?.databaseName ?? '')) return;
    run(async () => {
      // The backend's sidecar save IS the serialization write.
      await sendCommand('map.database.set', { mapName, databaseName: nextValue });
      await refresh(mapName);
    }, `Failed to bind tile database '${nextValue}' to map '${mapName}'.`);
  }, [mapName, picker, refresh, run]);

  // Phase 5: seed the animation editor from the selected sheet tile's
  // committed ruleset animation whenever the selection or ruleset refreshes.
  // While the frames pick mode is armed the pending list is user-authored
  // (sheet clicks also select the clicked tile), so re-seeding is suspended;
  // disarming re-seeds from the committed animation.
  useEffect(() => {
    if (pickMode === 'frames') return undefined;
    const committed = (ruleset?.animations ?? []).find(
      (animation) => animation.sheetTileIndex === selectedTileIndex) ?? null;
    setAnimFrames(Array.isArray(committed?.frames) ? committed.frames.slice() : []);
    setAnimFps(committed?.fps != null ? String(committed.fps) : '8');
    setAnimLoop(committed?.loop !== false);
    return undefined;
  }, [ruleset, selectedTileIndex, pickMode]);

  // Phase 5: inline animated preview — a small JS interval stepping the
  // preview cell's background-position through the pending frame sequence
  // (styles.css is frozen, so the cell is styled inline like the slot preview).
  useEffect(() => {
    if (animFrames.length === 0) {
      setPreviewFrame(0);
      return undefined;
    }
    const fps = Math.max(0.5, numberValue(animFps, 8));
    const interval = setInterval(
      () => setPreviewFrame((frame) => (frame + 1) % animFrames.length),
      Math.max(33, Math.round(1000 / fps)));
    return () => clearInterval(interval);
  }, [animFps, animFrames]);

  // Presentation-only: reveal collapsed sections when their context activates
  // (frame picking, a loaded cell, a selected ruleset family / armed pick).
  useEffect(() => {
    if (pickMode === 'frames') setOpenAnimation(true);
  }, [pickMode]);
  useEffect(() => {
    if (pickMode === 'region' || pickMode === 'variant' || (ruleset && familyValue >= 0)) {
      setOpenSmartTiling(true);
    }
  }, [familyValue, pickMode, ruleset]);

  const chooseMap = useCallback((name) => {
    mapNameRef.current = name;
    setMapName(name);
    run(async () => {
      const selected = await sendCommand('map.setActive', { mapName: name });
      mapNameRef.current = name;
      readPicker(selected);
    }, `Failed to select map '${name}'.`);
  }, [readPicker, run]);

  const createMap = useCallback(() => {
    run(async () => {
      // New maps inherit tile size/database from the edit target on the backend;
      // size follows the current edit target's grid for convenience.
      await sendCommand('map.create', {
        width: numberValue(picker?.gridWidth, 25),
        height: numberValue(picker?.gridHeight, 19),
      });
      await refresh();
    }, 'Failed to create the map.');
  }, [picker?.gridHeight, picker?.gridWidth, refresh, run]);

  const duplicateMap = useCallback((map) => {
    run(async () => {
      await sendCommand('map.duplicate', { mapName: map.name });
      await refresh();
    }, `Failed to duplicate map '${map.name}'.`);
  }, [refresh, run]);

  const deleteMap = useCallback((map) => {
    run(async () => {
      await sendCommand('map.delete', { mapName: map.name });
      // No preferred map: refresh follows the backend's moved edit target.
      await refresh();
    }, `Failed to delete map '${map.name}'.`);
  }, [refresh, run]);

  const toggleMapVisible = useCallback((map, visible) => {
    run(async () => {
      await sendCommand('map.setEnabled', { mapName: map.name, enabled: visible });
      await refresh();
    }, `Failed to change visibility of map '${map.name}'.`);
  }, [refresh, run]);

  // Phase 6b: per-map collision gate for the runtime tilemap collider system.
  const toggleMapCollision = useCallback((map, enabled) => {
    run(async () => {
      await sendCommand('map.collision.setEnabled', { mapName: map.name, enabled });
      await refresh();
    }, `Failed to change collision of map '${map.name}'.`);
  }, [refresh, run]);

  // R1 raycast sector: the geometry opt-in commits immediately; the sector
  // field draft commits on Apply (world-px heights, HasCeiling = open-sky).
  const toggleRaycastGeometry = useCallback((enabled) => {
    if (!mapName) return;
    run(async () => {
      await sendCommand('map.raycastGeometry.setEnabled', { mapName, enabled });
      await refresh(mapName);
    }, `Failed to change raycast geometry of map '${mapName}'.`);
  }, [mapName, refresh, run]);

  const updateSectorField = useCallback((field, next) => {
    setSector((current) => ({ ...current, [field]: next }));
  }, []);

  const applySector = useCallback(() => {
    if (!mapName) return;
    run(async () => {
      await sendCommand('map.sector.set', {
        mapName,
        originX: numberValue(sector.originX, 0),
        originY: numberValue(sector.originY, 0),
        floorHeight: numberValue(sector.floorHeight, 0),
        hasCeiling: sector.hasCeiling === true,
        ceilingHeight: numberValue(sector.ceilingHeight, 32),
      });
      await refresh(mapName);
    }, `Failed to update sector of map '${mapName}'.`);
  }, [mapName, refresh, run, sector]);

  const moveMap = useCallback((map, index, direction) => {
    run(async () => {
      await sendCommand('map.reorder', { mapName: map.name, order: index + direction });
      await refresh();
    }, `Failed to reorder map '${map.name}'.`);
  }, [refresh, run]);

  const startRename = useCallback((map) => {
    setResizeTarget(null);
    setRenameTarget(map.name);
    setRenameValue(map.name);
  }, []);

  const commitRename = useCallback(() => {
    const target = renameTarget;
    if (!target) return;
    run(async () => {
      await sendCommand('map.rename', { mapName: target, newName: renameValue });
      setRenameTarget(null);
      await refresh();
    }, `Failed to rename map '${target}'.`);
  }, [refresh, renameTarget, renameValue, run]);

  const cancelRename = useCallback(() => {
    setRenameTarget(null);
    setRenameValue('');
  }, []);

  const startResize = useCallback((map) => {
    setRenameTarget(null);
    setResizeTarget(map.name);
    setResizeWidth(map.width);
    setResizeHeight(map.height);
  }, []);

  // map.resize validates width/height > 0 on the backend (MapToolService.Resize);
  // failures surface through run's error state.
  const commitResize = useCallback(() => {
    const target = resizeTarget;
    if (!target) return;
    run(async () => {
      await sendCommand('map.resize', {
        mapName: target,
        width: Math.round(numberValue(resizeWidth, 0)),
        height: Math.round(numberValue(resizeHeight, 0)),
      });
      setResizeTarget(null);
      await refresh();
    }, `Failed to resize map '${target}'.`);
  }, [refresh, resizeHeight, resizeTarget, resizeWidth, run]);

  const cancelResize = useCallback(() => {
    setResizeTarget(null);
    setResizeWidth(0);
    setResizeHeight(0);
  }, []);

  const applySize = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.tile.size', {
        tileSize: numberValue(tileSize, 32),
        scale: numberValue(scale, 1),
      });
      readPicker(dto);
    }, 'Failed to apply tile size.');
  }, [readPicker, run, scale, tileSize]);

  const bindTile = useCallback((tileIndex, rowId) => {
    setSelectedTileIndex(tileIndex);
    setSelectedRowId(rowId);
    run(async () => {
      const dto = await sendCommand('map.tile.type.set', { tileIndex, rowId });
      readPicker(dto);
    }, 'Failed to bind the selected tile row.');
  }, [readPicker, run]);

  const selectTile = useCallback((tileIndex) => {
    run(async () => {
      const dto = await sendCommand('map.tile.select', { tileIndex });
      readPicker(dto);
    }, 'Failed to select the tile.');
  }, [readPicker, run]);

  const commitTileValue = useCallback(() => {
    if (selectedTileIndex < 0) {
      setError('Select a tile before setting its custom value.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.tile.custom-value.set', {
        tileIndex: selectedTileIndex,
        value: numberValue(value, 0),
      });
      readPicker(dto);
    }, 'Failed to set the tile custom value.');
  }, [readPicker, run, selectedTileIndex, value]);

  // Auto-commit: the tile value input has no button; each edit schedules a
  // debounced push (~300ms after the last keystroke). A host re-sync records
  // its value in lastPushedValueRef first, so the round-trip echo of our own
  // commit skips this effect instead of scheduling a redundant push.
  useEffect(() => {
    const next = numberValue(value, 0);
    if (lastPushedValueRef.current === next) {
      return undefined;
    }
    const timer = setTimeout(() => commitTileValue(), 300);
    return () => clearTimeout(timer);
  }, [commitTileValue, value]);

  // Phase 3c: writes the selected tile-type's database row defaults (tile
  // type, hasCollider, default tags). Painted cells of the type re-stamp.
  // Auto-push: selects/checkboxes commit on change; the tags text input
  // commits on blur/Enter so keystrokes don't spam the database.
  const lastRowDataRef = useRef(null);
  const pushRowData = useCallback((patch) => {
    if (selectedTileIndex < 0 || !selectedRowId) {
      return;
    }
    const next = {
      tileType: patch.tileType ?? rowTileType,
      hasCollider: patch.hasCollider ?? rowHasCollider,
      tags: patch.tags ?? rowTags,
    };
    const last = lastRowDataRef.current;
    if (last
      && last.tileType === next.tileType
      && last.hasCollider === next.hasCollider
      && last.tags === next.tags) {
      return;
    }
    lastRowDataRef.current = next;
    run(async () => {
      const dto = await sendCommand('map.tile.row-data.set', {
        tileIndex: selectedTileIndex,
        tileType: next.tileType,
        hasCollider: next.hasCollider,
        tags: splitTags(next.tags),
      });
      readPicker(dto);
    }, 'Failed to set the tile data defaults.');
  }, [readPicker, rowHasCollider, rowTags, rowTileType, run, selectedRowId, selectedTileIndex]);

  const togglePaintMode = useCallback(() => {
    run(async () => {
      if (!paintMode) {
        await sendCommand('viewport.mode.set', { mode: 'TilePaint' });
      }
      const dto = await sendCommand('map.paint.mode.set', { enabled: !paintMode });
      readPicker(dto);
    }, 'Failed to change paint mode.');
  }, [paintMode, readPicker, run]);

  const chooseTool = useCallback((toolId) => {
    setTool(toolId);
    run(async () => {
      const dto = await sendCommand('map.tool.set', { tool: toolId });
      readPicker(dto);
    }, `Failed to switch to the ${toolId} tool.`);
  }, [readPicker, run]);

  const chooseBrushSize = useCallback((size) => {
    setBrushSize(size);
    run(async () => {
      const dto = await sendCommand('map.tool.brush', { size });
      readPicker(dto);
    }, 'Failed to change the brush size.');
  }, [readPicker, run]);

  const undoEdit = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.undo', {});
      readPicker(dto?.picker ?? dto);
    }, 'Failed to undo the tilemap edit.');
  }, [readPicker, run]);

  const redoEdit = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.redo', {});
      readPicker(dto?.picker ?? dto);
    }, 'Failed to redo the tilemap edit.');
  }, [readPicker, run]);

  const changeGridType = useCallback((type) => {
    setGridType(type);
    run(async () => {
      // The backend keeps the W×H grid data; only the projection/picking model
      // changes, which the warning below surfaces while a non-Square type is active.
      await sendCommand('map.gridType.set', { mapName, gridType: type });
      await refresh();
    }, `Failed to change grid type of map '${mapName}'.`);
  }, [mapName, refresh, run]);

  // Phase 4b smart tiling -----------------------------------------------------

  // Applies the freshly selected family to the editor fields; -1 clears them.
  const chooseFamily = useCallback((customValue) => {
    setFamilyValue(customValue);
    const family = (ruleset?.families ?? []).find((entry) => entry.customValue === customValue) ?? null;
    setFamName(family?.name ?? '');
    setFamValue(customValue);
    setFamMode(family?.matchMode ?? 'Dir4');
    setFamTx(family?.templateX ?? 0);
    setFamTy(family?.templateY ?? 0);
    setFamTc(family?.templateColumns ?? 4);
    setFamTr(family?.templateRows ?? 4);
  }, [ruleset]);

  const createRuleset = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.create', { name: rulesetName });
      setRuleset(dto);
      setRulesetPath(dto?.path ?? '');
    }, 'Failed to create the ruleset.');
  }, [rulesetName, run]);

  const loadRuleset = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.load', { path: rulesetPath });
      setRuleset(dto);
    }, `Failed to load the ruleset '${rulesetPath}'.`);
  }, [rulesetPath, run]);

  const bindRuleset = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.set', { path: rulesetPath });
      setRuleset(dto);
    }, `Failed to bind the ruleset '${rulesetPath}'.`);
  }, [rulesetPath, run]);

  const saveRuleset = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.save', {});
      setRuleset(dto);
    }, 'Failed to save the ruleset.');
  }, [run]);

  const addFamily = useCallback(() => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.add', {
        name: newFamName,
        customValue: numberValue(newFamValue, 1),
        matchMode: newFamMode,
      });
      setRuleset(dto);
      const added = (dto?.families ?? []).find((entry) => entry.customValue === numberValue(newFamValue, 1)) ?? null;
      chooseFamily(added?.customValue ?? -1);
    }, 'Failed to add the ruleset family.');
  }, [chooseFamily, newFamMode, newFamName, newFamValue, run]);

  const updateFamily = useCallback(() => {
    if (familyValue < 0) {
      setError('Select a family before updating it.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.update', {
        customValue: familyValue,
        newCustomValue: famValue !== familyValue ? numberValue(famValue, familyValue) : undefined,
        name: famName,
        matchMode: famMode,
        templateX: numberValue(famTx, 0),
        templateY: numberValue(famTy, 0),
        templateColumns: numberValue(famTc, 4),
        templateRows: numberValue(famTr, 4),
      });
      setRuleset(dto);
      // Re-select (the family may have been re-keyed to a new custom value).
      setFamilyValue(numberValue(famValue, familyValue));
    }, 'Failed to update the ruleset family.');
  }, [famMode, famName, famTc, famTr, famTx, famTy, famValue, familyValue, run]);

  const removeFamily = useCallback(() => {
    if (familyValue < 0) {
      setError('Select a family before removing it.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.remove', { customValue: familyValue });
      setRuleset(dto);
      chooseFamily(-1);
    }, 'Failed to remove the ruleset family.');
  }, [chooseFamily, familyValue, run]);

  // Derived sheet geometry: needed by beginSheetPick below (its dependency
  // array evaluates during render, before the tool body's later consts).
  const tileSizePixels = Math.max(1, numberValue(tileSize, 32));
  // Tileset dropdown: grouped options plus the current binding read straight
  // from the picker DTO.
  const tilesetOptions = buildTilesetOptions(sheetOptions, textureOptions);
  const tilesetBoundValue = tilesetBindingValue(picker);
  const cellPixels = Math.max(1, numberValue(picker?.cellPixels, tileSizePixels * numberValue(scale, 1)));
  const textureWidth = numberValue(picker?.textureWidth, 0);
  const textureHeight = numberValue(picker?.textureHeight, 0);
  // Optional spritesheet binding (picker spr* metrics): slice previews by the
  // sheet's cell grid (pitch = cell + spacing, honoring margin) instead of
  // uniform tileSize squares — same math as Engine's TileDisplayResolver.
  // Legacy payloads without these fields keep the uniform slicing.
  const sprCellWidth = numberValue(picker?.sprCellWidth, 0);
  const sprCellHeight = numberValue(picker?.sprCellHeight, 0);
  const sprSpacing = numberValue(picker?.sprSpacing, 0);
  const sprMargin = numberValue(picker?.sprMargin, 0);
  const sprBound = sprCellWidth > 0 && sprCellHeight > 0 && textureWidth > 0 && textureHeight > 0;
  const sprPitchX = sprCellWidth + sprSpacing;
  const sprPitchY = sprCellHeight + sprSpacing;
  const sprColumns = sprBound
    ? Math.max(0, Math.floor((textureWidth - 2 * sprMargin + sprSpacing) / sprPitchX))
    : 0;
  const sprRows = sprBound
    ? Math.max(0, Math.floor((textureHeight - 2 * sprMargin + sprSpacing) / sprPitchY))
    : 0;
  const sheetColumns = sprBound && sprColumns > 0
    ? sprColumns
    : (textureWidth > 0 ? Math.max(1, Math.floor(textureWidth / tileSizePixels)) : 8);
  const sheetRows = sprBound && sprRows > 0
    ? sprRows
    : (textureHeight > 0 ? Math.max(1, Math.floor(textureHeight / tileSizePixels)) : 4);

  // Display box of one sheet cell at a given per-tile pixel size: uniform
  // tileSize squares without a binding, the sheet's cell dimensions (scaled by
  // the same zoom) when a spritesheet binding is present.
  const sheetCellBox = (perTilePixels) => {
    if (!sprBound) {
      return { width: perTilePixels, height: perTilePixels };
    }

    const zoom = perTilePixels / tileSizePixels;
    return { width: sprCellWidth * zoom, height: sprCellHeight * zoom };
  };

  // Background geometry that shows one sheet cell at a given per-tile pixel
  // size. Legacy payloads slice uniformly (sheetColumns × perTile squares,
  // unchanged); a bound spritesheet scales the whole texture and offsets by
  // margin + column/row pitch so gutters never bleed into the preview.
  const sheetCellSlice = (index, perTilePixels) => {
    if (!sprBound) {
      return {
        backgroundSize: `${sheetColumns * perTilePixels}px ${sheetRows * perTilePixels}px`,
        backgroundPosition: `-${(index % sheetColumns) * perTilePixels}px -${Math.floor(index / sheetColumns) * perTilePixels}px`,
      };
    }

    const zoom = perTilePixels / tileSizePixels;
    return {
      backgroundSize: `${textureWidth * zoom}px ${textureHeight * zoom}px`,
      backgroundPosition: `-${(sprMargin + (index % sprColumns) * sprPitchX) * zoom}px -${(sprMargin + Math.floor(index / sprColumns) * sprPitchY) * zoom}px`,
    };
  };

  // Sheet click routing while a pick mode is armed: region corners for the
  // template region, or a plain tile index for a random variant. Uses
  // onMouseDown so the tilesheet's own click-select keeps working.
  const beginSheetPick = useCallback((index, event) => {
    // Phase 5: frame sequence picking — every clicked tile appends a frame;
    // the mode stays armed until Set animation or the toggle disarms it.
    if (pickMode === 'frames') {
      event.preventDefault();
      setAnimFrames((frames) => [...frames, index]);
      return;
    }

    if (pickMode === 'variant' && familyValue >= 0) {
      event.preventDefault();
      run(async () => {
        const dto = await sendCommand('map.ruleset.family.variant.set', {
          customValue: familyValue,
          sheetTileIndex: index,
          weight: numberValue(varWeight, 1),
        });
        setRuleset(dto);
        setPickMode(null);
      }, 'Failed to add the variant.');
      return;
    }

    if (pickMode === 'region' && familyValue >= 0) {
      event.preventDefault();
      if (regionAnchor === null) {
        setRegionAnchor(index);
        return;
      }

      const anchor = regionAnchor;
      setRegionAnchor(null);
      setPickMode(null);
      const x0 = Math.min(anchor, index) % sheetColumns;
      const y0 = Math.floor(Math.min(anchor, index) / sheetColumns);
      const x1 = Math.max(anchor, index) % sheetColumns;
      const y1 = Math.floor(Math.max(anchor, index) / sheetColumns);
      run(async () => {
        const dto = await sendCommand('map.ruleset.family.update', {
          customValue: familyValue,
          templateX: x0,
          templateY: y0,
          templateColumns: x1 - x0 + 1,
          templateRows: y1 - y0 + 1,
        });
        setRuleset(dto);
        setFamTx(x0);
        setFamTy(y0);
        setFamTc(x1 - x0 + 1);
        setFamTr(y1 - y0 + 1);
      }, 'Failed to set the template region.');
    }
  }, [familyValue, pickMode, regionAnchor, run, sheetColumns, varWeight]);

  const setOverride = useCallback(() => {
    if (familyValue < 0) {
      setError('Select a family before editing overrides.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.override.set', {
        customValue: familyValue,
        neighborMask: overrideMask(famMode, {
          n: ovN, e: ovE, s: ovS, w: ovW, ne: ovNE, se: ovSE, sw: ovSW, nw: ovNW,
        }),
        sheetTileIndex: numberValue(ovTile, 0),
      });
      setRuleset(dto);
    }, 'Failed to set the override.');
  }, [famMode, familyValue, ovE, ovN, ovNE, ovNW, ovS, ovSE, ovSW, ovTile, ovW, run]);

  const removeOverride = useCallback((mask) => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.override.remove', {
        customValue: familyValue,
        neighborMask: mask,
      });
      setRuleset(dto);
    }, 'Failed to remove the override.');
  }, [familyValue, run]);

  const setVariant = useCallback(() => {
    if (familyValue < 0) {
      setError('Select a family before editing variants.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.variant.set', {
        customValue: familyValue,
        sheetTileIndex: numberValue(varTile, 0),
        weight: numberValue(varWeight, 1),
      });
      setRuleset(dto);
    }, 'Failed to set the variant.');
  }, [familyValue, run, varTile, varWeight]);

  const removeVariant = useCallback((tileIndex) => {
    run(async () => {
      const dto = await sendCommand('map.ruleset.family.variant.remove', {
        customValue: familyValue,
        sheetTileIndex: tileIndex,
      });
      setRuleset(dto);
    }, 'Failed to remove the variant.');
  }, [familyValue, run]);

  // Phase 5 animated tiles ----------------------------------------------------

  // Commits the pending frame sequence as the selected tile's animation; the
  // ruleset asset auto-saves on the backend so the renderer picks it up live.
  const setAnimation = useCallback(() => {
    if (selectedTileIndex < 0) {
      setError('Select a tile before animating it.');
      return;
    }
    if (animFrames.length === 0) {
      setError('Pick at least one animation frame first.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.animation.set', {
        sheetTileIndex: selectedTileIndex,
        frames: animFrames,
        fps: numberValue(animFps, 8),
        loop: animLoop,
      });
      setRuleset(dto);
      setPickMode(null);
    }, 'Failed to set the tile animation.');
  }, [animFps, animFrames, animLoop, run, selectedTileIndex]);

  const removeAnimation = useCallback(() => {
    if (selectedTileIndex < 0) {
      setError('Select a tile before removing its animation.');
      return;
    }
    run(async () => {
      const dto = await sendCommand('map.ruleset.animation.remove', {
        sheetTileIndex: selectedTileIndex,
      });
      setRuleset(dto);
    }, 'Failed to remove the tile animation.');
  }, [run, selectedTileIndex]);

  const removeFrame = useCallback((position) => {
    setAnimFrames((frames) => frames.filter((_, index) => index !== position));
  }, []);

  const moveFrame = useCallback((position, delta) => {
    setAnimFrames((frames) => {
      const target = position + delta;
      if (target < 0 || target >= frames.length) return frames;
      const next = frames.slice();
      const [moved] = next.splice(position, 1);
      next.splice(target, 0, moved);
      return next;
    });
  }, []);

  const maps = Array.isArray(list?.maps) ? list.maps : [];
  // Phase 4b: the family whose editor/preview is rendered below.
  const selectedFamily = (ruleset?.families ?? []).find((entry) => entry.customValue === familyValue) ?? null;
  const rowIds = Array.isArray(picker?.rowIds) ? picker.rowIds : [];
  const rowNames = Array.isArray(picker?.rowNames) ? picker.rowNames : [];
  const previewCells = Array.from({ length: Math.min(512, sheetColumns * sheetRows) }, (_, index) => index);
  const selectedValue = selectedTileIndex >= 0
    ? numberValue(picker?.values?.[selectedTileIndex], selectedTileIndex)
    : null;
  const textureDataUrl = picker?.textureDataUrl || '';
  const textureImage = textureDataUrl.startsWith(TEXTURE_DATA_URL_PREFIX)
    ? `url("${textureDataUrl}")`
    : 'none';

  return (
    <section className="panel tilemap-tool" aria-label="Tilemap">
      <div className="tilemap-tools">
        <div role="toolbar" aria-label="Paint tools" className="tilemap-tools-row">
          <span className="micro-label">TOOLS</span>
          {PAINT_TOOLS.map((entry) => (
            <button
              type="button"
              key={entry.id}
              aria-label={entry.label}
              aria-pressed={tool === entry.id}
              title={entry.label}
              onClick={() => chooseTool(entry.id)}
              disabled={busy}
            >
              {entry.short}
            </button>
          ))}
        </div>
        {(tool === 'brush' || tool === 'eraser') && (
          <div role="toolbar" aria-label="Brush size" className="tilemap-tools-row">
            <span className="micro-label">BRUSH SIZE</span>
            {[1, 2, 3, 4].map((size) => (
              <button
                type="button"
                key={size}
                aria-label={`Brush size ${size}`}
                aria-pressed={brushSize === size}
                onClick={() => chooseBrushSize(size)}
                disabled={busy}
              >
                {size}
              </button>
            ))}
          </div>
        )}
        <div role="toolbar" aria-label="Tilemap history" className="tilemap-tools-row">
          <span className="micro-label">HISTORY</span>
          <button type="button" aria-label="Undo tilemap edit" onClick={undoEdit} disabled={busy}>
            Undo
          </button>
          <button type="button" aria-label="Redo tilemap edit" onClick={redoEdit} disabled={busy}>
            Redo
          </button>
        </div>
        <div className="tilemap-paint-form">
          <button
            type="button"
            className="paint-mode-toggle"
            aria-label="Paint mode"
            aria-pressed={paintMode}
            onClick={togglePaintMode}
            disabled={busy}
          >
            {paintMode ? 'Disable paint mode' : 'Enable paint mode'}
          </button>
          <span className="paint-mode-indicator" aria-label="Paint mode status">
            Paint mode: {paintMode ? 'enabled' : 'disabled'}
          </span>
          <span className="console-filter">{busy ? 'LOADING' : picker ? 'LIVE' : 'EMPTY'}</span>
        </div>
      </div>

      <div className="tile-picker" aria-label="Tile picker">
        <datalist id="tile-tag-palette">
          {(Array.isArray(picker?.tagPalette) ? picker.tagPalette : []).map((tag) => (
            <option key={tag} value={tag} />
          ))}
        </datalist>

        <div className="tilemap-section">
          <button
            type="button"
            className="tilemap-section-header"
            aria-expanded={openMaps}
            aria-controls="tilemap-section-maps"
            onClick={() => setOpenMaps((open) => !open)}
          >
            <span className="tilemap-section-chevron" aria-hidden="true">{openMaps ? '▾' : '▸'}</span>
            <span className="micro-label">MAPS</span>
          </button>
          {openMaps && (
            <div className="tilemap-section-body" id="tilemap-section-maps">
              <div className="tilemap-map-list" aria-label="Select map">
                <div className="tilemap-map-list-header">
                  <span className="micro-label">EDIT TARGET</span>
                  <button type="button" aria-label="Add map" onClick={createMap} disabled={busy}>
                    +
                  </button>
                </div>
                {maps.length === 0 && <span className="tilemap-status">No maps</span>}
              {maps.map((map, index) => (
                <div key={map.name} className="tilemap-map-row">
                  <input
                    type="radio"
                    name="tilemap-edit-target"
                    className="tilemap-map-active"
                    aria-label={`Edit target ${map.name}`}
                    title="Edit target — paints land here"
                    checked={mapName === map.name}
                    onChange={() => chooseMap(map.name)}
                    disabled={busy}
                  />
                  <input
                    type="checkbox"
                    className="tilemap-map-visible"
                    aria-label={`Draw map ${map.name}`}
                    title="Draw this map in the viewport"
                    checked={map.visible !== false}
                    onChange={(event) => toggleMapVisible(map, event.target.checked)}
                    disabled={busy}
                  />
                  {mapRowGlyph('visible')}
                  <input
                    type="checkbox"
                    className="tilemap-map-collision"
                    aria-label={`Collision on map ${map.name}`}
                    title="Generate tile colliders for this map in play mode"
                    checked={map.collisionEnabled !== false}
                    onChange={(event) => toggleMapCollision(map, event.target.checked)}
                    disabled={busy}
                  />
                  {mapRowGlyph('collision')}
                  {renameTarget === map.name ? (
                    <input
                      type="text"
                      className="tilemap-map-rename-input"
                      aria-label={`Rename map ${map.name}`}
                      value={renameValue}
                      onChange={(event) => setRenameValue(event.target.value)}
                      onKeyDown={(event) => {
                        if (event.key === 'Enter') commitRename();
                        if (event.key === 'Escape') cancelRename();
                      }}
                    />
                  ) : (
                    <span className="tilemap-map-name" title={`${map.width}x${map.height}`}>
                      {map.name}
                    </span>
                  )}
                  {resizeTarget === map.name ? (
                    <>
                      <input
                        type="number"
                        min="1"
                        className="tilemap-map-resize-input"
                        aria-label={`Map width ${map.name}`}
                        value={resizeWidth}
                        onChange={(event) => setResizeWidth(event.target.value)}
                        onKeyDown={(event) => {
                          if (event.key === 'Enter') commitResize();
                          if (event.key === 'Escape') cancelResize();
                        }}
                      />
                      <span className="tilemap-map-size">×</span>
                      <input
                        type="number"
                        min="1"
                        className="tilemap-map-resize-input"
                        aria-label={`Map height ${map.name}`}
                        value={resizeHeight}
                        onChange={(event) => setResizeHeight(event.target.value)}
                        onKeyDown={(event) => {
                          if (event.key === 'Enter') commitResize();
                          if (event.key === 'Escape') cancelResize();
                        }}
                      />
                    </>
                  ) : (
                    <button
                      type="button"
                      className="tilemap-map-size"
                      aria-label={`Resize map ${map.name}`}
                      title={`Map size ${map.width}x${map.height} — click to resize`}
                      onClick={() => startResize(map)}
                      disabled={busy}
                    >
                      {map.width}x{map.height}
                    </button>
                  )}
                  {renameTarget === map.name ? (
                    <>
                      <button type="button" aria-label={`Save map name ${map.name}`} onClick={commitRename} disabled={busy}>
                        Save
                      </button>
                      <button type="button" aria-label={`Cancel map rename ${map.name}`} onClick={cancelRename}>
                        Cancel
                      </button>
                    </>
                  ) : resizeTarget === map.name ? (
                    <>
                      <button type="button" aria-label={`Apply map size ${map.name}`} onClick={commitResize} disabled={busy}>
                        Apply
                      </button>
                      <button type="button" aria-label={`Cancel map resize ${map.name}`} onClick={cancelResize}>
                        Cancel
                      </button>
                    </>
                  ) : (
                    <>
                      <button
                        type="button"
                        aria-label={`Move map up ${map.name}`}
                        onClick={() => moveMap(map, index, -1)}
                        disabled={busy || index === 0}
                      >
                        ↑
                      </button>
                      <button
                        type="button"
                        aria-label={`Move map down ${map.name}`}
                        onClick={() => moveMap(map, index, 1)}
                        disabled={busy || index === maps.length - 1}
                      >
                        ↓
                      </button>
                      <button type="button" aria-label={`Duplicate map ${map.name}`} onClick={() => duplicateMap(map)} disabled={busy}>
                        ⧉
                      </button>
                      <button type="button" aria-label={`Rename map ${map.name}`} onClick={() => startRename(map)} disabled={busy}>
                        ✎
                      </button>
                      <button
                        type="button"
                        className="tilemap-danger"
                        aria-label={`Delete map ${map.name}`}
                        onClick={() => deleteMap(map)}
                        disabled={busy || maps.length <= 1}
                      >
                        ✕
                      </button>
                    </>
                  )}
                </div>
              ))}
              </div>

              <div className="tilemap-size-form">
                <label className="tilemap-field">
                  <span>Tile size</span>
                  <input
                    type="number"
                    min="1"
                    aria-label="Tile size"
                    value={tileSize}
                    onChange={(event) => setTileSize(event.target.value)}
                  />
                </label>
                <label className="tilemap-field">
                  <span>Scale</span>
                  <input
                    type="number"
                    min="1"
                    step="0.5"
                    aria-label="Scale"
                    value={scale}
                    onChange={(event) => setScale(event.target.value)}
                  />
                </label>
                <button type="button" aria-label="Apply tile size" onClick={applySize} disabled={busy}>
                  Apply tile size
                </button>
                <label className="tilemap-field">
                  <span>Grid type</span>
                  <select
                    className="tilemap-grid-select"
                    aria-label="Grid type"
                    value={gridType}
                    onChange={(event) => changeGridType(event.target.value)}
                    disabled={busy}
                  >
                    <option value="Square">Square</option>
                    <option value="DualGrid">Dual grid</option>
                    <option value="Isometric">Isometric</option>
                  </select>
                </label>
                <label className="tilemap-field">
                  <span>Tile database</span>
                  <select
                    className="tilemap-grid-select"
                    aria-label="Tile database"
                    value={picker?.databaseName ?? ''}
                    onChange={(event) => changeDatabase(event.target.value)}
                    disabled={busy || databaseOptions.length === 0}
                  >
                    <option value="">{databaseOptions.length === 0 ? 'None available' : 'None'}</option>
                    {databaseOptions.map((name) => (
                      <option key={name} value={name}>{name}</option>
                    ))}
                  </select>
                </label>
              </div>
              {databaseOptions.length === 0 && (
                <span className="tilemap-grid-warning tilemap-error" role="note">
                  No tile databases found. Create one in the Database tool, then
                  bind it here so tiles can pick Tile Type rows.
                </span>
              )}
              {gridType && gridType !== 'Square' && (
                <span className="tilemap-grid-warning tilemap-error" role="note">
                  Grid data is kept, but visuals and viewport picking use the new projection
                  (isometric needs 2:1 diamond tilesets; dual grid needs a 16-slot dual tileset).
                </span>
              )}
              <label className="tilemap-field tilemap-field-inline">
                <input
                  type="checkbox"
                  aria-label="Raycast geometry"
                  title="Treat this map as one raycast sector"
                  checked={picker?.isRaycastGeometry === true}
                  onChange={(event) => toggleRaycastGeometry(event.target.checked)}
                  disabled={busy || !mapName}
                />
                <span>Raycast geometry</span>
              </label>
              {picker?.isRaycastGeometry === true && (
                <>
                  <div className="tilemap-size-form" aria-label="Raycast sector">
                    <label className="tilemap-field">
                      <span>Origin X</span>
                      <input
                        type="number"
                        step="1"
                        aria-label="Sector origin X"
                        value={sector.originX}
                        onChange={(event) => updateSectorField('originX', event.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <label className="tilemap-field">
                      <span>Origin Y</span>
                      <input
                        type="number"
                        step="1"
                        aria-label="Sector origin Y"
                        value={sector.originY}
                        onChange={(event) => updateSectorField('originY', event.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <label className="tilemap-field">
                      <span>Floor height (px)</span>
                      <input
                        type="number"
                        step="1"
                        aria-label="Sector floor height"
                        value={sector.floorHeight}
                        onChange={(event) => updateSectorField('floorHeight', event.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <label className="tilemap-field">
                      <span>Ceiling height (px)</span>
                      <input
                        type="number"
                        step="1"
                        aria-label="Sector ceiling height"
                        value={sector.ceilingHeight}
                        onChange={(event) => updateSectorField('ceilingHeight', event.target.value)}
                        disabled={busy}
                      />
                    </label>
                  </div>
                  <div className="tilemap-size-form">
                    <label className="tilemap-field tilemap-field-inline">
                      <input
                        type="checkbox"
                        aria-label="Sector has ceiling"
                        title="Unchecked = open sky (ignores ceiling height)"
                        checked={sector.hasCeiling === true}
                        onChange={(event) => updateSectorField('hasCeiling', event.target.checked)}
                        disabled={busy}
                      />
                      <span>Has ceiling</span>
                    </label>
                    <button type="button" aria-label="Apply sector" onClick={applySector} disabled={busy}>
                      Apply sector
                    </button>
                  </div>
                </>
              )}
            </div>
          )}
        </div>

        <div className="tilemap-section">
          <button
            type="button"
            className="tilemap-section-header"
            aria-expanded={openTileValue}
            aria-controls="tilemap-section-tile-value"
            onClick={() => setOpenTileValue((open) => !open)}
          >
            <span className="tilemap-section-chevron" aria-hidden="true">{openTileValue ? '▾' : '▸'}</span>
            <span className="micro-label">TILE VALUE</span>
          </button>
          {openTileValue && (
            <div className="tilemap-section-body" id="tilemap-section-tile-value">
              {/* Tile value commits automatically (debounced on change, no
                  button): the picker DTO drives the shown value. */}
              <div className="tile-value-editor" aria-label="Tile value">
                <label className="tilemap-field">
                  <span>Tile value</span>
                  <input
                    type="number"
                    aria-label="Tile value"
                    value={value}
                    onChange={(event) => setValue(event.target.value)}
                    disabled={busy || selectedTileIndex < 0}
                  />
                </label>
              </div>

              {/* Tileset binding commits on change (asset-dropdown behavior):
                  the picker DTO drives the shown value, None clears. */}
              <label className="tilemap-field">
                <span>Tileset</span>
                <select
                  className="tile-database-select"
                  aria-label="Tileset binding"
                  value={tilesetBoundValue}
                  onChange={(event) => changeTileset(event.target.value)}
                  disabled={busy || !mapName || (sheetOptions.length === 0 && textureOptions.length === 0)}
                >
                  <option value="">None</option>
                  {tilesetOptions.map(({ group, items }) => (
                    items.length > 0 && (
                      <optgroup key={group} label={group}>
                        {items.map((item) => (
                          <option key={item.value} value={item.value}>{item.label}</option>
                        ))}
                      </optgroup>
                    )
                  ))}
                </select>
              </label>

              <div
                className="tilesheet-preview"
                aria-label="Select tile"
                data-tilesheet-source={textureDataUrl}
              >
                {previewCells.map((index) => (
                  <button
                    type="button"
                    key={index}
                    className={index === selectedTileIndex ? 'tile-cell selected' : 'tile-cell'}
                    style={{
                      ...sheetCellBox(cellPixels),
                      backgroundImage: textureImage,
                      ...sheetCellSlice(index, cellPixels),
                    }}
                    aria-label={`Select tile ${index}`}
                    onMouseDown={(event) => beginSheetPick(index, event)}
                    onClick={() => selectTile(index)}
                  >
                    {index === selectedTileIndex && selectedValue !== null
                      ? <span className="tile-value-overlay">{selectedValue}</span>
                      : null}
                  </button>
                ))}
              </div>

              {/* Painting gates the picker must satisfy before viewport clicks
                  do anything: a bound Tile Type row (backend rejects unbound
                  tiles) and a non-zero tile value (grid value 0 renders empty,
                  so index-0 tiles with no custom value silently "paint" air). */}
              {selectedTileIndex >= 0 && !selectedRowId && (
                <span className="tilemap-grid-warning tilemap-error" role="note">
                  {picker?.databaseName
                    ? 'The selected tile has no Tile Type row bound, so viewport painting is disabled. Pick a row under "Tile data" below.'
                    : 'No tile database is bound to this map, so tiles cannot bind rows and viewport painting is disabled. Pick a Tile database in the map settings above (create one in the Database tool if needed).'}
                </span>
              )}
              {selectedTileIndex >= 0 && selectedRowId && numberValue(value, 0) === 0 && (
                <span className="tilemap-grid-warning tilemap-error" role="note">
                  This tile&apos;s value is 0, which paints empty cells. Set a
                  Tile value of 1 or more to paint visible tiles.
                </span>
              )}

              {/* Phase 3c: the selected tile's database row — binding and the
                  row's data defaults (tile type, hasCollider, default tags)
                  live in this one section; new tags register in the tile
                  database palette on write. */}
              <div className="tile-data-editor" aria-label="Tile data">
                <span className="tilemap-status">Tile data (selected row)</span>
                <label className="tilemap-field">
                  <span>Tile Type</span>
                  <select
                    className="tile-database-select"
                    aria-label="Tile Type"
                    value={selectedRowId}
                    onChange={(event) => bindTile(Math.max(0, selectedTileIndex), event.target.value)}
                  >
                    <option value="">No row selected</option>
                    {rowIds.map((rowId, index) => (
                      <option key={rowId} value={rowId}>{rowNames[index] || rowId}</option>
                    ))}
                  </select>
                </label>
                <div className="tilemap-row">
                  <label className="tilemap-field">
                    <span>Tile kind</span>
                    <select
                      className="tile-database-select"
                      aria-label="Row tile type"
                      value={rowTileType}
                      onChange={(event) => {
                        const next = event.target.value;
                        setRowTileType(next);
                        pushRowData({ tileType: next });
                      }}
                      disabled={busy || !selectedRowId}
                    >
                      {TILE_TYPES.map((tileType) => (
                        <option key={tileType} value={tileType}>{tileType}</option>
                      ))}
                    </select>
                  </label>
                  <label className="tilemap-field tilemap-field-inline">
                    <input
                      type="checkbox"
                      aria-label="Row has collider"
                      checked={rowHasCollider}
                      onChange={(event) => {
                        const next = event.target.checked;
                        setRowHasCollider(next);
                        pushRowData({ hasCollider: next });
                      }}
                      disabled={busy || !selectedRowId}
                    />
                    <span>Has collider</span>
                  </label>
                </div>
                <label className="tilemap-field">
                  <span>Tags (comma separated)</span>
                  <input
                    type="text"
                    aria-label="Row tags"
                    list="tile-tag-palette"
                    value={rowTags}
                    onChange={(event) => setRowTags(event.target.value)}
                    onBlur={() => pushRowData({ tags: rowTags })}
                    onKeyDown={(event) => {
                      if (event.key === 'Enter') event.currentTarget.blur();
                    }}
                    disabled={busy || !selectedRowId}
                  />
                </label>
              </div>

        {/* Phase 5: animated tiles — a per-sheet-tile frame sequence stored in
            the bound ruleset asset. Pick frames on the tilesheet, set fps and
            loop, preview inline (JS interval stepping background-position).
            Writes auto-save the asset like every other ruleset command. */}
        {selectedTileIndex >= 0 && (
          <div className="tilemap-section">
            <button
              type="button"
              className="tilemap-section-header"
              aria-expanded={openAnimation}
              aria-controls="tilemap-section-animation"
              onClick={() => setOpenAnimation((open) => !open)}
            >
              <span className="tilemap-section-chevron" aria-hidden="true">{openAnimation ? '▾' : '▸'}</span>
              <span className="micro-label">TILE ANIMATION</span>
            </button>
            {openAnimation && (
              <div className="tilemap-section-body" id="tilemap-section-animation">
                <div className="tile-animation-editor" aria-label="Tile animation">
                  <div className="tilemap-row">
                    <span className="tilemap-status">Tile animation</span>
                    <span aria-label="Animation status" className="tilemap-status">
                      {selectedTileIndex < 0
                        ? 'Select a tile first'
                        : (((ruleset?.animations ?? []).find((animation) => animation.sheetTileIndex === selectedTileIndex)?.frames ?? []).length > 0
                          ? `Tile ${selectedTileIndex} animates`
                          : `Tile ${selectedTileIndex} is static`)}
                    </span>
                  </div>
                  <div className="tilemap-row">
                    <button
                      type="button"
                      aria-label="Animate this tile"
                      aria-pressed={pickMode === 'frames'}
                      onClick={() => setPickMode(pickMode === 'frames' ? null : 'frames')}
                      disabled={busy || selectedTileIndex < 0}
                    >
                      {pickMode === 'frames' ? 'Pick frames: click tiles to append' : 'Animate this tile'}
                    </button>
                    <label className="tilemap-field">
                      <span>Fps</span>
                      <input
                        type="number"
                        min="0.5"
                        step="0.5"
                        aria-label="Animation fps"
                        value={animFps}
                        onChange={(event) => setAnimFps(event.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <label className="tilemap-field tilemap-field-inline">
                      <input
                        type="checkbox"
                        aria-label="Animation loop"
                        checked={animLoop}
                        onChange={(event) => setAnimLoop(event.target.checked)}
                        disabled={busy}
                      />
                      <span>Loop</span>
                    </label>
                    <button
                      type="button"
                      aria-label="Set animation"
                      onClick={setAnimation}
                      disabled={busy || selectedTileIndex < 0 || animFrames.length === 0}
                    >
                      Set animation
                    </button>
                    <button
                      type="button"
                      className="tilemap-danger"
                      aria-label="Remove animation"
                      onClick={removeAnimation}
                      disabled={busy || selectedTileIndex < 0}
                    >
                      Remove animation
                    </button>
                  </div>
                  {animFrames.length > 0 && (
                    <div className="tilemap-row">
                      <span
                        aria-label="Animated tile preview"
                        role="img"
                        title={`Tile ${selectedTileIndex} animation preview`}
                        className="tilemap-anim-preview"
                        style={{
                          ...(sprBound ? sheetCellBox(24) : null),
                          backgroundImage: textureImage,
                          ...sheetCellSlice(animFrames[previewFrame % animFrames.length] ?? 0, 24),
                        }}
                      />
                      {animFrames.map((frameIndex, position) => (
                        <span key={`${position}-${frameIndex}`} className="tilemap-chip">
                          {frameIndex}
                          <button
                            type="button"
                            aria-label={`Move frame ${frameIndex} left`}
                            onClick={() => moveFrame(position, -1)}
                            disabled={busy || position === 0}
                          >
                            ←
                          </button>
                          <button
                            type="button"
                            aria-label={`Move frame ${frameIndex} right`}
                            onClick={() => moveFrame(position, 1)}
                            disabled={busy || position === animFrames.length - 1}
                          >
                            →
                          </button>
                          <button
                            type="button"
                            className="tilemap-danger"
                            aria-label={`Remove frame ${frameIndex}`}
                            onClick={() => removeFrame(position)}
                            disabled={busy}
                          >
                            ✕
                          </button>
                        </span>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            )}
          </div>
        )}
            </div>
          )}
        </div>

        {/* Phase 4b: smart tiling — ruleset lifecycle, per-family editor with
            template region picking on the tilesheet, override checkboxes
            (per-direction, corner-rule filtered for dir8) and weighted random
            variants. Every write auto-saves the bound .tilerules.yaml asset. */}
        <div className="tilemap-section">
          <button
            type="button"
            className="tilemap-section-header"
            aria-expanded={openSmartTiling}
            aria-controls="tilemap-section-smart-tiling"
            onClick={() => setOpenSmartTiling((open) => !open)}
          >
            <span className="tilemap-section-chevron" aria-hidden="true">{openSmartTiling ? '▾' : '▸'}</span>
            <span className="micro-label">SMART TILING</span>
          </button>
          {openSmartTiling && (
            <div className="tilemap-section-body" id="tilemap-section-smart-tiling">
              <div className="tilemap-ruleset-editor" aria-label="Smart tiling">
                <div className="tilemap-row">
                  <span className="tilemap-status">Smart tiling</span>
                  <span aria-label="Ruleset status" className="tilemap-status">
                    {ruleset?.path
                      ? `${ruleset.path}${ruleset.fileExists === false ? ' (file missing)' : ''} — ${(ruleset.families ?? []).length} families`
                      : 'No ruleset bound'}
                  </span>
                </div>
                <div className="tilemap-row">
                  <label className="tilemap-field">
                    <span>Ruleset path</span>
                    <input
                      type="text"
                      aria-label="Ruleset path"
                      placeholder="Assets/TileRules/terrain.tilerules.yaml"
                      value={rulesetPath}
                      onChange={(event) => setRulesetPath(event.target.value)}
                      disabled={busy}
                    />
                  </label>
                  <button type="button" aria-label="Load ruleset" onClick={loadRuleset} disabled={busy || !rulesetPath}>
                    Load
                  </button>
                  <button type="button" aria-label="Bind ruleset" onClick={bindRuleset} disabled={busy || !rulesetPath}>
                    Bind to map
                  </button>
                  <button type="button" aria-label="Save ruleset" onClick={saveRuleset} disabled={busy}>
                    Save
                  </button>
                </div>
                <div className="tilemap-row">
                  <label className="tilemap-field">
                    <span>New ruleset name</span>
                    <input
                      type="text"
                      aria-label="New ruleset name"
                      value={rulesetName}
                      onChange={(event) => setRulesetName(event.target.value)}
                      disabled={busy}
                    />
                  </label>
                  <button type="button" aria-label="Create ruleset" onClick={createRuleset} disabled={busy || !rulesetName}>
                    Create ruleset
                  </button>
                </div>

                <div className="tilemap-row">
                  <label className="tilemap-field">
                    <span>Family</span>
                    <select
                      className="tilemap-family-select"
                      aria-label="Ruleset family"
                      value={familyValue}
                      onChange={(event) => chooseFamily(Number(event.target.value))}
                      disabled={busy}
                    >
                      <option value={-1}>No family selected</option>
                      {(ruleset?.families ?? []).map((family) => (
                        <option key={family.customValue} value={family.customValue}>
                          {family.name} (value {family.customValue})
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="tilemap-field">
                    <span>Family name</span>
                    <input
                      type="text"
                      aria-label="Family name"
                      value={famName}
                      onChange={(event) => setFamName(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Custom value</span>
                    <input
                      type="number"
                      aria-label="Family custom value"
                      value={famValue}
                      onChange={(event) => setFamValue(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Match mode</span>
                    <select
                      className="tilemap-mode-select"
                      aria-label="Family match mode"
                      value={famMode}
                      onChange={(event) => setFamMode(event.target.value)}
                      disabled={busy || familyValue < 0}
                    >
                      <option value="Dir4">Dir4 (16 slots)</option>
                      <option value="Dir8">Dir8 (47 slots)</option>
                      <option value="Dual">Dual grid (16 slots)</option>
                    </select>
                  </label>
                </div>
                <div className="tilemap-row">
                  <label className="tilemap-field">
                    <span>Template X</span>
                    <input
                      type="number"
                      min="0"
                      aria-label="Template X"
                      value={famTx}
                      onChange={(event) => setFamTx(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Template Y</span>
                    <input
                      type="number"
                      min="0"
                      aria-label="Template Y"
                      value={famTy}
                      onChange={(event) => setFamTy(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Template columns</span>
                    <input
                      type="number"
                      min="1"
                      aria-label="Template columns"
                      value={famTc}
                      onChange={(event) => setFamTc(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Template rows</span>
                    <input
                      type="number"
                      min="1"
                      aria-label="Template rows"
                      value={famTr}
                      onChange={(event) => setFamTr(event.target.value)}
                      disabled={busy || familyValue < 0}
                    />
                  </label>
                  <button
                    type="button"
                    aria-label="Pick template region"
                    aria-pressed={pickMode === 'region'}
                    onClick={() => {
                      setPickMode(pickMode === 'region' ? null : 'region');
                      setRegionAnchor(null);
                    }}
                    disabled={busy || familyValue < 0}
                  >
                    {pickMode === 'region'
                      ? (regionAnchor === null ? 'Pick region: click first corner' : 'Pick region: click opposite corner')
                      : 'Pick template region'}
                  </button>
                  <button type="button" aria-label="Update family" onClick={updateFamily} disabled={busy || familyValue < 0}>
                    Update family
                  </button>
                  <button type="button" className="tilemap-danger" aria-label="Remove family" onClick={removeFamily} disabled={busy || familyValue < 0}>
                    Remove family
                  </button>
                </div>

                <div className="tilemap-row">
                  <span className="tilemap-status">New family:</span>
                  <label className="tilemap-field">
                    <span>Name</span>
                    <input
                      type="text"
                      aria-label="New family name"
                      value={newFamName}
                      onChange={(event) => setNewFamName(event.target.value)}
                      disabled={busy}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Custom value</span>
                    <input
                      type="number"
                      aria-label="New family custom value"
                      value={newFamValue}
                      onChange={(event) => setNewFamValue(event.target.value)}
                      disabled={busy}
                    />
                  </label>
                  <label className="tilemap-field">
                    <span>Match mode</span>
                    <select
                      className="tilemap-new-family-mode"
                      aria-label="New family match mode"
                      value={newFamMode}
                      onChange={(event) => setNewFamMode(event.target.value)}
                      disabled={busy}
                    >
                      <option value="Dir4">Dir4</option>
                      <option value="Dir8">Dir8</option>
                      <option value="Dual">Dual</option>
                    </select>
                  </label>
                  <button type="button" aria-label="Add family" onClick={addFamily} disabled={busy || !newFamName}>
                    Add family
                  </button>
                </div>

                {selectedFamily && (
                  <div aria-label="Ruleset overrides">
                    <span className="tilemap-status">
                      Overrides (exact neighbor mask → sheet tile; {selectedFamily.matchMode === 'Dual' ? 'N/E/S/W are the logical corners TL/TR/BL/BR' : 'per-direction'})
                    </span>
                    <div className="tilemap-row">
                      {[
                        { label: selectedFamily.matchMode === 'Dual' ? 'TL' : 'N', checked: ovN, set: setOvN },
                        { label: selectedFamily.matchMode === 'Dual' ? 'TR' : 'E', checked: ovE, set: setOvE },
                        { label: selectedFamily.matchMode === 'Dual' ? 'BL' : 'S', checked: ovS, set: setOvS },
                        { label: selectedFamily.matchMode === 'Dual' ? 'BR' : 'W', checked: ovW, set: setOvW },
                      ].map((edge) => (
                        <label key={edge.label} className="tilemap-field tilemap-field-inline">
                          <input
                            type="checkbox"
                            aria-label={`Override ${edge.label}`}
                            checked={edge.checked}
                            onChange={(event) => edge.set(event.target.checked)}
                            disabled={busy}
                          />
                          <span>{edge.label}</span>
                        </label>
                      ))}
                      {selectedFamily.matchMode === 'Dir8' && (
                        [
                          { label: 'NE', checked: ovNE, set: setOvNE, allowed: ovN && ovE },
                          { label: 'SE', checked: ovSE, set: setOvSE, allowed: ovS && ovE },
                          { label: 'SW', checked: ovSW, set: setOvSW, allowed: ovS && ovW },
                          { label: 'NW', checked: ovNW, set: setOvNW, allowed: ovN && ovW },
                        ].map((corner) => (
                          <label key={corner.label} className="tilemap-field tilemap-field-inline">
                            <input
                              type="checkbox"
                              aria-label={`Override corner ${corner.label}`}
                              checked={corner.checked && corner.allowed}
                              disabled={busy || !corner.allowed}
                              onChange={(event) => corner.set(event.target.checked)}
                            />
                            <span>{corner.label}</span>
                          </label>
                        ))
                      )}
                      <label className="tilemap-field">
                        <span>Sheet tile</span>
                        <input
                          type="number"
                          min="0"
                          aria-label="Override sheet tile"
                          value={ovTile}
                          onChange={(event) => setOvTile(event.target.value)}
                          disabled={busy}
                        />
                      </label>
                      <button type="button" aria-label="Set override" onClick={setOverride} disabled={busy}>
                        Set override
                      </button>
                    </div>
                    {selectedFamily.matchMode === 'Dir8' && (
                      <span className="tilemap-status" role="note">
                        A corner only counts when both of its adjacent edges are set (standard blob rule); invalid corner
                        boxes are disabled so the mask always matches Engine's canonical resolution.
                      </span>
                    )}
                    <div className="tilemap-row">
                      {selectedFamily.overrides.map((overrideRow) => (
                        <span key={overrideRow.neighborMask} className="tilemap-chip">
                          mask {overrideRow.neighborMask} ({slotLabel(selectedFamily.matchMode, overrideRow.neighborMask)}) →
                          tile {overrideRow.sheetTileIndex}
                          <button
                            type="button"
                            className="tilemap-danger"
                            aria-label={`Remove override mask ${overrideRow.neighborMask}`}
                            onClick={() => removeOverride(overrideRow.neighborMask)}
                            disabled={busy}
                          >
                            ✕
                          </button>
                        </span>
                      ))}
                    </div>

                    <span className="tilemap-status">Random variants (weighted)</span>
                    <div className="tilemap-row">
                      <label className="tilemap-field">
                        <span>Variant tile</span>
                        <input
                          type="number"
                          min="0"
                          aria-label="Variant sheet tile"
                          value={varTile}
                          onChange={(event) => setVarTile(event.target.value)}
                          disabled={busy}
                        />
                      </label>
                      <label className="tilemap-field">
                        <span>Weight</span>
                        <input
                          type="number"
                          min="1"
                          aria-label="Variant weight"
                          value={varWeight}
                          onChange={(event) => setVarWeight(event.target.value)}
                          disabled={busy}
                        />
                      </label>
                      <button type="button" aria-label="Set variant" onClick={setVariant} disabled={busy}>
                        Set variant
                      </button>
                      <button
                        type="button"
                        aria-label="Pick variant tile"
                        aria-pressed={pickMode === 'variant'}
                        onClick={() => setPickMode(pickMode === 'variant' ? null : 'variant')}
                        disabled={busy || familyValue < 0}
                      >
                        {pickMode === 'variant' ? 'Pick variant: click a sheet tile' : 'Pick variant on sheet'}
                      </button>
                    </div>
                    <div className="tilemap-row">
                      {selectedFamily.variants.map((variant) => (
                        <span key={variant.sheetTileIndex} className="tilemap-chip">
                          tile {variant.sheetTileIndex} ×{variant.weight}
                          <button
                            type="button"
                            className="tilemap-danger"
                            aria-label={`Remove variant tile ${variant.sheetTileIndex}`}
                            onClick={() => removeVariant(variant.sheetTileIndex)}
                            disabled={busy}
                          >
                            ✕
                          </button>
                        </span>
                      ))}
                    </div>

                    <div aria-label="Slot preview" className="tilemap-slot-preview">
                      <span className="tilemap-status">
                        Slot preview ({selectedFamily.matchMode}, template {selectedFamily.templateColumns}
                        ×{selectedFamily.templateRows} at {selectedFamily.templateX},{selectedFamily.templateY})
                      </span>
                      <div className="tilemap-row tilemap-slot-cells">
                        {previewSlots(selectedFamily.matchMode).map(({ slot }) => {
                          const index = slotSheetIndex(selectedFamily, slot, sheetColumns);
                          const valid = index >= 0 && index < sheetColumns * sheetRows;
                          const drawsNothing = selectedFamily.matchMode === 'Dual' && slot === 0;
                          return (
                            <span
                              key={slot}
                              aria-label={`Slot ${slot} preview`}
                              title={`slot ${slot}: ${slotLabel(selectedFamily.matchMode, slot)}${drawsNothing ? ' (draws nothing)' : ''}`}
                              className="tilemap-slot-cell"
                              style={{
                                ...(sprBound ? sheetCellBox(22) : null),
                                backgroundImage: textureImage,
                                ...sheetCellSlice(index, 22),
                                opacity: valid && !drawsNothing ? 1 : 0.25,
                              }}
                            />
                          );
                        })}
                      </div>
                    </div>
                  </div>
                )}
              </div>
            </div>
          )}
        </div>
      </div>



      {error && (
        <div className="tilemap-error" role="alert">
          {error}
        </div>
      )}
    </section>
  );
}
