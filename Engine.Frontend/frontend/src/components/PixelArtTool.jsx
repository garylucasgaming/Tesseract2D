import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['pixelart.create', 'pixelart.save', 'pixelart.exportPng']);

const TRANSPARENT_TOKEN = '.';
const MAX_DIMENSION = 512;
const MAX_CELL_COUNT = 512;
const MIN_ZOOM = 1;
const MAX_ZOOM = 32;
const DEFAULT_ZOOM = 8;
const DEFAULT_TILEMAP_COLS = 8;
const DEFAULT_TILEMAP_ROWS = 8;
// The 1px pixel grid overlay is drawn per screen pixel and turns into mush
// below this effective zoom; it auto-hides instead.
const GRID_AUTO_HIDE_ZOOM = 4;

const TOOL_ITEMS = [
  { id: 'pencil', label: 'Pencil (B)' },
  { id: 'eraser', label: 'Eraser (E)' },
  { id: 'eyedropper', label: 'Eyedropper (I)' },
  { id: 'fill', label: 'Flood Fill (G)' },
  { id: 'line', label: 'Line (L)' },
  { id: 'rect', label: 'Rect (U)' },
  { id: 'select', label: 'Rect Selection (S)' },
];

const TOOL_SHORTCUTS = {
  b: 'pencil',
  e: 'eraser',
  i: 'eyedropper',
  g: 'fill',
  l: 'line',
  u: 'rect',
  s: 'select',
};

// Token alphabet for auto-assigning new palette colors; '.' stays reserved
// for transparent. Multi-character tokens are never generated.
const PALETTE_ALPHABET = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789#+*@-=~&%$!?';

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

// ---- Resizable layout ------------------------------------------------------

const MIN_RAIL_WIDTH = 64;
const MIN_RIGHT_WIDTH = 260;
const MIN_CENTER_WIDTH = 320;
const MAX_RAIL_WIDTH = 420;
const MAX_RIGHT_WIDTH = 640;
// Two 10px splitter tracks + four 10px grid gaps between the five columns.
const SPLIT_FIXED_PX = 60;
const RAIL_WIDTH_KEY = 'pixelart.railWidth';
const RIGHT_WIDTH_KEY = 'pixelart.rightWidth';

// Reads a persisted splitter width; falls back to the default when storage is
// unavailable or the value is out of range.
function readSplitWidth(key, fallback, min, max) {
  if (typeof window === 'undefined') return fallback;
  const stored = Number(window.localStorage?.getItem?.(key));
  return Number.isFinite(stored) && stored > 0
    ? clamp(Math.round(stored), min, max)
    : fallback;
}

function transparentRows(width, height) {
  return Array.from({ length: Math.max(0, height) }, () => TRANSPARENT_TOKEN.repeat(Math.max(0, width)));
}

function normalizeTile(raw) {
  return {
    id: String(raw?.id ?? '').trim(),
    // null-preserving: a tile that never declared `size` must round-trip
    // without one; the backend defaults it to cell_size.
    size: Array.isArray(raw?.size) && raw.size.length === 2 ? raw.size.slice() : null,
    rows: Array.isArray(raw?.rows) ? raw.rows.slice() : [],
  };
}

function normalizeTilemap(raw) {
  if (!raw || typeof raw !== 'object') return null;
  return {
    cols: Math.max(0, Math.floor(Number(raw?.cols) || 0)),
    rows: Math.max(0, Math.floor(Number(raw?.rows) || 0)),
    cells: Array.isArray(raw?.cells) ? raw.cells.map((cell) => ({
      x: Math.floor(Number(cell?.x) || 0),
      y: Math.floor(Number(cell?.y) || 0),
      tile: String(cell?.tile ?? ''),
      flipX: Boolean(cell?.flipX),
      flipY: Boolean(cell?.flipY),
      // Keep the loaded value untouched (even invalid) so the backend
      // validator can report it; the editor's brush state is always 0..3.
      rot90: Math.floor(Number(cell?.rot90) || 0),
    })) : [],
  };
}

function normalizeDocument(raw) {
  return {
    format: raw?.format || 'pixelgrid.v1',
    name: raw?.name || '',
    cellSize: Array.isArray(raw?.cellSize) && raw.cellSize.length === 2 ? raw.cellSize : [16, 16],
    gridSize: Array.isArray(raw?.gridSize) && raw.gridSize.length === 2 ? raw.gridSize : null,
    palette: raw?.palette && typeof raw.palette === 'object' ? { ...raw.palette } : { [TRANSPARENT_TOKEN]: null },
    // null-preserving: a doc that never declared tiles/tilemap/animations must
    // round-trip without gaining empty YAML keys.
    tiles: Array.isArray(raw?.tiles) ? raw.tiles.map(normalizeTile) : null,
    tilemap: normalizeTilemap(raw?.tilemap),
    animations: raw?.animations || null,
    cells: Array.isArray(raw?.cells)
      ? raw.cells.map((cell) => ({
        id: Number(cell?.id) || 0,
        rows: Array.isArray(cell?.rows) ? cell.rows.slice() : [],
      }))
      : [],
  };
}

function withCellRows(doc, cellIndex, rows) {
  if (!doc || cellIndex < 0 || cellIndex >= doc.cells.length) return doc;
  return {
    ...doc,
    cells: doc.cells.map((cell, index) => (index === cellIndex ? { ...cell, rows } : cell)),
  };
}

function withTileRows(doc, tileId, rows) {
  if (!doc || !tileId) return doc;
  return {
    ...doc,
    tiles: (doc.tiles || []).map((tile) => (tile.id === tileId ? { ...tile, rows } : tile)),
  };
}

// A tile's pixel size; null/absent `size` defaults to cell_size (as the
// backend's renderer does).
function tileSizeOf(tile, cellWidth, cellHeight) {
  const size = Array.isArray(tile?.size) && tile.size.length === 2 ? tile.size : null;
  return [size ? size[0] : cellWidth, size ? size[1] : cellHeight];
}

function rotateRows90Clockwise(rows) {
  const height = rows.length;
  const width = rows[0]?.length || 0;
  const rotated = Array.from({ length: width }, () => new Array(height).fill(TRANSPARENT_TOKEN));
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      rotated[x][height - 1 - y] = rows[y][x];
    }
  }
  return rotated.map((chars) => chars.join(''));
}

// Client-side mirror of PixelGridRenderer.Transform: flips happen in tile
// space, then rot90 clockwise quarter turns; odd rotations swap width/height.
function transformTileRows(rows, width, height, flipX, flipY, rot90) {
  let next = rows.slice();
  let w = width;
  let h = height;
  if (flipX) next = next.map((row) => row.split('').reverse().join(''));
  if (flipY) next = next.slice().reverse();
  const turns = ((rot90 % 4) + 4) % 4;
  for (let turn = 0; turn < turns; turn++) {
    next = rotateRows90Clockwise(next);
    [w, h] = [h, w];
  }
  return { rows: next, width: w, height: h };
}

// Replaces (or removes, placement = null) the placement at one tilemap cell;
// placements are keyed by (x, y).
function setTilePlacement(tilemap, x, y, placement) {
  if (!tilemap) return tilemap;
  const cells = (tilemap.cells || []).filter((cell) => !(cell.x === x && cell.y === y));
  if (placement) cells.push(placement);
  return { ...tilemap, cells };
}

function uniqueTileId(tiles, base) {
  const clean = String(base || 'tile').trim() || 'tile';
  const taken = new Set((tiles || []).map((tile) => tile.id));
  if (!taken.has(clean)) return clean;
  let index = 2;
  while (taken.has(`${clean}_${index}`)) index += 1;
  return `${clean}_${index}`;
}

function tokenAt(rows, x, y) {
  const line = rows[y];
  if (!line) return TRANSPARENT_TOKEN;
  return line.charAt(x) || TRANSPARENT_TOKEN;
}

function setToken(rows, x, y, token) {
  if (y < 0 || y >= rows.length) return rows;
  const line = rows[y];
  if (x < 0 || x >= line.length) return rows;
  return rows.map((row, index) => (index === y ? row.slice(0, x) + token + row.slice(x + 1) : row));
}

function linePoints(x0, y0, x1, y1) {
  // Bresenham; inclusive of both endpoints.
  const points = [];
  let x = x0;
  let y = y0;
  const dx = Math.abs(x1 - x0);
  const dy = Math.abs(y1 - y0);
  const stepX = x0 < x1 ? 1 : -1;
  const stepY = y0 < y1 ? 1 : -1;
  let error = dx - dy;
  for (;;) {
    points.push([x, y]);
    if (x === x1 && y === y1) break;
    const doubled = 2 * error;
    if (doubled > -dy) {
      error -= dy;
      x += stepX;
    }
    if (doubled < dx) {
      error += dx;
      y += stepY;
    }
  }
  return points;
}

function shapePoints(kind, x0, y0, x1, y1, filled) {
  const left = Math.min(x0, x1);
  const right = Math.max(x0, x1);
  const top = Math.min(y0, y1);
  const bottom = Math.max(y0, y1);
  if (kind === 'line') return linePoints(x0, y0, x1, y1);
  if (!filled) {
    const points = [];
    for (let x = left; x <= right; x++) {
      points.push([x, top], [x, bottom]);
    }
    for (let y = top + 1; y <= bottom - 1; y++) {
      points.push([left, y], [right, y]);
    }
    return points;
  }
  const points = [];
  for (let y = top; y <= bottom; y++) {
    for (let x = left; x <= right; x++) {
      points.push([x, y]);
    }
  }
  return points;
}

function floodFill(rows, x, y, token) {
  const height = rows.length;
  if (height === 0) return rows;
  const width = rows[0]?.length || 0;
  if (width === 0) return rows;
  if (x < 0 || y < 0 || x >= width || y >= height) return rows;
  const target = tokenAt(rows, x, y);
  if (target === token) return rows;

  const visited = new Uint8Array(width * height);
  const stack = [[x, y]];
  visited[y * width + x] = 1;
  let next = rows;
  while (stack.length > 0) {
    const [cx, cy] = stack.pop();
    next = setToken(next, cx, cy, token);
    const neighbors = [[cx - 1, cy], [cx + 1, cy], [cx, cy - 1], [cx, cy + 1]];
    for (const [nx, ny] of neighbors) {
      if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
      const key = ny * width + nx;
      if (visited[key]) continue;
      if (tokenAt(rows, nx, ny) !== target) continue;
      visited[key] = 1;
      stack.push([nx, ny]);
    }
  }
  return next;
}

// Pixel-perfect stroke cleanup: removes a stroke pixel whose two neighbours
// inside the stroke are opposite diagonal corners (a redundant "L" corner),
// restoring the token that was under it before the stroke began.
function pixelPerfectCleanup(rows, before, points) {
  let next = rows;
  for (let index = 1; index < points.length - 1; index++) {
    const [px, py] = points[index];
    const [ax, ay] = points[index - 1];
    const [bx, by] = points[index + 1];
    const dxA = ax - px;
    const dyA = ay - py;
    const dxB = bx - px;
    const dyB = by - py;
    const isDiagonalCorner = dxA !== 0 && dyA !== 0 && dxA === -dxB && dyA === -dyB;
    if (!isDiagonalCorner) continue;
    next = setToken(next, px, py, tokenAt(before, px, py));
  }
  return next;
}

function normalizedRect(x0, y0, x1, y1, width, height) {
  const x = clamp(Math.min(x0, x1), 0, Math.max(0, width - 1));
  const y = clamp(Math.min(y0, y1), 0, Math.max(0, height - 1));
  const w = clamp(Math.max(x0, x1) - x + 1, 1, Math.max(1, width - x));
  const h = clamp(Math.max(y0, y1) - y + 1, 1, Math.max(1, height - y));
  return { x, y, w, h };
}

function rectsOverlap(rect, x, y) {
  return rect && x >= rect.x && x < rect.x + rect.w && y >= rect.y && y < rect.y + rect.h;
}

function regionTokens(rows, rect) {
  return Array.from({ length: rect.h }, (_, y) =>
    Array.from({ length: rect.w }, (_, x) => tokenAt(rows, rect.x + x, rect.y + y)));
}

function clearRegion(rows, rect) {
  let next = rows;
  for (let y = rect.y; y < rect.y + rect.h; y++) {
    for (let x = rect.x; x < rect.x + rect.w; x++) {
      next = setToken(next, x, y, TRANSPARENT_TOKEN);
    }
  }
  return next;
}

function stampTokens(rows, tokens, offsetX, offsetY) {
  let next = rows;
  for (let y = 0; y < tokens.length; y++) {
    for (let x = 0; x < tokens[y].length; x++) {
      if (offsetY + y < 0 || offsetY + y >= rows.length) continue;
      if (offsetX + x < 0 || offsetX + x >= (rows[offsetY + y]?.length || 0)) continue;
      next = setToken(next, offsetX + x, offsetY + y, tokens[y][x]);
    }
  }
  return next;
}

function flipTokens(tokens, axis) {
  if (axis === 'h') return tokens.map((row) => row.slice().reverse());
  return tokens.slice().reverse();
}

function rotateTokens(tokens) {
  // 90° clockwise: a W×H block becomes an H×W block.
  const height = tokens.length;
  const width = tokens[0]?.length || 0;
  const rotated = Array.from({ length: width }, () => new Array(height).fill(TRANSPARENT_TOKEN));
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      rotated[x][height - 1 - y] = tokens[y][x];
    }
  }
  return rotated;
}

function freePaletteToken(palette) {
  for (const character of PALETTE_ALPHABET) {
    if (!(character in palette)) return character;
  }
  return null;
}

function freePaletteTokenFromUsed(used) {
  for (const character of PALETTE_ALPHABET) {
    if (!used.has(character)) return character;
  }
  return null;
}

// ---- Palette import/export (Lospec-style) ----------------------------------

// Accepts '#RRGGBB' or 'RRGGBB' and returns the canonical '#RRGGBB' form,
// else null (mirrors PixelArtPaletteIO.TryNormalizeHex).
function normalizeHexColor(raw) {
  let candidate = (raw || '').trim();
  if (candidate.startsWith('#')) candidate = candidate.slice(1);
  if (!/^[0-9a-fA-F]{6}$/.test(candidate)) return null;
  return `#${candidate.toUpperCase()}`;
}

// Lospec .hex: one hex per line with '#' comments; a leading '#' that carries
// no hex token is a comment, anything else is an error.
function parseHexRows(text) {
  const colors = [];
  for (const rawLine of text.split('\n')) {
    const line = rawLine.trim();
    if (!line) continue;
    const token = line.split(/[\s\t]+/)[0];
    const hex = normalizeHexColor(token);
    if (hex) {
      if (!colors.includes(hex)) colors.push(hex);
      continue;
    }
    if (line.startsWith('#')) continue;
    throw new Error(`Palette line '${line}' is not a #RRGGBB hex value or # comment.`);
  }
  if (colors.length === 0) throw new Error('The hex palette contains no colors.');
  return colors;
}

// GIMP .gpl / JASC .pal rows: 'R G B' channels (optionally a name after a tab).
function parseChannelRows(lines) {
  const colors = [];
  for (const rawLine of lines) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#')) continue;
    const channels = line.split(/\s+/);
    const values = channels.slice(0, 3).map((part) => (/^\d{1,3}$/.test(part) ? Number(part) : -1));
    if (values.length < 3 || values.some((value) => value < 0 || value > 255)) {
      throw new Error(`Palette line '${line}' is not a valid 'R G B' channel row.`);
    }
    const hex = `#${values.map((value) => value.toString(16).padStart(2, '0')).join('').toUpperCase()}`;
    if (!colors.includes(hex)) colors.push(hex);
  }
  if (colors.length === 0) throw new Error('The palette contains no colors.');
  return colors;
}

// { "colors": ["#hex", ...] } (or Lospec's palette-list payload).
function parsePaletteJson(text) {
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch {
    throw new Error('Palette JSON could not be parsed.');
  }
  const list = parsed && Array.isArray(parsed.colors) ? parsed.colors : null;
  if (!list) throw new Error("Palette JSON must be an object with a 'colors' array.");
  const colors = [];
  for (const entry of list) {
    const raw = typeof entry === 'string'
      ? entry
      : (entry && typeof entry === 'object' && typeof entry.hex === 'string' ? entry.hex : null);
    if (!raw) continue;
    const hex = normalizeHexColor(raw);
    if (!hex) throw new Error(`Palette color '${raw}' is not a #RRGGBB or RRGGBB hex value.`);
    if (!colors.includes(hex)) colors.push(hex);
  }
  if (colors.length === 0) throw new Error('The palette JSON contains no colors.');
  return colors;
}

// Client-side palette text parse (same accepted formats as the backend).
function parsePaletteText(text) {
  const trimmed = (text || '').replace(/^\uFEFF/, '').trim();
  if (/^GIMP Palette/i.test(trimmed)) return parseChannelRows(trimmed.split('\n').slice(1));
  if (/^JASC-PAL/i.test(trimmed)) return parseChannelRows(trimmed.split('\n').slice(1));
  if (trimmed.startsWith('{')) return parsePaletteJson(trimmed);
  return parseHexRows(trimmed);
}

// ---- Batch 2: sheet-canvas model ------------------------------------------

// Stitches the per-cell token grids (cell ids are row-major over `cols`
// columns) into one sheet-space token 2D array. Every cells-mode tool runs on
// this stitched surface, so strokes, fills and shapes cross cell boundaries
// naturally.
function stitchSheet(cells, cols, cellWidth, cellHeight) {
  const count = cells.length;
  if (count === 0 || cols <= 0 || cellWidth <= 0 || cellHeight <= 0) return null;
  const rowCount = Math.ceil(count / cols);
  const rows = transparentRows(cols * cellWidth, rowCount * cellHeight);
  for (const cell of cells) {
    const col = cell.id % cols;
    const row = Math.floor(cell.id / cols);
    for (let y = 0; y < cellHeight; y++) {
      const source = cell.rows[y] || '';
      if (!source) continue;
      const line = rows[row * cellHeight + y];
      let stitched = line.slice(0, col * cellWidth);
      for (let x = 0; x < cellWidth; x++) stitched += source.charAt(x) || TRANSPARENT_TOKEN;
      rows[row * cellHeight + y] = stitched + line.slice(col * cellWidth + cellWidth);
    }
  }
  return { rows, rowCount };
}

// One cell's token rows lifted back out of a stitched sheet array.
function extractCellRows(rows, id, cols, cellWidth, cellHeight) {
  const col = id % cols;
  const row = Math.floor(id / cols);
  const out = new Array(cellHeight);
  for (let y = 0; y < cellHeight; y++) {
    const line = rows[row * cellHeight + y] || '';
    out[y] = line.slice(col * cellWidth, col * cellWidth + cellWidth)
      .padEnd(cellWidth, TRANSPARENT_TOKEN);
  }
  return out;
}

// Per-cell before/after snapshots for one sheet-space edit; only cells whose
// tokens actually changed get an entry, keeping the coalesced undo entry small.
function sheetUndoCells(beforeRows, afterRows, cols, cellWidth, cellHeight, cellCount) {
  const cells = [];
  for (let id = 0; id < cellCount; id++) {
    const before = extractCellRows(beforeRows, id, cols, cellWidth, cellHeight);
    const after = extractCellRows(afterRows, id, cols, cellWidth, cellHeight);
    if (before.some((line, y) => line !== after[y])) cells.push({ id, before, after });
  }
  return cells;
}

function sanitizeExportName(name) {
  const cleaned = String(name || '').trim().replace(/[\\/:*?"<>|]/g, '_');
  return cleaned || 'PixelArt';
}

function defaultExportTarget(name) {
  return `Content/Assets/Textures/${sanitizeExportName(name)}.png`;
}

function cellExportTarget(target, cellId) {
  const dot = target.lastIndexOf('.');
  if (dot > 0) return `${target.slice(0, dot)}_c${cellId}${target.slice(dot)}`;
  return `${target}_c${cellId}.png`;
}

// Off-DOM nearest-neighbor render of one cell's token grid; used for the cell
// selector thumbnails and the always-visible 1:1 preview pane.
function renderGridDataUrl(rows, width, height, palette) {
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, width);
  canvas.height = Math.max(1, height);
  const ctx = canvas.getContext('2d');
  if (!ctx) return '';
  for (let y = 0; y < canvas.height; y++) {
    for (let x = 0; x < canvas.width; x++) {
      const hex = palette?.[tokenAt(rows, x, y)];
      if (!hex) continue;
      ctx.fillStyle = hex;
      ctx.fillRect(x, y, 1, 1);
    }
  }
  return canvas.toDataURL('image/png');
}

// Off-DOM composite of the whole tilemap (flips/rot90 applied per placement),
// used for the tilemap-mode 1:1 preview pane.
function renderTilemapDataUrl(doc, cellWidth, cellHeight) {
  const tilemap = doc?.tilemap;
  if (!tilemap || cellWidth <= 0 || cellHeight <= 0) return null;
  const width = tilemap.cols * cellWidth;
  const height = tilemap.rows * cellHeight;
  if (width <= 0 || height <= 0) return null;
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const ctx = canvas.getContext('2d');
  if (!ctx) return null;
  const tiles = new Map((doc.tiles || []).map((tile) => [tile.id, tile]));
  for (const placement of tilemap.cells || []) {
    const tile = tiles.get(placement.tile);
    if (!tile) continue;
    const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
    const transformed = transformTileRows(tile.rows, tileWidth, tileHeight, placement.flipX, placement.flipY, placement.rot90);
    for (let y = 0; y < transformed.height; y++) {
      for (let x = 0; x < transformed.width; x++) {
        const hex = doc.palette?.[tokenAt(transformed.rows, x, y)];
        if (!hex) continue;
        ctx.fillStyle = hex;
        ctx.fillRect(placement.x * cellWidth + x, placement.y * cellHeight + y, 1, 1);
      }
    }
  }
  return canvas.toDataURL('image/png');
}

// ---- Phase 4: cell animations --------------------------------------------

// Expands a clip definition to its ordered frame cell ids — the client-side
// mirror of PixelGridRenderer.ExpandAnimation: range [start, end] inclusive
// OR an explicit frame id list.
function expandAnimationFrames(clip) {
  const range = Array.isArray(clip?.range) ? clip.range : null;
  if (range && range.length === 2
    && Number.isFinite(range[0]) && Number.isFinite(range[1])) {
    const ids = [];
    for (let id = Math.min(range[0], range[1]); id <= Math.max(range[0], range[1]); id++) {
      ids.push(id);
    }
    return ids;
  }
  const frames = Array.isArray(clip?.frames) ? clip.frames : [];
  return frames.every((id) => Number.isFinite(id)) ? frames.slice() : [];
}

// A clip's frames-per-second, always an integer for the UI (slider, number
// input and playback are strictly integer fps). A frame_ms declaration
// converts once on edit: 1000 / frame_ms rounded to a whole fps.
function clipFps(clip) {
  const fps = Number(clip?.fps);
  if (Number.isFinite(fps) && fps > 0) return Math.max(1, Math.round(fps));
  const frameMs = Number(clip?.frameMs);
  if (Number.isFinite(frameMs) && frameMs > 0) {
    return Math.max(1, Math.round(1000 / frameMs));
  }
  return 8;
}

// True when the frame list can round-trip into a range [first, last] without
// losing order or duplicates: every frame is exactly the previous id + 1.
function framesAreContiguous(frames) {
  if (!Array.isArray(frames) || frames.length === 0) return false;
  for (let index = 1; index < frames.length; index++) {
    if (frames[index] !== frames[index - 1] + 1) return false;
  }
  return true;
}

// Animations map swap, null-preserving like the tiles/tilemap normalization:
// a map that ends up empty stores null so a doc never gains an empty
// `animations:` YAML key.
function withAnimations(doc, animations) {
  const map = animations && typeof animations === 'object' ? animations : {};
  return { ...doc, animations: Object.keys(map).length > 0 ? map : null };
}

const LOOP_MODES = ['loop', 'ping_pong', 'once'];

function describeValidationError(item) {
  const parts = [];
  if (item?.cellId !== null && item?.cellId !== undefined) parts.push(`cell ${item.cellId}`);
  if (item?.tileId) parts.push(`tile ${item.tileId}`);
  if (item?.rowIndex !== null && item?.rowIndex !== undefined) parts.push(`row ${item.rowIndex}`);
  if (item?.colIndex !== null && item?.colIndex !== undefined) parts.push(`col ${item.colIndex}`);
  const location = parts.length > 0 ? ` (${parts.join(', ')})` : '';
  return `${item?.path || 'document'}${location}: ${item?.message || 'unknown error'}`;
}

export default function PixelArtTool() {
  const [docs, setDocs] = useState([]);
  const [docPath, setDocPath] = useState('');
  const [doc, setDoc] = useState(null);
  const [validationErrors, setValidationErrors] = useState([]);
  const [activeCellIndex, setActiveCellIndex] = useState(0);
  const [activeToken, setActiveToken] = useState(TRANSPARENT_TOKEN);
  const [tool, setTool] = useState('pencil');
  const [pixelPerfect, setPixelPerfect] = useState(false);
  const [rectFilled, setRectFilled] = useState(false);
  const [showGrid, setShowGrid] = useState(true);
  // Batch 2: cell boundary grid — its own toggle, on by default; `showGrid`
  // stays the per-pixel 1px overlay that auto-hides at low zoom.
  const [showCellGrid, setShowCellGrid] = useState(true);
  const [zoom, setZoom] = useState(DEFAULT_ZOOM);
  const [selection, setSelection] = useState(null);
  const [shapePreview, setShapePreview] = useState(null);
  const [undoStack, setUndoStack] = useState([]);
  const [redoStack, setRedoStack] = useState([]);
  const [busy, setBusy] = useState(false);
  const [dirty, setDirty] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const [cursorPixel, setCursorPixel] = useState(null);
  const [newFormOpen, setNewFormOpen] = useState(false);
  const [newName, setNewName] = useState('NewPixelArt');
  const [newCellWidth, setNewCellWidth] = useState(16);
  const [newCellHeight, setNewCellHeight] = useState(16);
  const [newCols, setNewCols] = useState(1);
  const [newRows, setNewRows] = useState(1);
  const [exportTarget, setExportTarget] = useState('');
  // Palette rework: staged add flow + live token editing (Phase: batch 1).
  const [paletteStageColor, setPaletteStageColor] = useState('#ff8800');
  const [paletteEditToken, setPaletteEditToken] = useState(null);
  // Lospec-style palette import/export: project files, slug, pasted text, PNG.
  const [projectPalettes, setProjectPalettes] = useState([]);
  const [paletteImportSlug, setPaletteImportSlug] = useState('');
  const [paletteImportPath, setPaletteImportPath] = useState('');
  const [paletteImportPngPath, setPaletteImportPngPath] = useState('');
  const [palettePasteText, setPalettePasteText] = useState('');
  const [paletteExportName, setPaletteExportName] = useState('');
  // Phase 3: tileset & tilemap state.
  const [activeLayerMode, setActiveLayerMode] = useState('cells');
  const [selectedTileId, setSelectedTileId] = useState(null);
  const [tileEditId, setTileEditId] = useState(null);
  const [brushFlipX, setBrushFlipX] = useState(false);
  const [brushFlipY, setBrushFlipY] = useState(false);
  const [brushRot90, setBrushRot90] = useState(0);
  const [selectedPlacement, setSelectedPlacement] = useState(null);
  const [tileDeletePending, setTileDeletePending] = useState(null);
  // Phase 4: cell animations & live preview state.
  const [selectedAnimName, setSelectedAnimName] = useState(null);
  const [animPlaying, setAnimPlaying] = useState(false);
  const [playhead, setPlayhead] = useState({ index: 0, dir: 1 });
  const [playbackFps, setPlaybackFps] = useState(8);
  const [onionSkin, setOnionSkin] = useState(false);
  const [animFormOpen, setAnimFormOpen] = useState(false);
  const [animFormIsNew, setAnimFormIsNew] = useState(true);
  const [animEditName, setAnimEditName] = useState(null);
  const [animFormName, setAnimFormName] = useState('');
  const [animFormMode, setAnimFormMode] = useState('range');
  const [animFormStart, setAnimFormStart] = useState(0);
  const [animFormEnd, setAnimFormEnd] = useState(0);
  const [animFormFrames, setAnimFormFrames] = useState([]);
  const [animFormFps, setAnimFormFps] = useState(8);
  const [animFormLoop, setAnimFormLoop] = useState('loop');
  const [animFormWarning, setAnimFormWarning] = useState('');
  const [animDeletePending, setAnimDeletePending] = useState(null);
  // Resizable layout: splitter-draggable rail/right column widths, persisted
  // in localStorage; pan/zoom on the canvas is never auto-refit on resize.
  const [railWidth, setRailWidth] = useState(
    () => readSplitWidth(RAIL_WIDTH_KEY, 118, MIN_RAIL_WIDTH, MAX_RAIL_WIDTH));
  const [rightWidth, setRightWidth] = useState(
    () => readSplitWidth(RIGHT_WIDTH_KEY, 340, MIN_RIGHT_WIDTH, MAX_RIGHT_WIDTH));
  // Tile stamping (cells mode): the armed tile id stamps its token grid into
  // the clicked cell; Escape/right-click disarms.
  const [stampTileId, setStampTileId] = useState(null);
  // Right-click context menu on the cell strip: { x, y, cellId }.
  const [stripMenu, setStripMenu] = useState(null);
  // Clipboard presence for the COPY/PASTE rail buttons (tokens live in a ref,
  // which survives selection loss but not a page reload).
  const [hasClipboard, setHasClipboard] = useState(false);

  const rootRef = useRef(null);
  const layoutRef = useRef(null);
  const canvasRef = useRef(null);
  const wrapRef = useRef(null);
  const mountedRef = useRef(true);
  const dragRef = useRef(null);
  const spaceRef = useRef(false);
  const clipboardRef = useRef(null);
  const splitDragRef = useRef(null);
  const railWidthRef = useRef(railWidth);
  const rightWidthRef = useRef(rightWidth);
  const zoomRef = useRef(zoom);
  const pendingZoomAnchorRef = useRef(null);
  const prevToolRef = useRef('pencil');
  // Authoritative playhead mirror: the rAF loop steps through the ref so the
  // tick loop can stop a `once` clip without stale state reads.
  const playheadRef = useRef({ index: 0, dir: 1 });

  zoomRef.current = zoom;
  railWidthRef.current = railWidth;
  rightWidthRef.current = rightWidth;

  const cellWidth = doc?.cellSize?.[0] || 0;
  const cellHeight = doc?.cellSize?.[1] || 0;
  const activeCell = doc?.cells?.[activeCellIndex] || null;
  const mapCols = doc?.tilemap?.cols || 0;
  const mapRows = doc?.tilemap?.rows || 0;
  // In tilemap mode the canvas shows the tilemap composite and paints
  // placements; editing a tile overrides both and uses the Phase 2 tools on
  // the tile's token rows.
  const tileEditTile = tileEditId ? (doc?.tiles || []).find((tile) => tile.id === tileEditId) || null : null;
  const tilemapMode = activeLayerMode === 'tilemap' && !tileEditTile;
  // Batch 2: sheet-canvas model — a document IS a sheet canvas sized
  // cellWidth × cols by cellHeight × rows, and cells-mode editing happens on
  // the whole sheet stitched from every cell (row-major over the doc's
  // declared gridSize cols; a doc without one wraps square-ish:
  // cols = ceil(sqrt(cellCount))).
  const cellCount = doc?.cells?.length || 0;
  const declaredCols = doc?.gridSize?.[0] > 0 ? doc.gridSize[0] : 0;
  const sheetCols = declaredCols > 0
    ? declaredCols
    : Math.max(1, Math.ceil(Math.sqrt(cellCount)));
  const sheetStitch = useMemo(
    () => stitchSheet(doc?.cells || [], sheetCols, cellWidth, cellHeight),
    [cellHeight, cellWidth, doc?.cells, sheetCols]);
  const sheetRowCount = sheetStitch?.rowCount || 0;
  const sheetWidth = sheetCols * cellWidth;
  const sheetHeight = sheetRowCount * cellHeight;
  const editingSheet = !tilemapMode && !tileEditTile;
  // Every pixel tool runs on one edit surface: the stitched sheet in cells
  // mode, the tile's token rows in tile-edit mode.
  const editRows = tileEditTile ? tileEditTile.rows : sheetStitch?.rows || null;
  const [editWidth, editHeight] = tileEditTile
    ? tileSizeOf(tileEditTile, cellWidth, cellHeight)
    : [sheetWidth, sheetHeight];

  // ---- Phase 4: derived animation values ----------------------------------
  const animationsMap = doc?.animations && typeof doc.animations === 'object' ? doc.animations : null;
  const animationNames = animationsMap ? Object.keys(animationsMap) : [];
  const selectedAnim = selectedAnimName && animationsMap ? animationsMap[selectedAnimName] || null : null;
  const selectedAnimFrames = useMemo(() => expandAnimationFrames(selectedAnim), [selectedAnim]);
  const selectedAnimLoop = selectedAnim?.loop || 'loop';
  const selectedClipFps = clipFps(selectedAnim);
  const maxCellId = Math.max(0, (doc?.cells.length || 1) - 1);

  // Tile stamping ghost: the armed tile's transformed rows (brush flips/rot90
  // applied) hover over the cell under the cursor. Blocked for tiles whose
  // declared size differs from cell_size.
  const stampGhost = useMemo(() => {
    if (!stampTileId || !editingSheet || !doc || !cursorPixel
      || cellWidth <= 0 || cellHeight <= 0) return null;
    const tile = (doc.tiles || []).find((candidate) => candidate.id === stampTileId);
    if (!tile) return null;
    const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
    if (tileWidth !== cellWidth || tileHeight !== cellHeight) return null;
    const transformed = transformTileRows(tile.rows, tileWidth, tileHeight, brushFlipX, brushFlipY, brushRot90);
    if (transformed.width !== cellWidth || transformed.height !== cellHeight) return null;
    const col = clamp(Math.floor(cursorPixel.x / cellWidth), 0, Math.max(0, sheetCols - 1));
    const row = clamp(Math.floor(cursorPixel.y / cellHeight), 0, Math.max(0, sheetRowCount - 1));
    return {
      rows: transformed.rows,
      originX: col * cellWidth,
      originY: row * cellHeight,
      cellId: row * sheetCols + col,
    };
  }, [brushFlipX, brushFlipY, brushRot90, cellHeight, cellWidth, cursorPixel, doc,
    editingSheet, sheetCols, sheetRowCount, stampTileId]);

  // Animations-panel playback preview: an integer zoom sized to fit a
  // comfortable ~224px pane (160–256px band) with nearest-neighbor scaling.
  const animPreviewZoom = useMemo(
    () => clamp(Math.floor(224 / Math.max(1, cellWidth)), 1, 16),
    [cellWidth]);

  // Batch 2: cells-mode 1:1 preview and onion skin key off the cell currently
  // under the cursor (falls back to cell 0); the strip's selected cell stays
  // the animation-frame target, not an editing surface.
  const previewCellIndex = useMemo(() => {
    if (!doc || doc.cells.length === 0) return -1;
    if (!editingSheet) return activeCellIndex;
    if (!cursorPixel) return 0;
    const col = Math.floor(cursorPixel.x / cellWidth);
    const row = Math.floor(cursorPixel.y / cellHeight);
    const id = clamp(row * sheetCols + col, 0, doc.cells.length - 1);
    const index = doc.cells.findIndex((cell) => cell.id === id);
    return index >= 0 ? index : 0;
  }, [activeCellIndex, cellHeight, cellWidth, cursorPixel, doc, editingSheet, sheetCols]);
  const onionBaseCell = doc?.cells?.[previewCellIndex] || null;

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadDocs();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadDocs is stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const loadDocs = useCallback(async () => {
    setBusy(true);
    try {
      const list = await sendCommand('pixelart.list');
      if (!mountedRef.current) return;
      setDocs(Array.isArray(list?.documents) ? list.documents : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list pixel art documents.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadDocs();
  }, [loadDocs]);

  // Project palette files for the import picker; a failure leaves the picker
  // empty (listing is a convenience, not a precondition).
  const loadPalettes = useCallback(async () => {
    try {
      const list = await sendCommand('pixelart.listPalettes');
      if (mountedRef.current) {
        setProjectPalettes(Array.isArray(list?.palettes) ? list.palettes : []);
      }
    } catch {
      if (mountedRef.current) setProjectPalettes([]);
    }
  }, []);

  useEffect(() => {
    loadPalettes();
  }, [loadPalettes]);

  // Last-action feedback is a transient status segment on the canvas status
  // line; it clears itself after a few seconds.
  useEffect(() => {
    if (!status) return undefined;
    const timer = window.setTimeout(() => {
      if (mountedRef.current) setStatus('');
    }, 6000);
    return () => window.clearTimeout(timer);
  }, [status]);

  // Merges imported hexes into the open document's palette: duplicates are
  // skipped, the transparent token is untouched, and new colors take free
  // ASCII tokens in alphabet order. Never drops existing tokens; the status
  // line reports skipped/no-free-token counts.
  const applyImportedColors = useCallback((importedColors, sourceLabel) => {
    if (!mountedRef.current) return;
    if (!doc) {
      setError('Open a document before importing a palette.');
      return;
    }

    const palette = doc.palette || {};
    const existing = new Set(
      Object.entries(palette)
        .filter(([, hex]) => Boolean(hex))
        .map(([, hex]) => hex.toLowerCase()),
    );
    const importedCount = importedColors.length;
    const fresh = [];
    for (const raw of importedColors) {
      const hex = normalizeHexColor(raw);
      if (!hex || existing.has(hex.toLowerCase())) continue;
      fresh.push(hex);
    }

    const used = new Set(Object.keys(palette));
    const assigned = [];
    let noFreeTokens = 0;
    for (const hex of fresh) {
      const token = freePaletteTokenFromUsed(used);
      if (!token) {
        noFreeTokens += 1;
        continue;
      }
      used.add(token);
      assigned.push([token, hex]);
    }

    if (assigned.length > 0) {
      setDoc((current) => {
        const nextPalette = { ...(current?.palette || {}) };
        for (const [token, hex] of assigned) nextPalette[token] = hex;
        return { ...current, palette: nextPalette };
      });
      setDirty(true);
      setActiveToken(assigned[0][0]);
    }

    const skipped = importedCount - fresh.length;
    setStatus(
      `Imported ${assigned.length} colors (${skipped} skipped, ${noFreeTokens} no free tokens) from ${sourceLabel}.`
      + ' Palette changes are not undoable.');
  }, [doc]);

  const importPalette = useCallback(async (source, sourceLabel) => {
    if (!doc) {
      setError('Open a document before importing a palette.');
      return;
    }
    setBusy(true);
    try {
      const result = await sendCommand('pixelart.importPalette', { source });
      applyImportedColors(
        Array.isArray(result?.colors) ? result.colors : [],
        sourceLabel || result?.source || 'the imported palette');
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to import the palette.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [applyImportedColors, doc]);

  const importFromLospec = useCallback(() => {
    const slug = paletteImportSlug.trim();
    if (!slug) {
      setError('Enter a Lospec palette slug (e.g. sweetie-16) first.');
      return;
    }
    importPalette({ kind: 'lospec', slug }, `Lospec '${slug}'`);
  }, [importPalette, paletteImportSlug]);

  const importFromProjectFile = useCallback(() => {
    const relativePath = paletteImportPath.trim();
    if (!relativePath) {
      setError('Select a project palette file first.');
      return;
    }
    importPalette({ kind: 'file', relativePath }, `'${relativePath}'`);
  }, [importPalette, paletteImportPath]);

  const importFromPng = useCallback(() => {
    const relativePath = paletteImportPngPath.trim();
    if (!relativePath) {
      setError('Enter a project-relative PNG path first.');
      return;
    }
    importPalette({ kind: 'png', relativePath }, `'${relativePath}'`);
  }, [importPalette, paletteImportPngPath]);

  const importFromPaste = useCallback(() => {
    if (!doc) {
      setError('Open a document before importing a palette.');
      return;
    }
    try {
      const colors = parsePaletteText(palettePasteText);
      applyImportedColors(colors, 'the pasted palette');
      setPalettePasteText('');
    } catch (failure) {
      setError(failure?.message || 'The pasted palette could not be parsed.');
    }
  }, [applyImportedColors, doc, palettePasteText]);

  const savePaletteFile = useCallback(async () => {
    if (!doc) {
      setError('Open a document before saving a palette.');
      return;
    }
    const colors = Object.entries(doc.palette || {})
      .filter(([, hex]) => Boolean(hex))
      .map(([, hex]) => hex);
    if (colors.length === 0) {
      setError('The palette has no non-transparent colors to save.');
      return;
    }
    setBusy(true);
    try {
      const result = await sendCommand('pixelart.savePalette', {
        name: paletteExportName.trim() || doc.name,
        colors,
      });
      if (mountedRef.current) {
        setStatus(`Saved palette to ${result?.path || 'the Palettes folder'}.`);
        loadPalettes();
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save the palette.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [doc, loadPalettes, paletteExportName]);

  const adoptDetail = useCallback((detail) => {
    const normalized = normalizeDocument(detail?.document);
    setDocPath(detail?.path || '');
    setDoc(normalized);
    setValidationErrors(Array.isArray(detail?.errors) ? detail.errors : []);
    setActiveCellIndex(normalized.cells.length > 0 ? 0 : -1);
    setSelection(null);
    setShapePreview(null);
    setUndoStack([]);
    setRedoStack([]);
    setDirty(false);
    setExportTarget(defaultExportTarget(normalized.name));
    // Palette export defaults to the document's name.
    setPaletteExportName(normalized.name || '');
    // Phase 3: reset tileset/tilemap editing state for the adopted document.
    setActiveLayerMode('cells');
    setSelectedTileId(null);
    setTileEditId(null);
    setSelectedPlacement(null);
    setTileDeletePending(null);
    setBrushFlipX(false);
    setBrushFlipY(false);
    setBrushRot90(0);
    // Phase 4: reset animation playback/editor state for the adopted document.
    setSelectedAnimName(null);
    setAnimPlaying(false);
    setOnionSkin(false);
    setAnimFormOpen(false);
    setAnimDeletePending(null);
    // Reset stamp mode, the strip context menu and the clipboard flag.
    setStampTileId(null);
    setStripMenu(null);
    setHasClipboard(false);
    const head = { index: 0, dir: 1 };
    playheadRef.current = head;
    setPlayhead(head);
    const firstColor = Object.keys(normalized.palette)
      .find((token) => normalized.palette[token]) || TRANSPARENT_TOKEN;
    setActiveToken(firstColor);
    return normalized;
  }, []);

  const openDoc = useCallback(async (path) => {
    const clean = String(path || '').trim();
    if (!clean) return;
    setError('');
    setBusy(true);
    try {
      const detail = await sendCommand('pixelart.get', { relativePath: clean });
      if (!mountedRef.current) return;
      adoptDetail(detail);
      setStatus(`Opened ${detail?.path || clean}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${clean}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [adoptDetail]);

  const createDoc = useCallback(async () => {
    const name = String(newName || '').trim();
    if (!name) {
      setError('A document name is required.');
      return;
    }
    const cellW = clamp(Math.floor(Number(newCellWidth) || 0), 1, MAX_DIMENSION);
    const cellH = clamp(Math.floor(Number(newCellHeight) || 0), 1, MAX_DIMENSION);
    const cols = clamp(Math.floor(Number(newCols) || 0), 1, MAX_DIMENSION);
    const rows = clamp(Math.floor(Number(newRows) || 0), 1, MAX_DIMENSION);
    if (cols * rows > MAX_CELL_COUNT) {
      setError(`A new document can hold at most ${MAX_CELL_COUNT} cells; lower the cols/rows counts.`);
      return;
    }
    setError('');
    setBusy(true);
    try {
      const detail = await sendCommand('pixelart.create', {
        name,
        cellWidth: cellW,
        cellHeight: cellH,
        cols,
        rows,
      });
      if (!mountedRef.current) return;
      adoptDetail(detail);
      setNewFormOpen(false);
      setStatus(`Created ${detail?.path || name}`);
      await loadDocs();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to create the document.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [adoptDetail, loadDocs, newCellHeight, newCellWidth, newCols, newName, newRows]);

  const pushUndo = useCallback((entry) => {
    setUndoStack((stack) => [...stack.slice(-199), entry]);
    setRedoStack([]);
    setDirty(true);
  }, []);

  // History entries: `{ cellId, before, after }` (cell rows, Phase 2 shape),
  // `{ kind: 'sheet', cells: [{ id, before, after }, ...] }` (Batch 2: one
  // coalesced sheet-canvas gesture — every touched cell in one entry),
  // `{ kind: 'tile', tileId, before, after }` (tile rows), `{ kind: 'tiles',
  // before, after }` (whole tile bank snapshots), `{ kind: 'tilemap', before,
  // after }` (whole tilemap snapshots), `{ kind: 'tilesAndTilemap',
  // before: { tiles, tilemap }, after: { ... } }` for actions that touch both
  // and `{ kind: 'animations', before, after }` (whole animations map,
  // Phase 4) for animation create/rename/delete/definition edits.
  const applyHistory = useCallback((entry, phase) => {
    const kind = entry.kind || (entry.tileId ? 'tile' : 'cell');
    setDoc((current) => {
      if (!current) return current;
      const rows = phase === 'undo' ? entry.before : entry.after;
      if (kind === 'tile') return withTileRows(current, entry.tileId, rows);
      if (kind === 'tiles') return { ...current, tiles: rows };
      if (kind === 'tilemap') return { ...current, tilemap: rows };
      if (kind === 'tilesAndTilemap') {
        const snapshot = rows || {};
        return { ...current, tiles: snapshot.tiles, tilemap: snapshot.tilemap };
      }
      if (kind === 'animations') return withAnimations(current, rows);
      if (kind === 'sheet') {
        const items = Array.isArray(rows?.cells) ? rows.cells : [];
        return {
          ...current,
          cells: current.cells.map((cell) => {
            const item = items.find((candidate) => candidate.id === cell.id);
            return item ? { ...cell, rows: phase === 'undo' ? item.before : item.after } : cell;
          }),
        };
      }
      const index = current?.cells?.findIndex((cell) => cell.id === entry.cellId) ?? -1;
      return withCellRows(current, index, rows);
    });
  }, []);

  const applyUndo = useCallback(() => {
    const entry = undoStack[undoStack.length - 1];
    if (!entry) return;
    setUndoStack((stack) => stack.slice(0, -1));
    setRedoStack((stack) => [...stack, entry]);
    applyHistory(entry, 'undo');
  }, [applyHistory, undoStack]);

  const applyRedo = useCallback(() => {
    const entry = redoStack[redoStack.length - 1];
    if (!entry) return;
    setRedoStack((stack) => stack.slice(0, -1));
    setUndoStack((stack) => [...stack, entry]);
    applyHistory(entry, 'redo');
  }, [applyHistory, redoStack]);

  const switchTool = useCallback((next) => {
    if (next === tool) return;
    if (next === 'eyedropper') {
      if (tool !== 'eyedropper') prevToolRef.current = tool;
    } else {
      prevToolRef.current = next;
    }
    setTool(next);
  }, [tool]);

  // Batch 2: cells-mode commits write the edited stitched sheet back per
  // cell; only cells whose tokens changed get new row arrays, so untouched
  // cells keep their identity and per-cell snapshots stay valid. Tile-edit
  // mode still writes the tile's rows directly.
  const commitEditRows = useCallback((nextRows) => {
    setDoc((current) => {
      if (!current) return current;
      if (tileEditId) return withTileRows(current, tileEditId, nextRows);
      return {
        ...current,
        cells: current.cells.map((cell) => {
          const next = extractCellRows(nextRows, cell.id, sheetCols, cellWidth, cellHeight);
          const before = cell.rows || [];
          const changed = before.length !== next.length
            || before.some((line, y) => (line || '').padEnd(cellWidth, TRANSPARENT_TOKEN) !== next[y]);
          return changed ? { ...cell, rows: next } : cell;
        }),
      };
    });
  }, [cellWidth, sheetCols, tileEditId]);

  // Undo entry for one gesture on the current edit surface: the tile's rows
  // in tile-edit mode, or one coalesced multi-cell 'sheet' entry holding
  // before/after snapshots of every touched cell in cells mode.
  const editUndoEntry = useCallback((beforeRows, afterRows) => (
    tileEditId
      ? { kind: 'tile', tileId: tileEditId, before: beforeRows, after: afterRows }
      : {
        kind: 'sheet',
        cells: sheetUndoCells(beforeRows, afterRows, sheetCols, cellWidth, cellHeight, cellCount),
      }
  ), [cellCount, cellWidth, sheetCols, tileEditId]);

  const commitEdit = useCallback((nextRows, beforeRows) => {
    commitEditRows(nextRows);
    const entry = editUndoEntry(beforeRows, nextRows);
    if (!entry.cells || entry.cells.length > 0) pushUndo(entry);
  }, [commitEditRows, editUndoEntry, pushUndo]);

  const commitTilemap = useCallback((nextTilemap, entry) => {
    setDoc((current) => ({ ...current, tilemap: nextTilemap }));
    if (entry) pushUndo({ ...entry, after: nextTilemap });
  }, [pushUndo]);

  const saveDoc = useCallback(async () => {
    if (!doc) return false;
    setError('');
    setBusy(true);
    try {
      const validation = await sendCommand('pixelart.validate', { document: doc });
      if (!mountedRef.current) return false;
      if (Array.isArray(validation?.errors) && validation.errors.length > 0) {
        setValidationErrors(validation.errors);
        setError('The document has validation errors; fix them before saving.');
        return false;
      }
      const saved = await sendCommand('pixelart.save', {
        relativePath: docPath || undefined,
        document: doc,
      });
      if (!mountedRef.current) return false;
      const savedPath = saved?.path || docPath;
      setDocPath(savedPath);
      setValidationErrors([]);
      setDirty(false);
      setStatus(`Saved ${savedPath}`);
      await loadDocs();
      return true;
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save the document.'));
      return false;
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [doc, docPath, loadDocs]);

  const runExport = useCallback(async (kind) => {
    if (!doc || !docPath) {
      setError('Open or create a document before exporting.');
      return;
    }
    if (dirty) {
      const saved = await saveDoc();
      if (!saved) return; // export reads the saved file
    }
    const target = String(exportTarget || defaultExportTarget(doc.name)).trim() ||
      defaultExportTarget(doc.name);
    const resolvedTarget = kind === 'cell' && activeCell
      ? cellExportTarget(target, activeCell.id)
      : target;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('pixelart.exportPng', {
        sourceRelativePath: docPath,
        kind,
        cellId: kind === 'cell' ? activeCell?.id : undefined,
        strip: kind === 'sheet' ? 'horizontal' : undefined,
        targetRelativePath: resolvedTarget,
      });
      if (!mountedRef.current) return;
      if (result?.ok) {
        setStatus(`Exported ${result.path} (${result.width}×${result.height})`);
      } else {
        setValidationErrors(Array.isArray(result?.errors) ? result.errors : []);
        setError('Export failed: the saved document has validation errors.');
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to export the PNG.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [activeCell, dirty, doc, docPath, exportTarget, saveDoc]);

  // ---- selection helpers -------------------------------------------------

  const copySelection = useCallback(() => {
    if (!editRows || !selection) {
      setStatus('Nothing selected to copy.');
      return;
    }
    clipboardRef.current = {
      tokens: regionTokens(editRows, selection),
    };
    setHasClipboard(true);
    setStatus(`Copied ${selection.w}×${selection.h} selection.`);
  }, [editRows, selection]);

  // Cut = copy + clear the selection area in one undo entry.
  const cutSelection = useCallback(() => {
    if (!editRows || !selection) {
      setStatus('Nothing selected to cut.');
      return;
    }
    clipboardRef.current = {
      tokens: regionTokens(editRows, selection),
    };
    setHasClipboard(true);
    const nextRows = clearRegion(editRows, selection);
    commitEdit(nextRows, editRows);
    setStatus(`Cut ${selection.w}×${selection.h} selection to the clipboard.`);
  }, [commitEdit, editRows, selection]);

  const pasteSelection = useCallback(() => {
    const clipboard = clipboardRef.current;
    if (!doc || !clipboard || !editRows) {
      setStatus('Clipboard is empty.');
      return;
    }
    let target;
    let note;
    if (selection) {
      target = selection;
      note = 'selection top-left';
    } else {
      // No selection: stamp at the hovered cell's top-left (the cursor cell
      // origin), or the surface origin when nothing is hovered.
      const x = cursorPixel
        ? (tileEditId || cellWidth <= 0
          ? cursorPixel.x
          : Math.floor(cursorPixel.x / cellWidth) * cellWidth)
        : 0;
      const y = cursorPixel
        ? (tileEditId || cellHeight <= 0
          ? cursorPixel.y
          : Math.floor(cursorPixel.y / cellHeight) * cellHeight)
        : 0;
      target = { x, y, w: clipboard.tokens[0]?.length || 1, h: clipboard.tokens.length || 1 };
      note = 'hovered cell top-left (no selection)';
    }
    const nextRows = stampTokens(editRows, clipboard.tokens, target.x, target.y);
    commitEdit(nextRows, editRows);
    setStatus(`Pasted at (${target.x}, ${target.y}) — ${note}.`);
  }, [cellHeight, cellWidth, commitEdit, cursorPixel, doc, editRows, selection, tileEditId]);

  const transformSelection = useCallback((axis) => {
    if (!editRows || !selection) return;
    if (axis === 'rotate') {
      const rotated = rotateTokens(regionTokens(editRows, selection));
      const newW = rotated[0]?.length || 0;
      const newH = rotated.length;
      if (selection.x + newW > editWidth || selection.y + newH > editHeight) {
        setError('Rotating the selection 90° would leave the surface bounds.');
        return;
      }
      let nextRows = clearRegion(editRows, selection);
      nextRows = stampTokens(nextRows, rotated, selection.x, selection.y);
      commitEdit(nextRows, editRows);
      setSelection({ x: selection.x, y: selection.y, w: newW, h: newH });
      setStatus('Rotated selection 90° clockwise.');
      return;
    }
    const flipped = flipTokens(regionTokens(editRows, selection), axis);
    const nextRows = stampTokens(editRows, flipped, selection.x, selection.y);
    commitEdit(nextRows, editRows);
    setStatus(axis === 'h' ? 'Flipped selection horizontally.' : 'Flipped selection vertically.');
  }, [commitEdit, editHeight, editRows, editWidth, selection]);

  const addCell = useCallback(() => {
    if (!doc || cellWidth <= 0 || cellHeight <= 0) return;
    const nextId = doc.cells.length;
    setDoc((current) => ({
      ...current,
      cells: [...(current?.cells || []), { id: nextId, rows: transparentRows(cellWidth, cellHeight) }],
    }));
    setActiveCellIndex(doc.cells.length);
    setSelection(null);
    setDirty(true);
    setStatus(`Added cell ${nextId}.`);
  }, [cellHeight, cellWidth, doc]);

  // ---- Phase 3: tileset & tilemap actions --------------------------------

  const switchLayerMode = useCallback((next) => {
    if (!doc || next === activeLayerMode) return;
    if (next === 'tilemap') {
      setTileEditId(null);
      if (!doc.tilemap) {
        const tilemap = { cols: DEFAULT_TILEMAP_COLS, rows: DEFAULT_TILEMAP_ROWS, cells: [] };
        pushUndo({ kind: 'tilemap', before: null, after: tilemap });
        setDoc((current) => ({ ...current, tilemap }));
        setStatus(`Initialized an empty ${DEFAULT_TILEMAP_COLS}×${DEFAULT_TILEMAP_ROWS} tilemap.`);
      }
      if (!selectedTileId && (doc.tiles || []).length > 0) {
        setSelectedTileId(doc.tiles[0].id);
      }
    }
    // Stamp mode is a cells-mode affordance; switching modes disarms it.
    setStampTileId(null);
    setActiveLayerMode(next);
  }, [activeLayerMode, doc, pushUndo, selectedTileId]);

  const startTileEdit = useCallback((tileId) => {
    setSelectedTileId(tileId);
    setTileDeletePending(null);
    setStampTileId(null);
    setTileEditId(tileId);
    setStatus(`Editing tile '${tileId}' with the pixel tools; placements update live.`);
  }, []);

  const exitTileEdit = useCallback(() => {
    setTileEditId(null);
  }, []);

  const addTile = useCallback((fromCell) => {
    if (!doc || cellWidth <= 0 || cellHeight <= 0) return;
    if (fromCell && !activeCell) {
      setStatus('No active cell to copy a tile from.');
      return;
    }
    const id = uniqueTileId(doc.tiles || [], 'tile');
    const rows = fromCell ? activeCell.rows.slice() : transparentRows(cellWidth, cellHeight);
    const tiles = [...(doc.tiles || []), { id, size: null, rows }];
    pushUndo({ kind: 'tiles', before: doc.tiles, after: tiles });
    setDoc((current) => ({ ...current, tiles }));
    setSelectedTileId(id);
    setTileDeletePending(null);
    setStatus(`Added tile '${id}'${fromCell ? ' from the active cell' : ''}.`);
  }, [activeCell, cellHeight, cellWidth, doc, pushUndo]);

  // Delete with confirm: the first click arms it, the second removes the tile
  // and clears every tilemap placement referencing it (clear-with-confirm).
  const deleteTile = useCallback((tileId) => {
    if (!doc) return;
    if (tileDeletePending !== tileId) {
      setTileDeletePending(tileId);
      setStatus(`Click delete again to remove tile '${tileId}' and clear its placements.`);
      return;
    }
    setTileDeletePending(null);
    const tiles = (doc.tiles || []).filter((tile) => tile.id !== tileId);
    const tilemap = doc.tilemap
      ? { ...doc.tilemap, cells: doc.tilemap.cells.filter((cell) => cell.tile !== tileId) }
      : null;
    const cleared = tilemap ? (doc.tilemap.cells.length - tilemap.cells.length) : 0;
    pushUndo({ kind: 'tilesAndTilemap', before: { tiles: doc.tiles, tilemap: doc.tilemap }, after: { tiles, tilemap } });
    setDoc((current) => ({ ...current, tiles, tilemap }));
    if (selectedTileId === tileId) setSelectedTileId(null);
    if (tileEditId === tileId) setTileEditId(null);
    if (stampTileId === tileId) setStampTileId(null);
    if (selectedPlacement) setSelectedPlacement(null);
    setStatus(`Deleted tile '${tileId}'${cleared > 0 ? ` and cleared ${cleared} placement(s)` : ''}.`);
  }, [doc, pushUndo, selectedPlacement, selectedTileId, stampTileId, tileDeletePending, tileEditId]);

  const makeUnique = useCallback(() => {
    if (!doc?.tilemap || !selectedPlacement) {
      setStatus('Select a placement with the select tool, then make it unique.');
      return;
    }
    const placement = doc.tilemap.cells.find((cell) => cell.x === selectedPlacement.x && cell.y === selectedPlacement.y);
    if (!placement) {
      setStatus('The selected placement no longer exists.');
      return;
    }
    const tile = (doc.tiles || []).find((candidate) => candidate.id === placement.tile);
    if (!tile) {
      setError('The placement references a missing tile.');
      return;
    }
    const newId = uniqueTileId(doc.tiles || [], `${tile.id}_unique`);
    const tiles = [...(doc.tiles || []), { id: newId, size: tile.size ? tile.size.slice() : null, rows: tile.rows.slice() }];
    const tilemap = {
      ...doc.tilemap,
      cells: doc.tilemap.cells.map((cell) => (
        cell.x === placement.x && cell.y === placement.y ? { ...cell, tile: newId } : cell)),
    };
    pushUndo({ kind: 'tilesAndTilemap', before: { tiles: doc.tiles, tilemap: doc.tilemap }, after: { tiles, tilemap } });
    setDoc((current) => ({ ...current, tiles, tilemap }));
    setSelectedTileId(newId);
    setSelectedPlacement(null);
    setStatus(`Cloned '${tile.id}' as '${newId}' for placement (${placement.x}, ${placement.y}).`);
  }, [doc, pushUndo, selectedPlacement]);

  const resizeTilemap = useCallback((cols, rows) => {
    if (!doc) return;
    const safeCols = clamp(Math.floor(Number(cols) || 0), 1, MAX_DIMENSION);
    const safeRows = clamp(Math.floor(Number(rows) || 0), 1, MAX_DIMENSION);
    const current = doc.tilemap || { cols: safeCols, rows: safeRows, cells: [] };
    const cells = (current.cells || []).filter((cell) => cell.x < safeCols && cell.y < safeRows);
    const tilemap = { cols: safeCols, rows: safeRows, cells };
    pushUndo({ kind: 'tilemap', before: doc.tilemap, after: tilemap });
    setDoc((currentDoc) => ({ ...currentDoc, tilemap }));
    const dropped = (current.cells || []).length - cells.length;
    if (dropped > 0) {
      setStatus(`Resized the tilemap; cleared ${dropped} placement(s) outside the new bounds.`);
    }
  }, [doc, pushUndo]);

  const clearSelectedPlacement = useCallback(() => {
    if (!doc?.tilemap || !selectedPlacement) {
      setStatus('Select a placement with the select tool first.');
      return;
    }
    const tilemap = setTilePlacement(doc.tilemap, selectedPlacement.x, selectedPlacement.y, null);
    commitTilemap(tilemap, { kind: 'tilemap', before: doc.tilemap });
    setSelectedPlacement(null);
    setStatus(`Cleared placement (${selectedPlacement.x}, ${selectedPlacement.y}).`);
  }, [commitTilemap, doc, selectedPlacement]);

  // ---- Phase 4: cell animations & live preview actions --------------------

  const applyHead = useCallback((head) => {
    playheadRef.current = head;
    setPlayhead(head);
  }, []);

  // One playback step. `ping_pong` walks forward then backward without
  // repeating the first/last frame; `once` reports stop at the last frame so
  // the rAF loop can end playback there; `loop` wraps to the first frame.
  const stepPlayhead = useCallback((count, loop) => {
    if (count <= 0) return true;
    const head = playheadRef.current;
    if (loop === 'once' && head.index >= count - 1 && head.dir >= 0) return true;
    let index = head.index + head.dir;
    let dir = head.dir;
    if (index >= count) {
      if (loop === 'ping_pong') {
        index = count - 2 >= 0 ? count - 2 : 0;
        dir = -1;
      } else if (loop === 'once') {
        index = count - 1;
        dir = 1;
      } else {
        index = 0;
      }
    } else if (index < 0) {
      index = count > 1 ? 1 : 0;
      dir = 1;
    }
    applyHead({ index, dir });
    return false;
  }, [applyHead]);

  const stepAnimation = useCallback((delta) => {
    const count = selectedAnimFrames.length;
    if (count === 0) return;
    setAnimPlaying(false);
    const head = playheadRef.current;
    let index = head.index + delta;
    let dir = head.dir || 1;
    if (selectedAnimLoop === 'ping_pong') {
      if (index >= count) { index = count - 1; dir = -1; }
      if (index < 0) { index = 0; dir = 1; }
    } else {
      if (index >= count) index = 0;
      if (index < 0) index = count - 1;
    }
    applyHead({ index: clamp(index, 0, count - 1), dir });
  }, [applyHead, selectedAnimFrames.length, selectedAnimLoop]);

  const togglePlayback = useCallback(() => {
    if (animPlaying) {
      setAnimPlaying(false);
      return;
    }
    // A `once` clip sitting on its last frame restarts from the first frame.
    if (selectedAnimLoop === 'once' && selectedAnimFrames.length > 0
      && playheadRef.current.index >= selectedAnimFrames.length - 1) {
      applyHead({ index: 0, dir: 1 });
    }
    setAnimPlaying(true);
  }, [animPlaying, applyHead, selectedAnimFrames.length, selectedAnimLoop]);

  const selectAnimation = useCallback((name) => {
    setSelectedAnimName((current) => (current === name ? null : name));
    setAnimDeletePending(null);
  }, []);

  // Playback fps mirrors the selected clip's fps (converting a frame_ms
  // declaration); the playhead resets and playback stops when the selection
  // or its timing changes.
  useEffect(() => {
    setPlaybackFps(selectedClipFps);
    const head = { index: 0, dir: 1 };
    playheadRef.current = head;
    setPlayhead(head);
    setAnimPlaying(false);
  }, [selectedAnimName, selectedClipFps]);

  // Live playback: a requestAnimationFrame accumulator ticks the playhead at
  // the clip's fps; a `once` clip stops the loop on its last frame.
  useEffect(() => {
    if (!animPlaying) return undefined;
    const count = selectedAnimFrames.length;
    if (count === 0) {
      setAnimPlaying(false);
      return undefined;
    }
    const fps = Math.max(1, Math.round(playbackFps));
    let raf = 0;
    let last = performance.now();
    let acc = 0;
    const tick = (now) => {
      acc += now - last;
      last = now;
      const interval = 1000 / fps;
      let stopped = false;
      while (acc >= interval && !stopped) {
        acc -= interval;
        stopped = stepPlayhead(count, selectedAnimLoop);
      }
      if (stopped) {
        setAnimPlaying(false);
        return;
      }
      raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [animPlaying, playbackFps, selectedAnimFrames.length, selectedAnimLoop, stepPlayhead]);

  const openNewAnimForm = useCallback(() => {
    setAnimFormIsNew(true);
    setAnimEditName(null);
    setAnimFormName('');
    setAnimFormMode('range');
    setAnimFormStart(0);
    setAnimFormEnd(maxCellId);
    setAnimFormFrames([]);
    setAnimFormFps(8);
    setAnimFormLoop('loop');
    setAnimFormWarning('');
    setAnimFormOpen(true);
    setAnimDeletePending(null);
  }, [maxCellId]);

  // Populates the definition editor from a clip. frame_ms declarations are
  // edited as fps (1000 / frame_ms) and saved back as fps — noted in the form.
  const openAnimEditor = useCallback((name) => {
    const clip = animationsMap?.[name];
    if (!clip) return;
    setSelectedAnimName(name);
    setAnimFormIsNew(false);
    setAnimEditName(name);
    setAnimFormName(name);
    const frames = expandAnimationFrames(clip);
    if (Array.isArray(clip.range)) {
      setAnimFormMode('range');
      setAnimFormStart(clip.range[0]);
      setAnimFormEnd(clip.range[1]);
    } else {
      setAnimFormMode('frames');
      setAnimFormStart(frames[0] ?? 0);
      setAnimFormEnd(frames[frames.length - 1] ?? 0);
    }
    setAnimFormFrames(frames);
    setAnimFormFps(clipFps(clip));
    setAnimFormLoop(clip.loop || 'loop');
    // frame_ms declarations convert once on edit; the notice shows the exact
    // converted value and the integer fps the UI saves.
    setAnimFormWarning(Number(clip.fps) > 0 || !clip.frameMs
      ? ''
      : `Converted frame_ms ${clip.frameMs} to ${Math.round((1000 / Number(clip.frameMs)) * 100) / 100} fps`
        + ` → ${clipFps(clip)} fps (integer); the definition saves as fps.`);
    setAnimFormOpen(true);
    setAnimDeletePending(null);
  }, [animationsMap]);

  // Mode switch converts cleanly: range expands to a frame list; a frame list
  // only becomes a range when it is contiguous, otherwise it stays blocked.
  const switchAnimFormMode = useCallback((mode) => {
    if (mode === 'frames') {
      setAnimFormFrames(expandAnimationFrames({ range: [animFormStart, animFormEnd] }));
      setAnimFormWarning('');
      setAnimFormMode(mode);
      return;
    }
    if (framesAreContiguous(animFormFrames)) {
      setAnimFormStart(animFormFrames[0]);
      setAnimFormEnd(animFormFrames[animFormFrames.length - 1]);
      setAnimFormWarning('');
      setAnimFormMode(mode);
      return;
    }
    setAnimFormWarning(
      'The frame list is not contiguous (every frame must be the next cell id), so it cannot become a range.');
  }, [animFormEnd, animFormFrames, animFormStart]);

  const appendAnimFrame = useCallback(() => {
    if (!activeCell) {
      setAnimFormWarning('No active cell to append; select a cell first.');
      return;
    }
    setAnimFormFrames((frames) => [...frames, activeCell.id]);
  }, [activeCell]);

  const moveAnimFrame = useCallback((index, delta) => {
    setAnimFormFrames((frames) => {
      const target = index + delta;
      if (target < 0 || target >= frames.length) return frames;
      const next = frames.slice();
      [next[index], next[target]] = [next[target], next[index]];
      return next;
    });
  }, []);

  const removeAnimFrame = useCallback((index) => {
    setAnimFormFrames((frames) => frames.filter((_, position) => position !== index));
  }, []);

  const buildAnimDefinition = useCallback(() => {
    // fps is the UI's timing unit and strictly integer; ids are clamped
    // client-side but the backend `pixelart.validate` run on save stays the
    // authority.
    const definition = { fps: Math.max(1, Math.round(Number(animFormFps) || 8)), loop: animFormLoop };
    if (animFormMode === 'range') {
      const start = clamp(Math.floor(Number(animFormStart) || 0), 0, maxCellId);
      const end = clamp(Math.floor(Number(animFormEnd) || 0), 0, maxCellId);
      definition.range = [Math.min(start, end), Math.max(start, end)];
    } else {
      definition.frames = animFormFrames.slice();
    }
    return definition;
  }, [animFormEnd, animFormFrames, animFormFps, animFormLoop, animFormMode, animFormStart, maxCellId]);

  // Applies the form: create, rename (key order preserved) or definition
  // edit. Client-side warnings are advisory — `pixelart.validate` on save
  // stays the authority for range/frames/timing validity.
  const applyAnimForm = useCallback(() => {
    if (!doc) return;
    const name = String(animFormName || '').trim();
    if (!name) {
      setAnimFormWarning('An animation name is required.');
      return;
    }
    const originalName = animFormIsNew ? null : animEditName;
    if (Object.prototype.hasOwnProperty.call(doc.animations || {}, name) && name !== originalName) {
      setAnimFormWarning(`An animation named '${name}' already exists.`);
      return;
    }
    const definition = buildAnimDefinition();
    const warnings = [];
    if (definition.range) {
      const [start, end] = definition.range;
      if (Number(animFormStart) > Number(animFormEnd)) warnings.push('Start was above end; the range was swapped to stay valid.');
      if (start !== Number(animFormStart) || end !== Number(animFormEnd)) warnings.push('Cell ids were clamped to the declared cells.');
    } else {
      if (definition.frames.length === 0) warnings.push('The frame list is empty; append frames or use a range.');
      if (definition.frames.some((id) => id < 0 || id >= doc.cells.length)) {
        warnings.push('The frame list references missing cell ids; validation will flag them on save.');
      }
    }
    const entries = Object.entries(doc.animations || {});
    const nextEntries = animFormIsNew
      ? [...entries, [name, definition]]
      : entries.map(([key, value]) => (
        key === animEditName ? [name, definition] : [key, value]));
    const nextMap = Object.fromEntries(nextEntries);
    pushUndo({ kind: 'animations', before: doc.animations ?? null, after: nextMap });
    setDoc(withAnimations(doc, nextMap));
    setSelectedAnimName(name);
    setAnimEditName(name);
    setAnimFormIsNew(false);
    if (warnings.length > 0) {
      setAnimFormWarning(warnings.join(' '));
      setStatus(`Animation '${name}' applied with warnings.`);
    } else {
      setAnimFormWarning('');
      setAnimFormOpen(false);
      setStatus(`Animation '${name}' ${animFormIsNew ? 'created' : 'updated'}.`);
    }
  }, [animEditName, animFormEnd, animFormIsNew, animFormName, animFormStart,
    buildAnimDefinition, doc, pushUndo]);

  const deleteAnimation = useCallback((name) => {
    if (!doc) return;
    if (animDeletePending !== name) {
      setAnimDeletePending(name);
      setStatus(`Click delete again to remove animation '${name}'.`);
      return;
    }
    setAnimDeletePending(null);
    const map = { ...(doc.animations || {}) };
    delete map[name];
    pushUndo({ kind: 'animations', before: doc.animations ?? null, after: map });
    setDoc(withAnimations(doc, map));
    if (selectedAnimName === name) setSelectedAnimName(null);
    if (animEditName === name) {
      setAnimFormOpen(false);
      setAnimEditName(null);
    }
    setStatus(`Deleted animation '${name}'.`);
  }, [animDeletePending, animEditName, doc, pushUndo, selectedAnimName]);

  // ---- cell-strip right-click frame targets ------------------------------

  const closeStripMenu = useCallback(() => setStripMenu(null), []);

  // Right-clicking a cell opens the frame-target menu; with no clip selected
  // it is a no-op with a status hint (cleaner than a disabled menu).
  const openStripMenu = useCallback((x, y, cellId) => {
    if (!selectedAnim) {
      setStatus('Select an animation clip first; right-click sets its start/end frames.');
      return;
    }
    setStripMenu({ x, y, cellId });
  }, [selectedAnim]);

  // True when the definition editor is open for the selected clip, in which
  // case the menu edits the form state; otherwise it edits the clip directly.
  const stripMenuTargetsForm = animFormOpen && !animFormIsNew
    && animEditName === selectedAnimName && Boolean(selectedAnim);

  // Range-mode action: set the start or end frame. The form path stores the
  // value for Apply; the direct path rewrites the clip's range (swapping when
  // end < start, matching the definition editor's clamping behavior).
  const setStripRangeFrame = useCallback((cellId, isStart) => {
    const target = clamp(Math.floor(Number(cellId) || 0), 0, maxCellId);
    setStripMenu(null);
    if (stripMenuTargetsForm) {
      if (isStart) {
        setAnimFormStart(target);
        setStatus(`Start frame set to cell ${target}; click Apply to save.`);
      } else {
        setAnimFormEnd(target);
        setStatus(`End frame set to cell ${target}; click Apply to save.`);
      }
      return;
    }
    if (!doc || !selectedAnim || !selectedAnimName) return;
    const frames = expandAnimationFrames(selectedAnim);
    const start = Array.isArray(selectedAnim.range)
      ? selectedAnim.range[0]
      : (frames[0] ?? 0);
    const end = Array.isArray(selectedAnim.range)
      ? selectedAnim.range[1]
      : (frames[frames.length - 1] ?? 0);
    const nextStart = isStart ? target : start;
    const nextEnd = isStart ? end : target;
    const swapped = nextStart > nextEnd;
    const range = [Math.min(nextStart, nextEnd), Math.max(nextStart, nextEnd)];
    const nextMap = {
      ...(doc.animations || {}),
      [selectedAnimName]: { fps: clipFps(selectedAnim), loop: selectedAnim.loop || 'loop', range },
    };
    pushUndo({ kind: 'animations', before: doc.animations ?? null, after: nextMap });
    setDoc(withAnimations(doc, nextMap));
    setStatus(`Clip '${selectedAnimName}' ${isStart ? 'start' : 'end'} frame set to cell ${target}`
      + ` — range ${range[0]}–${range[1]}${swapped ? ' (swapped to stay valid)' : ''}.`);
  }, [doc, maxCellId, pushUndo, selectedAnim, selectedAnimName, stripMenuTargetsForm]);

  // Frames-mode action: append the cell id to the clip's frame list.
  const stripAppendFrame = useCallback((cellId) => {
    setStripMenu(null);
    if (stripMenuTargetsForm) {
      setAnimFormFrames((frames) => (frames.includes(cellId) ? frames : [...frames, cellId]));
      setStatus(`Cell ${cellId} appended to the frame list; click Apply to save.`);
      return;
    }
    if (!doc || !selectedAnim || !selectedAnimName) return;
    const frames = expandAnimationFrames(selectedAnim);
    if (frames.includes(cellId)) {
      setStatus(`Cell ${cellId} is already in '${selectedAnimName}'.`);
      return;
    }
    const nextMap = {
      ...(doc.animations || {}),
      [selectedAnimName]: {
        fps: clipFps(selectedAnim),
        loop: selectedAnim.loop || 'loop',
        frames: [...frames, cellId],
      },
    };
    pushUndo({ kind: 'animations', before: doc.animations ?? null, after: nextMap });
    setDoc(withAnimations(doc, nextMap));
    setStatus(`Appended cell ${cellId} to '${selectedAnimName}' (${frames.length + 1} frames).`);
  }, [doc, pushUndo, selectedAnim, selectedAnimName, stripMenuTargetsForm]);

  // Frames-mode action: remove every occurrence of the cell id.
  const stripRemoveFrame = useCallback((cellId) => {
    setStripMenu(null);
    if (stripMenuTargetsForm) {
      setAnimFormFrames((frames) => frames.filter((id) => id !== cellId));
      setStatus(`Cell ${cellId} removed from the frame list; click Apply to save.`);
      return;
    }
    if (!doc || !selectedAnim || !selectedAnimName) return;
    const frames = expandAnimationFrames(selectedAnim);
    if (!frames.includes(cellId)) {
      setStatus(`Cell ${cellId} is not in '${selectedAnimName}'.`);
      return;
    }
    const nextMap = {
      ...(doc.animations || {}),
      [selectedAnimName]: {
        fps: clipFps(selectedAnim),
        loop: selectedAnim.loop || 'loop',
        frames: frames.filter((id) => id !== cellId),
      },
    };
    pushUndo({ kind: 'animations', before: doc.animations ?? null, after: nextMap });
    setDoc(withAnimations(doc, nextMap));
    setStatus(`Removed cell ${cellId} from '${selectedAnimName}' (${frames.length - 1} frames).`);
  }, [doc, pushUndo, selectedAnim, selectedAnimName, stripMenuTargetsForm]);

  // ---- resizable splitters ------------------------------------------------

  // Clamps a dragged width to its range and to the center pane's minimum
  // (the center column is minmax(320px, 1fr) inside the grid).
  const clampSplitWidth = useCallback((side, width) => {
    const container = layoutRef.current?.clientWidth || 0;
    const other = side === 'rail' ? rightWidthRef.current : railWidthRef.current;
    const min = side === 'rail' ? MIN_RAIL_WIDTH : MIN_RIGHT_WIDTH;
    const hardMax = side === 'rail' ? MAX_RAIL_WIDTH : MAX_RIGHT_WIDTH;
    const maxByContainer = container > 0
      ? container - SPLIT_FIXED_PX - MIN_CENTER_WIDTH - other
      : hardMax;
    return clamp(Math.round(width), min, Math.max(min, Math.min(hardMax, maxByContainer)));
  }, []);

  const beginSplitDrag = useCallback((side, event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    const startWidth = side === 'rail' ? railWidthRef.current : rightWidthRef.current;
    splitDragRef.current = {
      side,
      startX: event.clientX,
      startWidth,
      lastWidth: startWidth,
    };
    event.currentTarget.setPointerCapture(event.pointerId);
  }, []);

  const moveSplitDrag = useCallback((event) => {
    const drag = splitDragRef.current;
    if (!drag) return;
    const delta = event.clientX - drag.startX;
    if (drag.side === 'rail') {
      const next = clampSplitWidth('rail', drag.startWidth + delta);
      drag.lastWidth = next;
      setRailWidth(next);
    } else {
      const next = clampSplitWidth('right', drag.startWidth - delta);
      drag.lastWidth = next;
      setRightWidth(next);
    }
  }, [clampSplitWidth]);

  const endSplitDrag = useCallback((event) => {
    const drag = splitDragRef.current;
    if (!drag) return;
    splitDragRef.current = null;
    if (event.currentTarget.hasPointerCapture?.(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
    // Persist the final width; pan/zoom on the canvas is never re-fitted.
    try {
      const key = drag.side === 'rail' ? RAIL_WIDTH_KEY : RIGHT_WIDTH_KEY;
      window.localStorage?.setItem?.(key, String(drag.lastWidth));
    } catch {
      // Storage may be unavailable; widths just reset on reload.
    }
  }, []);

  // ---- keyboard ----------------------------------------------------------

  useEffect(() => {
    const handleKeyDown = (event) => {
      const target = event.target;
      if (target instanceof HTMLElement
        && (target.tagName === 'INPUT' || target.tagName === 'SELECT' || target.tagName === 'TEXTAREA')) {
        return;
      }
      if (event.code === 'Space') {
        spaceRef.current = true;
        event.preventDefault();
        return;
      }
      const root = rootRef.current;
      if (!root || !(root.contains(target) || target === document.body)) return;
      if (event.ctrlKey || event.metaKey) {
        if (event.altKey) return;
        const key = event.key.toLowerCase();
        if (key === 'z') {
          event.preventDefault();
          if (event.shiftKey) applyRedo();
          else applyUndo();
        } else if (key === 'y') {
          event.preventDefault();
          applyRedo();
        } else if (key === 'c') {
          event.preventDefault();
          copySelection();
        } else if (key === 'x') {
          event.preventDefault();
          cutSelection();
        } else if (key === 'v') {
          event.preventDefault();
          pasteSelection();
        } else if (key === 'd') {
          event.preventDefault();
          setSelection(null);
        }
        return;
      }
      if (event.key === 'Escape') {
        // Escape closes the strip context menu first, then disarms stamp
        // mode, then the existing selection/tile-edit/placement clear.
        if (stripMenu) {
          setStripMenu(null);
          return;
        }
        if (stampTileId) {
          setStampTileId(null);
          setStatus('Stamp mode cancelled.');
          return;
        }
        setSelection(null);
        if (tileEditId) {
          setTileEditId(null);
          return;
        }
        setSelectedPlacement(null);
        return;
      }
      // X / Y / R act on the tile-paint brush state in tilemap mode.
      if (activeLayerMode === 'tilemap' && !tileEditId) {
        const brushKey = event.key.toLowerCase();
        if (brushKey === 'x') {
          event.preventDefault();
          setBrushFlipX((value) => !value);
          return;
        }
        if (brushKey === 'y') {
          event.preventDefault();
          setBrushFlipY((value) => !value);
          return;
        }
        if (brushKey === 'r') {
          event.preventDefault();
          setBrushRot90((value) => (value + 1) % 4);
          return;
        }
      }
      const next = TOOL_SHORTCUTS[event.key.toLowerCase()];
      if (next) switchTool(next);
    };
    const handleKeyUp = (event) => {
      if (event.code === 'Space') spaceRef.current = false;
    };
    window.addEventListener('keydown', handleKeyDown);
    window.addEventListener('keyup', handleKeyUp);
    return () => {
      window.removeEventListener('keydown', handleKeyDown);
      window.removeEventListener('keyup', handleKeyUp);
    };
  }, [activeLayerMode, applyRedo, applyUndo, copySelection, cutSelection, exitTileEdit,
    pasteSelection, stampTileId, stripMenu, switchTool, tileEditId]);

  // ---- canvas rendering (nearest-neighbor only) --------------------------

  useEffect(() => {
    const canvas = canvasRef.current;
    const ctx = canvas?.getContext('2d');
    if (!canvas || !ctx) return;
    const viewWidth = tilemapMode ? mapCols * cellWidth : editWidth;
    const viewHeight = tilemapMode ? mapRows * cellHeight : editHeight;
    canvas.width = Math.max(1, viewWidth * zoom);
    canvas.height = Math.max(1, viewHeight * zoom);
    ctx.imageSmoothingEnabled = false; // never bilinear: pixel art stays crisp
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    if (!doc || viewWidth <= 0 || viewHeight <= 0) return;

    // Checkerboard backdrop behind transparent pixels.
    const checkerSize = clamp(Math.floor(zoom / 2) * 2 || 4, 4, 8);
    ctx.fillStyle = '#15151d';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.fillStyle = 'rgba(255, 255, 255, 0.07)';
    for (let y = 0; y < canvas.height; y += checkerSize) {
      for (let x = 0; x < canvas.width; x += checkerSize) {
        if (((x / checkerSize) + (y / checkerSize)) % 2 === 0) {
          ctx.fillRect(x, y, Math.min(checkerSize, canvas.width - x), Math.min(checkerSize, canvas.height - y));
        }
      }
    }

    if (tilemapMode) {
      // Tilemap composite: each placement blits its tile's transformed token
      // rows (flips in tile space, then rot90) at its cell origin — the same
      // transform rules as PixelGridRenderer.RenderTilemap.
      const tiles = new Map((doc.tiles || []).map((tile) => [tile.id, tile]));
      for (const placement of doc.tilemap?.cells || []) {
        const tile = tiles.get(placement.tile);
        if (!tile) continue; // invalid references render empty; validation reports them
        const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
        const transformed = transformTileRows(tile.rows, tileWidth, tileHeight, placement.flipX, placement.flipY, placement.rot90);
        for (let y = 0; y < transformed.height; y++) {
          for (let x = 0; x < transformed.width; x++) {
            const hex = doc.palette?.[tokenAt(transformed.rows, x, y)];
            if (!hex) continue;
            ctx.fillStyle = hex;
            ctx.fillRect((placement.x * cellWidth + x) * zoom, (placement.y * cellHeight + y) * zoom, zoom, zoom);
          }
        }
      }

      // Tilemap cell boundary grid.
      if (showGrid && zoom >= GRID_AUTO_HIDE_ZOOM) {
        ctx.fillStyle = 'rgba(255, 255, 255, 0.14)';
        for (let x = 1; x < mapCols; x++) ctx.fillRect(x * cellWidth * zoom, 0, 1, canvas.height);
        for (let y = 1; y < mapRows; y++) ctx.fillRect(0, y * cellHeight * zoom, canvas.width, 1);
      }

      // Hovered cell and the selected placement outline.
      if (cursorPixel) {
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.45)';
        ctx.lineWidth = 1;
        ctx.strokeRect(
          cursorPixel.x * cellWidth * zoom + 0.5,
          cursorPixel.y * cellHeight * zoom + 0.5,
          cellWidth * zoom - 1,
          cellHeight * zoom - 1);
      }
      if (selectedPlacement) {
        ctx.strokeStyle = 'rgba(36, 230, 255, 0.95)';
        ctx.lineWidth = 1;
        ctx.strokeRect(
          selectedPlacement.x * cellWidth * zoom + 0.5,
          selectedPlacement.y * cellHeight * zoom + 0.5,
          cellWidth * zoom - 1,
          cellHeight * zoom - 1);
      }
      return;
    }
    if (!editRows) return;

    // Tokens: a single tile's rows in tile-edit mode, or the whole stitched
    // sheet in cells mode (the canvas is the sheet, not one cell).
    for (let y = 0; y < editHeight; y++) {
      for (let x = 0; x < editWidth; x++) {
        const hex = doc.palette?.[tokenAt(editRows, x, y)];
        if (!hex) continue;
        ctx.fillStyle = hex;
        ctx.fillRect(x * zoom, y * zoom, zoom, zoom);
      }
    }

    // Onion skin: in cells mode the clip neighbours of the cell under the
    // cursor (or cell 0) overlay that cell's sheet region at 25% alpha —
    // previous frame first, then next; the cell itself stays opaque.
    if (onionSkin && editingSheet && onionBaseCell && selectedAnimFrames.length > 1) {
      const position = selectedAnimFrames.indexOf(onionBaseCell.id);
      if (position >= 0) {
        const originX = (onionBaseCell.id % sheetCols) * cellWidth;
        const originY = Math.floor(onionBaseCell.id / sheetCols) * cellHeight;
        ctx.globalAlpha = 0.25;
        const neighbors = [];
        if (position > 0) neighbors.push(selectedAnimFrames[position - 1]);
        if (position < selectedAnimFrames.length - 1) neighbors.push(selectedAnimFrames[position + 1]);
        for (const neighborId of neighbors) {
          const neighbor = doc.cells.find((candidate) => candidate.id === neighborId);
          if (!neighbor) continue;
          for (let y = 0; y < cellHeight; y++) {
            for (let x = 0; x < cellWidth; x++) {
              const hex = doc.palette?.[tokenAt(neighbor.rows, x, y)];
              if (!hex) continue;
              ctx.fillRect((originX + x) * zoom, (originY + y) * zoom, zoom, zoom);
            }
          }
        }
        ctx.globalAlpha = 1;
      }
    }

    // Shape drag preview (line / rect) at 60% strength.
    if (shapePreview) {
      ctx.globalAlpha = 0.6;
      const hex = doc.palette?.[activeToken];
      if (hex) {
        ctx.fillStyle = hex;
        for (const [x, y] of shapePoints(
          shapePreview.kind, shapePreview.x0, shapePreview.y0, shapePreview.x1, shapePreview.y1, rectFilled)) {
          ctx.fillRect(x * zoom, y * zoom, zoom, zoom);
        }
      }
      ctx.globalAlpha = 1;
    }

    // Cell boundary grid: the sheet's cell frame, its own toggle and on by
    // default; drawn at every cellW/cellH multiple regardless of zoom.
    if (editingSheet && showCellGrid) {
      ctx.fillStyle = 'rgba(255, 255, 255, 0.30)';
      for (let x = 1; x < sheetCols; x++) ctx.fillRect(x * cellWidth * zoom, 0, 1, canvas.height);
      for (let y = 1; y < sheetRowCount; y++) ctx.fillRect(0, y * cellHeight * zoom, canvas.width, 1);
    }

    // 1px pixel grid overlay; auto-hides when the effective zoom is too small.
    if (showGrid && zoom >= GRID_AUTO_HIDE_ZOOM) {
      ctx.fillStyle = 'rgba(255, 255, 255, 0.14)';
      for (let x = 1; x < editWidth; x++) ctx.fillRect(x * zoom, 0, 1, canvas.height);
      for (let y = 1; y < editHeight; y++) ctx.fillRect(0, y * zoom, canvas.width, 1);
    }

    // Tile-stamp ghost: the armed tile's transformed rows hover over the
    // hovered cell at 55% strength with a highlight ring.
    if (stampGhost && editingSheet) {
      ctx.globalAlpha = 0.55;
      for (let y = 0; y < cellHeight; y++) {
        for (let x = 0; x < cellWidth; x++) {
          const hex = doc.palette?.[tokenAt(stampGhost.rows, x, y)];
          if (!hex) continue;
          ctx.fillStyle = hex;
          ctx.fillRect((stampGhost.originX + x) * zoom, (stampGhost.originY + y) * zoom, zoom, zoom);
        }
      }
      ctx.globalAlpha = 1;
      ctx.strokeStyle = 'rgba(255, 200, 60, 0.9)';
      ctx.lineWidth = 1;
      ctx.strokeRect(
        stampGhost.originX * zoom + 0.5,
        stampGhost.originY * zoom + 0.5,
        cellWidth * zoom - 1,
        cellHeight * zoom - 1);
    }

    // Selection outline.
    if (selection) {
      ctx.strokeStyle = 'rgba(36, 230, 255, 0.95)';
      ctx.lineWidth = 1;
      ctx.strokeRect(
        selection.x * zoom + 0.5,
        selection.y * zoom + 0.5,
        selection.w * zoom - 1,
        selection.h * zoom - 1);
    }
  }, [activeToken, cellHeight, cellWidth, cursorPixel, doc, editHeight, editRows, editWidth,
    editingSheet, mapCols, mapRows, onionBaseCell, onionSkin, rectFilled, selectedAnimFrames,
    selectedPlacement, selection, shapePreview, showCellGrid, showGrid, sheetCols, sheetRowCount,
    stampGhost, tilemapMode, zoom]);

  // Wheel zoom with an integer step and a cursor-anchored scroll adjustment.
  useEffect(() => {
    const wrap = wrapRef.current;
    if (!wrap) return undefined;
    const handleWheel = (event) => {
      if (!doc) return;
      event.preventDefault();
      const next = clamp(zoomRef.current + (event.deltaY < 0 ? 1 : -1), MIN_ZOOM, MAX_ZOOM);
      if (next === zoomRef.current) return;
      const wrapRect = wrap.getBoundingClientRect();
      const viewportX = event.clientX - wrapRect.left;
      const viewportY = event.clientY - wrapRect.top;
      const currentZoom = zoomRef.current;
      pendingZoomAnchorRef.current = {
        viewportX,
        viewportY,
        pixelX: (wrap.scrollLeft + viewportX) / currentZoom,
        pixelY: (wrap.scrollTop + viewportY) / currentZoom,
      };
      setZoom(next);
    };
    wrap.addEventListener('wheel', handleWheel, { passive: false });
    return () => wrap.removeEventListener('wheel', handleWheel);
  }, [doc]);

  // Applies the pending wheel anchor after the canvas re-scales.
  useEffect(() => {
    const wrap = wrapRef.current;
    const anchor = pendingZoomAnchorRef.current;
    if (!wrap || !anchor) return;
    pendingZoomAnchorRef.current = null;
    wrap.scrollLeft = Math.max(0, anchor.pixelX * zoom - anchor.viewportX);
    wrap.scrollTop = Math.max(0, anchor.pixelY * zoom - anchor.viewportY);
  }, [zoom]);

  // Batch 2: default zoom fits the whole sheet into the canvas viewport,
  // rounded down to an integer ≥ 1 (clamped to the zoom range). Re-fits only
  // when a document is adopted so pan/zoom survives ordinary edits.
  const fittedPathRef = useRef(null);
  useEffect(() => {
    const wrap = wrapRef.current;
    if (!doc || !wrap || fittedPathRef.current === docPath) return;
    const width = editWidth;
    const height = editHeight;
    if (width <= 0 || height <= 0) return;
    fittedPathRef.current = docPath;
    const viewportWidth = Math.max(0, wrap.clientWidth - 20);
    const viewportHeight = Math.max(0, wrap.clientHeight - 20);
    const fit = Math.floor(Math.min(viewportWidth / width, viewportHeight / height));
    setZoom(clamp(Number.isFinite(fit) ? fit : DEFAULT_ZOOM, MIN_ZOOM, MAX_ZOOM));
  }, [doc, docPath, editHeight, editWidth]);

  // ---- pointer interaction ------------------------------------------------

  const paintPixel = useCallback((rows, x, y, token) => {
    if (x < 0 || y < 0 || y >= rows.length || x >= (rows[y]?.length || 0)) return rows;
    return setToken(rows, x, y, token);
  }, []);

  const pickToken = useCallback((x, y) => {
    if (!editRows || !doc) return;
    const token = tokenAt(editRows, x, y);
    if (token in (doc.palette || {})) setActiveToken(token);
  }, [doc, editRows]);

  // Tiles mode stamp: writes the armed tile's transformed token grid over the
  // clicked cell's full region (one coalesced 'sheet' undo entry). Blocked
  // when the tile's declared size differs from cell_size — the backend
  // validator enforces row dimensions.
  const stampTileAt = useCallback((x, y) => {
    if (!doc || !editRows || cellWidth <= 0 || cellHeight <= 0) return;
    const tile = (doc.tiles || []).find((candidate) => candidate.id === stampTileId);
    if (!tile) {
      setStampTileId(null);
      return;
    }
    const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
    if (tileWidth !== cellWidth || tileHeight !== cellHeight) {
      setStatus(`Tile '${tile.id}' is ${tileWidth}×${tileHeight} but cells are ${cellWidth}×${cellHeight};`
        + ' stamping needs a tile the size of a cell.');
      return;
    }
    const transformed = transformTileRows(tile.rows, tileWidth, tileHeight, brushFlipX, brushFlipY, brushRot90);
    if (transformed.width !== cellWidth || transformed.height !== cellHeight) {
      setStatus(`Tile '${tile.id}' transforms to ${transformed.width}×${transformed.height};`
        + ` stamping needs a ${cellWidth}×${cellHeight} cell.`);
      return;
    }
    const col = clamp(Math.floor(x / cellWidth), 0, Math.max(0, sheetCols - 1));
    const row = clamp(Math.floor(y / cellHeight), 0, Math.max(0, sheetRowCount - 1));
    const cellId = row * sheetCols + col;
    const cellIndex = doc.cells.findIndex((cell) => cell.id === cellId);
    if (cellIndex < 0) {
      setStatus(`No cell ${cellId} on the sheet; the last row may be incomplete.`);
      return;
    }
    const originX = col * cellWidth;
    const originY = row * cellHeight;
    // Pad the tile grid to the exact cell dims so the replaced cell stays a
    // valid token grid even when the tile's rows run short.
    const tileGrid = Array.from({ length: cellHeight }, (_, index) =>
      (transformed.rows[index] || '').padEnd(cellWidth, TRANSPARENT_TOKEN));
    let nextRows = clearRegion(editRows, { x: originX, y: originY, w: cellWidth, h: cellHeight });
    nextRows = stampTokens(nextRows, tileGrid, originX, originY);
    commitEdit(nextRows, editRows);
    setActiveCellIndex(cellIndex);
    setStatus(`Stamped tile '${tile.id}' into cell ${cellId}. Click another cell or press Esc to finish.`);
  }, [brushFlipX, brushFlipY, brushRot90, cellHeight, cellWidth, commitEdit, doc, editRows,
    sheetCols, sheetRowCount, stampTileId]);

  const onPointerDown = useCallback((event) => {
    if (!doc || !editRows || editWidth <= 0 || editHeight <= 0) return;
    const wrap = wrapRef.current;
    const isPan = event.button === 1 || (spaceRef.current && event.button === 0);
    if (isPan && wrap) {
      event.preventDefault();
      dragRef.current = {
        mode: 'pan',
        startX: event.clientX,
        startY: event.clientY,
        scrollLeft: wrap.scrollLeft,
        scrollTop: wrap.scrollTop,
      };
      event.currentTarget.setPointerCapture(event.pointerId);
      return;
    }
    // Armed stamp mode takes precedence over the pixel tools in cells mode;
    // right-click disarms (tilemap-mode right-click erasing is untouched).
    if (stampTileId && !tileEditId) {
      if (event.button === 2) {
        event.preventDefault();
        setStampTileId(null);
        setStatus('Stamp mode cancelled.');
        return;
      }
      if (event.button === 0) {
        const rect = event.currentTarget.getBoundingClientRect();
        const x = clamp(Math.floor((event.clientX - rect.left) / zoom), 0, editWidth - 1);
        const y = clamp(Math.floor((event.clientY - rect.top) / zoom), 0, editHeight - 1);
        stampTileAt(x, y);
      }
      return;
    }
    if (event.button !== 0) return;
    const rect = event.currentTarget.getBoundingClientRect();
    const x = clamp(Math.floor((event.clientX - rect.left) / zoom), 0, editWidth - 1);
    const y = clamp(Math.floor((event.clientY - rect.top) / zoom), 0, editHeight - 1);
    event.currentTarget.setPointerCapture(event.pointerId);
    setCursorPixel({ x, y });

    if (tool === 'pencil' || tool === 'eraser') {
      const token = tool === 'eraser' ? TRANSPARENT_TOKEN : activeToken;
      dragRef.current = {
        mode: 'paint',
        token,
        before: editRows.slice(),
        strokePoints: [[x, y]],
        last: [x, y],
        // Authoritative working rows for the stroke; pointermove batches span
        // several points, so each step builds on the ref instead of the
        // (stale) render-time rows.
        rows: paintPixel(editRows, x, y, token),
      };
      commitEditRows(dragRef.current.rows);
      return;
    }
    if (tool === 'eyedropper') {
      dragRef.current = { mode: 'pick' };
      pickToken(x, y);
      return;
    }
    if (tool === 'fill') {
      const nextRows = floodFill(editRows, x, y, activeToken);
      if (nextRows !== editRows) {
        commitEdit(nextRows, editRows);
        setStatus(`Filled with '${activeToken}'.`);
      }
      return;
    }
    if (tool === 'line' || tool === 'rect') {
      dragRef.current = {
        mode: 'shape', kind: tool, before: editRows.slice(), x0: x, y0: y, x1: x, y1: y,
      };
      setShapePreview({ kind: tool, x0: x, y0: y, x1: x, y1: y });
      return;
    }
    if (tool === 'select') {
      if (selection && rectsOverlap(selection, x, y)) {
        dragRef.current = {
          mode: 'move',
          before: editRows.slice(),
          buffer: regionTokens(editRows, selection),
          cleared: clearRegion(editRows, selection),
          origin: { ...selection },
          grabX: x,
          grabY: y,
        };
      } else {
        dragRef.current = { mode: 'marquee', x0: x, y0: y };
        setSelection({ x, y, w: 1, h: 1 });
      }
    }
  }, [activeToken, commitEdit, commitEditRows, doc, editHeight, editRows, editWidth,
    paintPixel, pickToken, selection, stampTileAt, stampTileId, tileEditId, tool, zoom]);

  const onPointerMove = useCallback((event) => {
    if (!doc || !editRows || editWidth <= 0 || editHeight <= 0) return;
    const rect = event.currentTarget.getBoundingClientRect();
    const x = clamp(Math.floor((event.clientX - rect.left) / zoom), 0, editWidth - 1);
    const y = clamp(Math.floor((event.clientY - rect.top) / zoom), 0, editHeight - 1);
    setCursorPixel({ x, y });
    const drag = dragRef.current;
    if (!drag) return;

    if (drag.mode === 'pan') {
      const wrap = wrapRef.current;
      if (wrap) {
        wrap.scrollLeft = drag.scrollLeft - (event.clientX - drag.startX);
        wrap.scrollTop = drag.scrollTop - (event.clientY - drag.startY);
      }
      return;
    }
    if (drag.mode === 'paint') {
      if (drag.last[0] === x && drag.last[1] === y) return;
      for (const [px, py] of linePoints(drag.last[0], drag.last[1], x, y)) {
        drag.strokePoints.push([px, py]);
        drag.rows = paintPixel(drag.rows, px, py, drag.token);
      }
      drag.last = [x, y];
      commitEditRows(drag.rows);
      return;
    }
    if (drag.mode === 'pick') {
      pickToken(x, y);
      return;
    }
    if (drag.mode === 'shape') {
      drag.x1 = x;
      drag.y1 = y;
      setShapePreview({ kind: drag.kind, x0: drag.x0, y0: drag.y0, x1: x, y1: y });
      return;
    }
    if (drag.mode === 'marquee') {
      setSelection(normalizedRect(drag.x0, drag.y0, x, y, editWidth, editHeight));
      return;
    }
    if (drag.mode === 'move') {
      const dx = clamp(x - drag.grabX, -drag.origin.x, editWidth - drag.origin.w - drag.origin.x);
      const dy = clamp(y - drag.grabY, -drag.origin.y, editHeight - drag.origin.h - drag.origin.y);
      const nextRows = stampTokens(drag.cleared, drag.buffer, drag.origin.x + dx, drag.origin.y + dy);
      drag.rows = nextRows;
      commitEditRows(nextRows);
      setSelection({
        x: drag.origin.x + dx,
        y: drag.origin.y + dy,
        w: drag.origin.w,
        h: drag.origin.h,
      });
    }
  }, [commitEditRows, doc, editHeight, editRows, editWidth, paintPixel, pickToken, zoom]);

  const onPointerUp = useCallback((event) => {
    const drag = dragRef.current;
    dragRef.current = null;
    if (event.currentTarget.hasPointerCapture?.(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
    if (!drag || !doc || !editRows) return;

    if (drag.mode === 'paint') {
      let nextRows = drag.rows;
      if (drag.token !== TRANSPARENT_TOKEN && pixelPerfect) {
        nextRows = pixelPerfectCleanup(nextRows, drag.before, drag.strokePoints);
      }
      commitEdit(nextRows, drag.before);
      return;
    }
    if (drag.mode === 'shape') {
      const points = shapePoints(drag.kind, drag.x0, drag.y0, drag.x1, drag.y1,
        drag.kind === 'rect' ? rectFilled : false);
      const token = activeToken;
      let nextRows = editRows;
      for (const [px, py] of points) {
        nextRows = paintPixel(nextRows, px, py, token);
      }
      commitEdit(nextRows, drag.before);
      setShapePreview(null);
      return;
    }
    if (drag.mode === 'marquee') {
      setSelection((current) => (current && current.w > 0 && current.h > 0 ? current : null));
      return;
    }
    if (drag.mode === 'move') {
      commitEdit(drag.rows || editRows, drag.before);
      return;
    }
    if (drag.mode === 'pick') {
      const previous = prevToolRef.current || 'pencil';
      setTool(previous === 'eyedropper' ? 'pencil' : previous);
    }
  }, [activeToken, commitEdit, doc, editRows, paintPixel, pixelPerfect, rectFilled]);

  // ---- Phase 3: tilemap pointer interaction -------------------------------

  const tilemapCellFromEvent = useCallback((event) => {
    const rect = event.currentTarget.getBoundingClientRect();
    return {
      x: clamp(Math.floor((event.clientX - rect.left) / (zoom * cellWidth)), 0, Math.max(0, mapCols - 1)),
      y: clamp(Math.floor((event.clientY - rect.top) / (zoom * cellHeight)), 0, Math.max(0, mapRows - 1)),
    };
  }, [cellHeight, cellWidth, mapCols, mapRows, zoom]);

  const placeBrushAt = useCallback((tilemap, x, y) => setTilePlacement(tilemap, x, y, {
    x,
    y,
    tile: selectedTileId,
    flipX: brushFlipX,
    flipY: brushFlipY,
    rot90: brushRot90,
  }), [brushFlipX, brushFlipY, brushRot90, selectedTileId]);

  const onTilemapPointerDown = useCallback((event) => {
    if (!doc || cellWidth <= 0 || cellHeight <= 0) return;
    const wrap = wrapRef.current;
    const isPan = event.button === 1 || (spaceRef.current && event.button === 0);
    if (isPan && wrap) {
      event.preventDefault();
      dragRef.current = {
        mode: 'pan',
        startX: event.clientX,
        startY: event.clientY,
        scrollLeft: wrap.scrollLeft,
        scrollTop: wrap.scrollTop,
      };
      event.currentTarget.setPointerCapture(event.pointerId);
      return;
    }
    if (!doc.tilemap || mapCols <= 0 || mapRows <= 0) return;
    const { x, y } = tilemapCellFromEvent(event);
    setCursorPixel({ x, y });

    // Right-click clears placements (drag works too).
    if (event.button === 2) {
      event.preventDefault();
      event.currentTarget.setPointerCapture(event.pointerId);
      dragRef.current = {
        mode: 'tilemap-erase',
        before: doc.tilemap,
        map: setTilePlacement(doc.tilemap, x, y, null),
        last: [x, y],
      };
      commitTilemap(dragRef.current.map);
      return;
    }
    if (event.button !== 0) return;
    event.currentTarget.setPointerCapture(event.pointerId);

    if (tool === 'select') {
      const placement = doc.tilemap.cells.find((cell) => cell.x === x && cell.y === y);
      setSelectedPlacement(placement ? { x, y } : null);
      setStatus(placement ? `Selected placement (${x}, ${y}).` : 'Cleared the placement selection.');
      return;
    }
    if (tool === 'eyedropper') {
      const placement = doc.tilemap.cells.find((cell) => cell.x === x && cell.y === y);
      if (placement) {
        setSelectedTileId(placement.tile);
        setBrushFlipX(placement.flipX);
        setBrushFlipY(placement.flipY);
        setBrushRot90(placement.rot90);
        setSelectedPlacement({ x, y });
        setStatus(`Picked tile '${placement.tile}' and its flips from (${x}, ${y}).`);
      }
      return;
    }
    if (tool === 'eraser') {
      dragRef.current = {
        mode: 'tilemap-erase',
        before: doc.tilemap,
        map: setTilePlacement(doc.tilemap, x, y, null),
        last: [x, y],
      };
      commitTilemap(dragRef.current.map);
      return;
    }
    if (!selectedTileId) {
      setStatus('Select a tile in the tileset panel first.');
      return;
    }
    dragRef.current = {
      mode: 'tilemap-paint',
      before: doc.tilemap,
      map: placeBrushAt(doc.tilemap, x, y),
      last: [x, y],
    };
    commitTilemap(dragRef.current.map);
  }, [cellHeight, cellWidth, commitTilemap, doc, mapCols, mapRows, placeBrushAt, selectedTileId,
    tilemapCellFromEvent, tool, zoom]);

  const onTilemapPointerMove = useCallback((event) => {
    if (!doc?.tilemap || mapCols <= 0 || mapRows <= 0) return;
    const { x, y } = tilemapCellFromEvent(event);
    setCursorPixel({ x, y });
    const drag = dragRef.current;
    if (!drag) return;
    if (drag.mode === 'pan') {
      const wrap = wrapRef.current;
      if (wrap) {
        wrap.scrollLeft = drag.scrollLeft - (event.clientX - drag.startX);
        wrap.scrollTop = drag.scrollTop - (event.clientY - drag.startY);
      }
      return;
    }
    if (drag.mode !== 'tilemap-paint' && drag.mode !== 'tilemap-erase') return;
    if (drag.last[0] === x && drag.last[1] === y) return;
    let map = drag.map;
    for (const [px, py] of linePoints(drag.last[0], drag.last[1], x, y)) {
      map = drag.mode === 'tilemap-paint'
        ? placeBrushAt(map, px, py)
        : setTilePlacement(map, px, py, null);
    }
    drag.last = [x, y];
    drag.map = map;
    commitTilemap(map);
  }, [commitTilemap, doc, mapCols, mapRows, placeBrushAt, tilemapCellFromEvent]);

  const onTilemapPointerUp = useCallback((event) => {
    const drag = dragRef.current;
    dragRef.current = null;
    if (event.currentTarget.hasPointerCapture?.(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
    if (!drag) return;
    if (drag.mode === 'tilemap-paint' || drag.mode === 'tilemap-erase') {
      commitTilemap(drag.map, { kind: 'tilemap', before: drag.before });
      setStatus(drag.mode === 'tilemap-paint' ? 'Painted tilemap placement(s).' : 'Cleared tilemap placement(s).');
    }
  }, [commitTilemap]);

  // ---- derived values -----------------------------------------------------

  const cellThumbs = useMemo(() => {
    if (!doc || cellWidth <= 0 || cellHeight <= 0) return [];
    return doc.cells.map((cell) => ({
      id: cell.id,
      url: renderGridDataUrl(cell.rows, cellWidth, cellHeight, doc.palette),
    }));
  }, [cellHeight, cellWidth, doc]);

  const previewThumb = previewCellIndex >= 0 ? cellThumbs[previewCellIndex] : null;

  // Phase 4: the selected clip's frames highlighted in the cell strip, and
  // the playhead frame rendered for the 1:1 preview pane.
  const animFrameIdSet = useMemo(() => new Set(selectedAnimFrames), [selectedAnimFrames]);
  const animHeadId = selectedAnimFrames[playhead.index];
  const animPreviewFrame = useMemo(() => {
    if (!doc || !selectedAnim || cellWidth <= 0 || cellHeight <= 0) return null;
    const id = selectedAnimFrames[playhead.index];
    if (id === undefined) return null;
    const cell = doc.cells.find((candidate) => candidate.id === id);
    if (!cell) return null;
    return {
      id,
      url: renderGridDataUrl(cell.rows, cellWidth, cellHeight, doc.palette),
      position: playhead.index,
      count: selectedAnimFrames.length,
    };
  }, [cellHeight, cellWidth, doc, playhead.index, selectedAnim, selectedAnimFrames]);

  const gridOverlayUsable = zoom >= GRID_AUTO_HIDE_ZOOM;
  const validationList = validationErrors;
  // The strip context menu edits the open definition editor when it targets
  // the selected clip, otherwise the clip's own definition directly.
  const stripMenuMode = stripMenuTargetsForm
    ? animFormMode
    : (Array.isArray(selectedAnim?.range) ? 'range' : 'frames');

  // Phase 3: tile-bank thumbnails (token rows → data URLs like cell thumbs).
  const tileThumbs = useMemo(() => {
    if (!doc) return [];
    return (doc.tiles || []).map((tile) => {
      const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
      return {
        id: tile.id,
        width: tileWidth,
        height: tileHeight,
        url: renderGridDataUrl(tile.rows, tileWidth, tileHeight, doc.palette),
      };
    });
  }, [cellHeight, cellWidth, doc]);

  // Tilemap-mode 1:1 preview: the selected placement's tile with its flips
  // applied, otherwise the whole tilemap composite.
  const tilemapPreview = useMemo(() => {
    if (!doc?.tilemap || cellWidth <= 0 || cellHeight <= 0) return null;
    if (selectedPlacement) {
      const placement = doc.tilemap.cells.find((cell) => cell.x === selectedPlacement.x && cell.y === selectedPlacement.y);
      const tile = placement ? (doc.tiles || []).find((candidate) => candidate.id === placement.tile) : null;
      if (tile) {
        const [tileWidth, tileHeight] = tileSizeOf(tile, cellWidth, cellHeight);
        const transformed = transformTileRows(tile.rows, tileWidth, tileHeight, placement.flipX, placement.flipY, placement.rot90);
        return {
          label: 'PLACEMENT TILE',
          url: renderGridDataUrl(transformed.rows, transformed.width, transformed.height, doc.palette),
          width: transformed.width,
          height: transformed.height,
        };
      }
    }
    return {
      label: 'TILEMAP COMPOSITE',
      url: renderTilemapDataUrl(doc, cellWidth, cellHeight),
      width: doc.tilemap.cols * cellWidth,
      height: doc.tilemap.rows * cellHeight,
    };
  }, [cellHeight, cellWidth, doc, selectedPlacement]);

  const paletteEntries = useMemo(() => (
    doc ? Object.entries(doc.palette || {}).map(([token, hex]) => ({ token, hex: hex || null })) : []
  ), [doc]);

  // Palette rework: the picker only stages; a token is committed by the
  // "Add to Palette" button (or by a live edit bound to an existing token).
  const paletteAlphabetExhausted = useMemo(() => (
    doc ? !freePaletteToken(doc.palette || {}) : false
  ), [doc]);

  const commitPaletteColor = useCallback(() => {
    if (!doc) return;
    const token = freePaletteToken(doc.palette || {});
    if (!token) {
      setError('The palette alphabet is exhausted; free a token first.');
      return;
    }
    const hex = paletteStageColor;
    setDoc((current) => ({ ...current, palette: { ...(current?.palette || {}), [token]: hex } }));
    setActiveToken(token);
    setDirty(true);
    setStatus(`Added palette token '${token}' = ${hex}. Palette changes are not undoable.`);
  }, [doc, paletteStageColor]);

  // Double-click a swatch: the picker writes straight to that token, so
  // every pixel using it updates live while the token count never changes.
  const liveEditPaletteToken = useCallback((hex) => {
    if (!paletteEditToken) {
      setPaletteStageColor(hex);
      return;
    }
    setDoc((current) => ({ ...current, palette: { ...(current?.palette || {}), [paletteEditToken]: hex } }));
    setDirty(true);
    setStatus(`Edited palette token '${paletteEditToken}' = ${hex}. Palette changes are not undoable.`);
  }, [paletteEditToken]);

  const beginPaletteEdit = useCallback((token) => {
    setActiveToken(token);
    setPaletteEditToken(token);
    const hex = doc?.palette?.[token];
    if (hex) setPaletteStageColor(hex);
    setStatus(`Editing palette token '${token}': changes apply live and are not undoable. Click Done to finish.`);
  }, [doc]);

  const endPaletteEdit = useCallback(() => {
    setPaletteEditToken(null);
  }, []);

  const removePaletteToken = useCallback((token) => {
    if (!doc || token === TRANSPARENT_TOKEN) return;
    // Client-side guard only; the backend save rule stays authoritative.
    const usingCells = (doc.cells || []).filter((cell) => (cell.rows || []).some((row) => row.includes(token)));
    const usingTiles = (doc.tiles || []).filter((tile) => (tile.rows || []).some((row) => row.includes(token)));
    const where = [
      usingCells.length ? `cell${usingCells.length === 1 ? '' : 's'} #${usingCells.map((cell) => cell.id).join(', #')}` : '',
      usingTiles.length ? `tile${usingTiles.length === 1 ? '' : 's'} ${usingTiles.map((tile) => tile.id).join(', ')}` : '',
    ].filter(Boolean).join(' and ');
    if (where) {
      setStatus(`Palette token '${token}' is still used by ${where}; clear those pixels first.`);
      return;
    }
    if (paletteEditToken === token) setPaletteEditToken(null);
    setDoc((current) => {
      const palette = { ...(current?.palette || {}) };
      delete palette[token];
      return { ...current, palette };
    });
    if (activeToken === token) setActiveToken(TRANSPARENT_TOKEN);
    setDirty(true);
    setStatus(`Removed palette token '${token}'. Palette changes are not undoable.`);
  }, [activeToken, doc, paletteEditToken]);

  return (
    <section className="panel pixel-art-tool" aria-label="Pixel Art" ref={rootRef}>
      {error && <div className="hierarchy-error pixel-art-error" role="alert">{error}</div>}

      <div className="pixel-art-toolbar">
        <label className="hierarchy-field pixel-art-control">
          <span className="micro-label">DOCUMENT</span>
          <select
            className="hierarchy-scene-select"
            aria-label="Select pixel art document"
            value={docPath || ''}
            disabled={busy}
            onChange={(event) => {
              const path = event.target.value;
              if (path) openDoc(path);
            }}
          >
            <option value="">{docs.length ? 'Select a document…' : 'No pixel art documents yet'}</option>
            {docs.map((item) => (
              <option key={item.path} value={item.path}>
                {item.name || item.path}{item.ok === false ? ' (unreadable)' : ''}
              </option>
            ))}
          </select>
        </label>
        <button type="button" className="hierarchy-button" onClick={() => setNewFormOpen((open) => !open)} disabled={busy}>
          New
        </button>
        <button type="button" className="hierarchy-button" onClick={loadDocs} disabled={busy}>
          Refresh
        </button>
        <button type="button" className="hierarchy-button" onClick={saveDoc} disabled={busy || !doc}>
          Save
        </button>
        <span className="console-filter">{busy ? 'BUSY' : doc ? (dirty ? 'UNSAVED' : 'SAVED') : 'EMPTY'}</span>
        <span className="console-filter">{docs.length} DOC(S)</span>
      </div>

      {newFormOpen && (
        <form
          className="pixel-art-new-form"
          aria-label="New pixel art document"
          onSubmit={(event) => {
            event.preventDefault();
            createDoc();
          }}
        >
          <label className="hierarchy-field pixel-art-control">
            <span className="micro-label">NAME</span>
            <input
              className="pixel-art-input"
              aria-label="New document name"
              value={newName}
              onChange={(event) => setNewName(event.target.value)}
            />
          </label>
          <div className="pixel-art-preset-row" role="group" aria-label="Cell size presets">
            <span className="micro-label">CELL PRESETS</span>
            {[8, 16, 32].map((size) => (
              <button
                type="button"
                key={size}
                className={`hierarchy-button pixel-art-preset${newCellWidth === size && newCellHeight === size ? ' active' : ''}`}
                aria-label={`Cell size preset ${size} by ${size}`}
                aria-pressed={newCellWidth === size && newCellHeight === size}
                onClick={() => {
                  setNewCellWidth(size);
                  setNewCellHeight(size);
                }}
              >
                {size}×{size}
              </button>
            ))}
          </div>
          <div className="pixel-art-new-numbers">
            {[
              ['CELL W', newCellWidth, setNewCellWidth],
              ['CELL H', newCellHeight, setNewCellHeight],
              ['COLS', newCols, setNewCols],
              ['ROWS', newRows, setNewRows],
            ].map(([label, value, setter]) => (
              <label className="hierarchy-field pixel-art-control pixel-art-number" key={label}>
                <span className="micro-label">{label}</span>
                <input
                  type="number"
                  className="pixel-art-input"
                  min="1"
                  max={MAX_DIMENSION}
                  aria-label={`New document ${label.toLowerCase()}`}
                  value={value}
                  onChange={(event) => setter(clamp(Math.floor(Number(event.target.value) || 1), 1, MAX_DIMENSION))}
                />
              </label>
            ))}
          </div>
          <button type="submit" className="hierarchy-button" disabled={busy}>Create Document</button>
          <button type="button" className="hierarchy-button" onClick={() => setNewFormOpen(false)}>Cancel</button>
        </form>
      )}

      {!doc ? (
        <p className="hierarchy-empty">
          Select a pixel art document or create a new one. Documents are `pixelgrid.v1`
          YAML files under the project&apos;s PixelArt assets folder; exports land in
          Textures where the DynamicBuilder picks them up.
        </p>
      ) : (
        <div
          className="pixel-art-layout"
          ref={layoutRef}
          style={{
            gridTemplateColumns: `${railWidth}px 10px minmax(${MIN_CENTER_WIDTH}px, 1fr) 10px ${rightWidth}px`,
          }}
        >
          <div className="pixel-art-tool-rail" role="toolbar" aria-label="Pixel tools">
            {TOOL_ITEMS.map((item) => (
              <button
                type="button"
                key={item.id}
                className={`hierarchy-button pixel-art-tool-button${tool === item.id ? ' active' : ''}`}
                aria-pressed={tool === item.id}
                onClick={() => switchTool(item.id)}
              >
                {item.label}
              </button>
            ))}
            <div className="pixel-art-clipboard-row" role="group" aria-label="Selection clipboard">
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Copy selection (Ctrl+C)"
                title="Copy selection (Ctrl+C)"
                disabled={!selection}
                onClick={copySelection}
              >
                COPY
              </button>
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Cut selection (Ctrl+X)"
                title="Cut selection (Ctrl+X)"
                disabled={!selection}
                onClick={cutSelection}
              >
                CUT
              </button>
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Paste (Ctrl+V)"
                title="Paste (Ctrl+V)"
                disabled={!hasClipboard}
                onClick={pasteSelection}
              >
                PASTE
              </button>
            </div>
            <button
              type="button"
              className={`hierarchy-button pixel-art-tool-button${pixelPerfect ? ' active' : ''}`}
              aria-pressed={pixelPerfect}
              aria-label="Pixel-perfect pencil corners"
              onClick={() => setPixelPerfect((value) => !value)}
            >
              Pixel-Perfect
            </button>
            <button
              type="button"
              className={`hierarchy-button pixel-art-tool-button${rectFilled ? ' active' : ''}`}
              aria-pressed={rectFilled}
              aria-label="Filled rectangles"
              onClick={() => setRectFilled((value) => !value)}
            >
              Filled
            </button>
            <button
              type="button"
              className={`hierarchy-button pixel-art-tool-button${showGrid ? ' active' : ''}`}
              aria-pressed={showGrid}
              aria-label="Pixel grid overlay"
              onClick={() => setShowGrid((value) => !value)}
            >
              Pixel Grid
            </button>
            <button
              type="button"
              className={`hierarchy-button pixel-art-tool-button${showCellGrid ? ' active' : ''}`}
              aria-pressed={showCellGrid}
              aria-label="Cell boundary grid overlay"
              onClick={() => setShowCellGrid((value) => !value)}
            >
              Cell Grid
            </button>
            {tileEditTile && (
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Done editing tile"
                onClick={exitTileEdit}
              >
                Done Editing Tile
              </button>
            )}
            <span className="pixel-art-rail-spacer" />
            <button type="button" className="hierarchy-button" aria-label="Undo (Ctrl+Z)" onClick={applyUndo} disabled={undoStack.length === 0}>
              Undo
            </button>
            <button type="button" className="hierarchy-button" aria-label="Redo (Ctrl+Y)" onClick={applyRedo} disabled={redoStack.length === 0}>
              Redo
            </button>
          </div>

          <div
            className="pixel-art-splitter"
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize tool rail"
            title="Drag to resize the tool rail"
            onPointerDown={(event) => beginSplitDrag('rail', event)}
            onPointerMove={moveSplitDrag}
            onPointerUp={endSplitDrag}
          />

          <div className="pixel-art-canvas-pane">
            <div className="pixel-art-canvas-top">
              <div className="pixel-art-mode-row" role="group" aria-label="Layer mode">
                <button
                  type="button"
                  className={`hierarchy-button pixel-art-mode-button${activeLayerMode === 'cells' ? ' active' : ''}`}
                  aria-label="Cells layer mode"
                  aria-pressed={activeLayerMode === 'cells'}
                  onClick={() => switchLayerMode('cells')}
                >
                  Cells
                </button>
                <button
                  type="button"
                  className={`hierarchy-button pixel-art-mode-button${activeLayerMode === 'tilemap' ? ' active' : ''}`}
                  aria-label="Tilemap layer mode"
                  aria-pressed={activeLayerMode === 'tilemap'}
                  onClick={() => switchLayerMode('tilemap')}
                >
                  Tilemap
                </button>
              </div>
              <div className="pixel-art-preview-pane">
                <span className="micro-label">
                  {tilemapMode && tilemapPreview
                    ? `1:1 PREVIEW · ${tilemapPreview.label}`
                    : doc?.cells?.[previewCellIndex]
                      ? `1:1 PREVIEW · CELL ${doc.cells[previewCellIndex].id}`
                      : '1:1 PREVIEW'}
                </span>
                {tilemapMode ? (
                  tilemapPreview?.url ? (
                    <img
                      className="pixel-art-checker pixel-art-preview"
                      src={tilemapPreview.url}
                      width={tilemapPreview.width}
                      height={tilemapPreview.height}
                      alt="1:1 preview"
                      aria-label="1:1 preview"
                    />
                  ) : (
                    <p className="hierarchy-empty">No tilemap to preview.</p>
                  )
                ) : previewThumb?.url ? (
                  <img
                    className="pixel-art-checker pixel-art-preview"
                    src={previewThumb.url}
                    width={cellWidth}
                    height={cellHeight}
                    alt="1:1 preview"
                    aria-label="1:1 preview"
                  />
                ) : (
                  <p className="hierarchy-empty">No cells yet.</p>
                )}
              </div>
            </div>

            {activeLayerMode === 'tilemap' && (
              <div className="pixel-art-map-controls">
                <label className="hierarchy-field pixel-art-control pixel-art-number">
                  <span className="micro-label">TILEMAP COLS</span>
                  <input
                    type="number"
                    className="pixel-art-input"
                    min="1"
                    max={MAX_DIMENSION}
                    aria-label="Tilemap cols"
                    value={mapCols}
                    onChange={(event) => resizeTilemap(event.target.value, mapRows || 1)}
                  />
                </label>
                <label className="hierarchy-field pixel-art-control pixel-art-number">
                  <span className="micro-label">TILEMAP ROWS</span>
                  <input
                    type="number"
                    className="pixel-art-input"
                    min="1"
                    max={MAX_DIMENSION}
                    aria-label="Tilemap rows"
                    value={mapRows}
                    onChange={(event) => resizeTilemap(mapCols || 1, event.target.value)}
                  />
                </label>
                <button
                  type="button"
                  className="hierarchy-button"
                  aria-label="Make unique tile for placement"
                  disabled={!selectedPlacement}
                  onClick={makeUnique}
                >
                  Make Unique
                </button>
                <button
                  type="button"
                  className="hierarchy-button"
                  aria-label="Clear selected placement"
                  disabled={!selectedPlacement}
                  onClick={clearSelectedPlacement}
                >
                  Clear Placement
                </button>
                <span className="console-filter">
                  {selectedPlacement
                    ? `PLACEMENT (${selectedPlacement.x}, ${selectedPlacement.y})`
                    : 'SELECT TOOL PICKS A PLACEMENT'}
                </span>
              </div>
            )}

            <div className="pixel-art-canvas-wrap" ref={wrapRef}>
              <canvas
                ref={canvasRef}
                className={`pixel-art-canvas${stampTileId && stampGhost ? ' pixel-art-stamp-cursor' : ''}`}
                aria-label="Pixel art canvas"
                onPointerDown={tilemapMode ? onTilemapPointerDown : onPointerDown}
                onPointerMove={tilemapMode ? onTilemapPointerMove : onPointerMove}
                onPointerUp={tilemapMode ? onTilemapPointerUp : onPointerUp}
                onContextMenu={(event) => event.preventDefault()}
              />
            </div>
            <p className="pixel-art-canvas-hint">
              {tileEditTile
                ? `Editing tile '${tileEditTile.id}' · ${editWidth}×${editHeight} · the same pixel tools; placements referencing it update live`
                : tilemapMode
                  ? `${mapCols}×${mapRows} tilemap · ${(doc.tilemap?.cells || []).length} placement(s) · zoom ${zoom}x`
                    + ` · left-click paints the selected tile (X/Y/R flips/rotates the brush), right-click or Eraser clears`
                    + (cursorPixel ? ` · cursor cell (${cursorPixel.x}, ${cursorPixel.y})` : '')
                  : `${sheetWidth}×${sheetHeight} sheet · cell ${cellWidth}×${cellHeight} · ${sheetCols}×${sheetRowCount} · zoom ${zoom}x`
                    + ` · wheel zoom, middle-mouse or space+drag pans`
                    + (cursorPixel ? ` · cursor cell (${Math.floor(cursorPixel.x / cellWidth)}, ${Math.floor(cursorPixel.y / cellHeight)}) px (${cursorPixel.x % cellWidth}, ${cursorPixel.y % cellHeight})` : '')
                    + (showGrid && !gridOverlayUsable ? ' · pixel grid hidden below 4x zoom' : '')}
              {status && <span className="pixel-art-canvas-status"> · {status}</span>}
            </p>

          </div>

          <div
            className="pixel-art-splitter"
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize right column"
            title="Drag to resize the right column"
            onPointerDown={(event) => beginSplitDrag('right', event)}
            onPointerMove={moveSplitDrag}
            onPointerUp={endSplitDrag}
          />

          <div className="pixel-art-side">
            <div className="pixel-art-panel pixel-art-palette" role="group" aria-label="Palette">
              <div className="pixel-art-panel-header">
                <span className="micro-label">PALETTE</span>
                {paletteEditToken && (
                  <>
                    <span className="console-filter">EDITING '{paletteEditToken}'</span>
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Done editing palette token"
                      onClick={endPaletteEdit}
                    >
                      Done
                    </button>
                  </>
                )}
              </div>
              <div className="pixel-art-panel-body pixel-art-palette-body">
                {paletteEntries.map((entry) => (
                  <div className="pixel-art-swatch-wrap" key={entry.token}>
                    <button
                      type="button"
                      className={`pixel-art-swatch${entry.token === TRANSPARENT_TOKEN ? ' pixel-art-swatch-transparent' : ''}${entry.hex ? '' : ' pixel-art-checker'}${activeToken === entry.token ? ' active' : ''}`}
                      style={entry.hex ? { backgroundColor: entry.hex } : undefined}
                      aria-label={entry.token === TRANSPARENT_TOKEN ? 'Transparent (.)' : `Palette token ${entry.token} ${entry.hex || ''}`}
                      aria-pressed={activeToken === entry.token}
                      title={entry.token === TRANSPARENT_TOKEN ? 'Transparent (.)' : `${entry.token} — ${entry.hex}`}
                      onClick={() => setActiveToken(entry.token)}
                      onDoubleClick={entry.hex ? () => beginPaletteEdit(entry.token) : undefined}
                    >
                      <span className="pixel-art-swatch-token">{entry.token}</span>
                    </button>
                    {entry.hex && (
                      <button
                        type="button"
                        className="pixel-art-swatch-remove"
                        aria-label={`Remove palette token ${entry.token}`}
                        title={`Remove palette token ${entry.token}`}
                        onClick={() => removePaletteToken(entry.token)}
                      >
                        ×
                      </button>
                    )}
                  </div>
                ))}
                <div className="pixel-art-color-add-row">
                  <input
                    type="color"
                    className="pixel-art-color-add"
                    aria-label="Stage palette color"
                    title="Stage a color, then click Add to Palette"
                    value={paletteEditToken ? (doc?.palette?.[paletteEditToken] || '#000000') : paletteStageColor}
                    onChange={(event) => (paletteEditToken ? liveEditPaletteToken(event.target.value) : setPaletteStageColor(event.target.value))}
                  />
                  <button
                    type="button"
                    className="hierarchy-button"
                    aria-label="Add to Palette"
                    disabled={busy || !doc || paletteAlphabetExhausted || Boolean(paletteEditToken)}
                    onClick={commitPaletteColor}
                  >
                    Add to Palette
                  </button>
                </div>
                {paletteAlphabetExhausted && (
                  <span className="pixel-art-palette-full" role="status">
                    Palette alphabet exhausted — remove an unused token to free one.
                  </span>
                )}
                {paletteEditToken && (
                  <span className="pixel-art-canvas-hint">
                    Editing '{paletteEditToken}': picker changes apply live to every pixel using it and are not undoable.
                  </span>
                )}
                <div className="pixel-art-io" role="group" aria-label="Palette import and export">
                  <span className="micro-label">IMPORT / EXPORT</span>
                  <div className="pixel-art-io-row">
                    <input
                      type="text"
                      className="pixel-art-input"
                      aria-label="Lospec palette slug"
                      placeholder="lospec slug"
                      value={paletteImportSlug}
                      onChange={(event) => setPaletteImportSlug(event.target.value)}
                    />
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Import from Lospec"
                      disabled={busy || !doc}
                      onClick={importFromLospec}
                    >
                      Lospec
                    </button>
                  </div>
                  <div className="pixel-art-io-row">
                    <select
                      className="hierarchy-scene-select"
                      aria-label="Project palette file"
                      value={paletteImportPath}
                      disabled={busy}
                      onChange={(event) => setPaletteImportPath(event.target.value)}
                    >
                      <option value="">{projectPalettes.length ? 'Select a palette file…' : 'No palette files yet'}</option>
                      {projectPalettes.map((item) => (
                        <option key={item.relativePath} value={item.relativePath}>
                          {item.name}
                        </option>
                      ))}
                    </select>
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Import palette file"
                      disabled={busy || !doc || !paletteImportPath}
                      onClick={importFromProjectFile}
                    >
                      File
                    </button>
                  </div>
                  <div className="pixel-art-io-row">
                    <textarea
                      className="pixel-art-input pixel-art-paste-input"
                      aria-label="Paste hex palette"
                      rows={3}
                      placeholder="Paste .hex / .gpl / .pal / json"
                      value={palettePasteText}
                      onChange={(event) => setPalettePasteText(event.target.value)}
                    />
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Import pasted hex"
                      disabled={busy || !doc}
                      onClick={importFromPaste}
                    >
                      Paste
                    </button>
                  </div>
                  <div className="pixel-art-io-row">
                    <input
                      type="text"
                      className="pixel-art-input"
                      aria-label="Palette PNG path"
                      placeholder="project png path"
                      value={paletteImportPngPath}
                      onChange={(event) => setPaletteImportPngPath(event.target.value)}
                    />
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Import palette PNG"
                      disabled={busy || !doc || !paletteImportPngPath}
                      onClick={importFromPng}
                    >
                      PNG
                    </button>
                  </div>
                  <div className="pixel-art-io-row">
                    <input
                      type="text"
                      className="pixel-art-input"
                      aria-label="Palette export name"
                      placeholder="Palette name"
                      value={paletteExportName}
                      onChange={(event) => setPaletteExportName(event.target.value)}
                    />
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Save Palette"
                      disabled={busy || !doc}
                      onClick={savePaletteFile}
                    >
                      Save Palette
                    </button>
                  </div>
                </div>
              </div>
            </div>

            <div
              className={`pixel-art-panel pixel-art-tileset${activeLayerMode === 'cells' ? ' pixel-art-tileset--cells' : ''}`}
              role="group"
              aria-label="Tileset panel"
            >
              <div className="pixel-art-panel-header">
                <span className="micro-label">TILESET</span>
                <span className="pixel-art-tileset-actions">
                  <button
                    type="button"
                    className="hierarchy-button"
                    aria-label="Add tile from blank"
                    onClick={() => addTile(false)}
                  >
                    + Blank
                  </button>
                  <button
                    type="button"
                    className="hierarchy-button"
                    aria-label="Add tile from current cell"
                    disabled={!activeCell}
                    onClick={() => addTile(true)}
                  >
                    + From Cell
                  </button>
                </span>
              </div>
              <div className="pixel-art-panel-body">
              {tileThumbs.length === 0 ? (
                <p className="hierarchy-empty">No tiles yet; add one from blank or the active cell.</p>
              ) : (
                <div className="pixel-art-thumb-list" aria-label="Tile bank">
                  {tileThumbs.map((thumb) => (
                    <div className="pixel-art-tile-item" key={thumb.id}>
                      <button
                        type="button"
                        className={`pixel-art-thumb pixel-art-checker${selectedTileId === thumb.id ? ' active' : ''}${stampTileId === thumb.id ? ' pixel-art-stamp-armed' : ''}`}
                        aria-label={`Select tile ${thumb.id}`}
                        aria-pressed={selectedTileId === thumb.id}
                        title={activeLayerMode === 'cells'
                          ? 'Click to arm tile stamping; click a cell on the sheet to stamp it'
                          : 'Select tile for placement painting'}
                        onClick={() => {
                          setSelectedTileId(thumb.id);
                          setTileDeletePending(null);
                          // In cells mode a tile click arms stamp mode (the
                          // canvas shows a ghost; click stamps the tile);
                          // tilemap-mode selection keeps painting placements.
                          if (activeLayerMode === 'cells' && !tileEditId) {
                            setStampTileId((current) => (current === thumb.id ? null : thumb.id));
                            if (stampTileId !== thumb.id) {
                              setStatus(`Stamping tile '${thumb.id}' — click a cell, Esc to cancel.`);
                            } else {
                              setStatus('Stamp mode off.');
                            }
                          }
                        }}
                      >
                        <img src={thumb.url} width={thumb.width} height={thumb.height} alt="" />
                        <span className="pixel-art-thumb-id">{thumb.id}</span>
                        {stampTileId === thumb.id && (
                          <span className="pixel-art-stamp-badge" aria-hidden="true">STAMP</span>
                        )}
                      </button>
                      <div className="pixel-art-tile-actions">
                        <button
                          type="button"
                          className="hierarchy-button"
                          aria-label={`Edit tile ${thumb.id}`}
                          onClick={() => startTileEdit(thumb.id)}
                        >
                          Edit
                        </button>
                        <button
                          type="button"
                          className="hierarchy-button"
                          aria-label={`Delete tile ${thumb.id}`}
                          onClick={() => deleteTile(thumb.id)}
                        >
                          {tileDeletePending === thumb.id ? 'Sure?' : 'Del'}
                        </button>
                      </div>
                    </div>
                  ))}
                </div>
              )}
              <div className="pixel-art-brush-row" role="group" aria-label="Tile paint brush">
                <button
                  type="button"
                  className={`hierarchy-button pixel-art-tool-button${brushFlipX ? ' active' : ''}`}
                  aria-label="Flip brush X (X)"
                  aria-pressed={brushFlipX}
                  onClick={() => setBrushFlipX((value) => !value)}
                >
                  Flip X
                </button>
                <button
                  type="button"
                  className={`hierarchy-button pixel-art-tool-button${brushFlipY ? ' active' : ''}`}
                  aria-label="Flip brush Y (Y)"
                  aria-pressed={brushFlipY}
                  onClick={() => setBrushFlipY((value) => !value)}
                >
                  Flip Y
                </button>
                <button
                  type="button"
                  className="hierarchy-button"
                  aria-label="Rotate brush 90 (R)"
                  onClick={() => setBrushRot90((value) => (value + 1) % 4)}
                >
                  Rotate 90°
                </button>
                <span className="console-filter">ROT90 {brushRot90}</span>
              </div>
              </div>
            </div>

            <div className="pixel-art-panel pixel-art-animations" role="group" aria-label="Animations panel">
              <div className="pixel-art-panel-header">
                <span className="micro-label">ANIMATIONS</span>
                <button
                  type="button"
                  className="hierarchy-button"
                  aria-label="New animation"
                  disabled={!doc || doc.cells.length === 0}
                  onClick={openNewAnimForm}
                >
                  New Animation
                </button>
              </div>
              <div className="pixel-art-panel-body">
              <div className="pixel-art-cell-strip">
                <div className="pixel-art-strip-header">
                  <span className="micro-label">CELLS</span>
                  <button type="button" className="hierarchy-button" aria-label="Add cell" onClick={addCell}>
                    Add Cell
                  </button>
                </div>
                <div className="pixel-art-thumb-list" aria-label="Cell strip">
                  {cellThumbs.length === 0 ? (
                    <p className="hierarchy-empty">No cells yet; add one.</p>
                  ) : (
                    cellThumbs.map((thumb, index) => (
                      <button
                        type="button"
                        key={thumb.id}
                        className={`pixel-art-thumb pixel-art-checker${index === activeCellIndex ? ' active' : ''}${animFrameIdSet.has(thumb.id) ? ' pixel-art-anim-frame' : ''}${thumb.id === animHeadId ? ' pixel-art-anim-head' : ''}`}
                        aria-label={`Select cell ${thumb.id}`}
                        aria-pressed={index === activeCellIndex}
                        title="Click to select; right-click to set the selected clip's frames"
                        onClick={() => {
                          // Picker only: selects the animation-frame target
                          // cell; editing happens on the sheet canvas.
                          setActiveCellIndex(index);
                          setTileEditId(null);
                        }}
                        onContextMenu={(event) => {
                          // Right-click opens the frame-target menu for the
                          // selected clip; the sheet canvas's own right-click
                          // tilemap erasing is a separate handler.
                          event.preventDefault();
                          openStripMenu(event.clientX, event.clientY, thumb.id);
                        }}
                      >
                        <img src={thumb.url} width={cellWidth} height={cellHeight} alt="" />
                        <span className="pixel-art-thumb-id">{thumb.id}</span>
                      </button>
                    ))
                  )}
                </div>
              </div>
              {animationNames.length === 0 && !animFormOpen ? (
                <p className="hierarchy-empty">No animations yet; create one from a cell range or a frame list.</p>
              ) : (
                <div className="pixel-art-anim-list" aria-label="Animation clips">
                  {animationNames.map((name) => {
                    const clip = animationsMap[name];
                    const frames = expandAnimationFrames(clip);
                    return (
                      <div className="pixel-art-anim-item" key={name}>
                        <button
                          type="button"
                          className={`pixel-art-anim-select${selectedAnimName === name ? ' active' : ''}`}
                          aria-label={`Select animation ${name}`}
                          aria-pressed={selectedAnimName === name}
                          title={selectedAnimName === name ? 'Click again to deselect' : 'Select for preview'}
                          onClick={() => selectAnimation(name)}
                        >
                          <span className="pixel-art-anim-name">{name}</span>
                          <span className="pixel-art-anim-meta">
                            {frames.length}f · {clipFps(clip)} fps · {clip?.loop || 'loop'}
                          </span>
                        </button>
                        <div className="pixel-art-anim-actions">
                          <button
                            type="button"
                            className="hierarchy-button"
                            aria-label={`Edit animation ${name}`}
                            onClick={() => openAnimEditor(name)}
                          >
                            Edit
                          </button>
                          <button
                            type="button"
                            className="hierarchy-button"
                            aria-label={`Delete animation ${name}`}
                            onClick={() => deleteAnimation(name)}
                          >
                            {animDeletePending === name ? 'Sure?' : 'Del'}
                          </button>
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}

              {selectedAnim && (
                <div className="pixel-art-anim-player" role="group" aria-label="Animation preview player">
                  <div className="pixel-art-anim-preview-wrap">
                    {animPreviewFrame?.url ? (
                      <img
                        className="pixel-art-checker pixel-art-anim-preview"
                        src={animPreviewFrame.url}
                        width={cellWidth * animPreviewZoom}
                        height={cellHeight * animPreviewZoom}
                        alt="Animation preview"
                        aria-label="Animation preview frame"
                      />
                    ) : (
                      <p className="hierarchy-empty">No frames to preview.</p>
                    )}
                  </div>
                  <div className="pixel-art-player-row">
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label={animPlaying ? 'Pause animation' : 'Play animation'}
                      aria-pressed={animPlaying}
                      disabled={selectedAnimFrames.length === 0}
                      onClick={togglePlayback}
                    >
                      {animPlaying ? 'Pause' : 'Play'}
                    </button>
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Step animation previous"
                      disabled={animPlaying || selectedAnimFrames.length === 0}
                      onClick={() => stepAnimation(-1)}
                    >
                      ◀ Step
                    </button>
                    <button
                      type="button"
                      className="hierarchy-button"
                      aria-label="Step animation next"
                      disabled={animPlaying || selectedAnimFrames.length === 0}
                      onClick={() => stepAnimation(1)}
                    >
                      Step ▶
                    </button>
                    <label className="hierarchy-field pixel-art-control pixel-art-anim-fps">
                      <span className="micro-label">FPS</span>
                      <input
                        type="range"
                        min="1"
                        max="30"
                        step="1"
                        aria-label="Animation playback fps"
                        value={Math.min(30, Math.max(1, playbackFps))}
                        onChange={(event) => setPlaybackFps(Math.max(1, Math.round(Number(event.target.value)) || 1))}
                      />
                      <span className="console-filter">{playbackFps} FPS</span>
                    </label>
                    <span className="console-filter" aria-label="Loop mode indicator">
                      {selectedAnimLoop} · FRAME {selectedAnimFrames.length > 0 ? playhead.index + 1 : 0}/{selectedAnimFrames.length}
                    </span>
                    <button
                      type="button"
                      className={`hierarchy-button pixel-art-tool-button${onionSkin ? ' active' : ''}`}
                      aria-label="Onion skin"
                      aria-pressed={onionSkin}
                      onClick={() => setOnionSkin((value) => !value)}
                    >
                      Onion Skin
                    </button>
                  </div>
                </div>
              )}

              {animFormOpen && (
                <form
                  className="pixel-art-anim-form"
                  aria-label={animFormIsNew ? 'New animation definition' : 'Animation definition editor'}
                  onSubmit={(event) => {
                    event.preventDefault();
                    applyAnimForm();
                  }}
                >
                  <label className="hierarchy-field pixel-art-control">
                    <span className="micro-label">NAME</span>
                    <input
                      className="pixel-art-input"
                      aria-label="Animation name"
                      value={animFormName}
                      onChange={(event) => setAnimFormName(event.target.value)}
                    />
                  </label>
                  <div className="pixel-art-mode-row" role="group" aria-label="Animation definition mode">
                    <button
                      type="button"
                      className={`hierarchy-button pixel-art-mode-button${animFormMode === 'range' ? ' active' : ''}`}
                      aria-label="Range definition mode"
                      aria-pressed={animFormMode === 'range'}
                      onClick={() => switchAnimFormMode('range')}
                    >
                      Range
                    </button>
                    <button
                      type="button"
                      className={`hierarchy-button pixel-art-mode-button${animFormMode === 'frames' ? ' active' : ''}`}
                      aria-label="Frames definition mode"
                      aria-pressed={animFormMode === 'frames'}
                      onClick={() => switchAnimFormMode('frames')}
                    >
                      Frames
                    </button>
                  </div>
                  {animFormMode === 'range' ? (
                    <p className="pixel-art-canvas-hint">
                      Range {Math.min(animFormStart, animFormEnd)}–{Math.max(animFormStart, animFormEnd)}
                      {' '}· right-click a cell in the strip and choose &quot;Set as start frame&quot;
                      /&quot;Set as end frame&quot; to change it.
                    </p>
                  ) : (
                    <div className="pixel-art-anim-frames-editor">
                      <div className="pixel-art-anim-frame-actions">
                        <button
                          type="button"
                          className="hierarchy-button"
                          aria-label="Append current cell"
                          disabled={!activeCell}
                          onClick={appendAnimFrame}
                        >
                          Append Current Cell
                        </button>
                      </div>
                      {animFormFrames.length === 0 ? (
                        <p className="hierarchy-empty">No frames yet; append cells in play order.</p>
                      ) : (
                        <ul className="pixel-art-frame-list" aria-label="Animation frames">
                          {animFormFrames.map((frameId, index) => (
                            <li className="pixel-art-frame-chip" key={`${index}-${frameId}`}>
                              <span>#{frameId}</span>
                              <button
                                type="button"
                                className="hierarchy-button"
                                aria-label={`Move animation frame up ${index}`}
                                disabled={index === 0}
                                onClick={() => moveAnimFrame(index, -1)}
                              >
                                ↑
                              </button>
                              <button
                                type="button"
                                className="hierarchy-button"
                                aria-label={`Move animation frame down ${index}`}
                                disabled={index === animFormFrames.length - 1}
                                onClick={() => moveAnimFrame(index, 1)}
                              >
                                ↓
                              </button>
                              <button
                                type="button"
                                className="hierarchy-button"
                                aria-label={`Remove animation frame ${index}`}
                                onClick={() => removeAnimFrame(index)}
                              >
                                ✕
                              </button>
                            </li>
                          ))}
                        </ul>
                      )}
                    </div>
                  )}
                  <div className="pixel-art-anim-range-row">
                    <label className="hierarchy-field pixel-art-control pixel-art-number">
                      <span className="micro-label">FPS</span>
                      <input
                        type="number"
                        className="pixel-art-input"
                        min="1"
                        max="30"
                        step="1"
                        aria-label="Animation definition fps"
                        value={animFormFps}
                        onChange={(event) => setAnimFormFps(Math.max(1, Math.round(Number(event.target.value)) || 8))}
                      />
                    </label>
                    <label className="hierarchy-field pixel-art-control">
                      <span className="micro-label">LOOP</span>
                      <select
                        className="pixel-art-input"
                        aria-label="Animation loop mode"
                        value={animFormLoop}
                        onChange={(event) => setAnimFormLoop(event.target.value)}
                      >
                        {LOOP_MODES.map((mode) => (
                          <option key={mode} value={mode}>{mode}</option>
                        ))}
                      </select>
                    </label>
                  </div>
                  {animFormWarning && <p className="pixel-art-anim-warning" role="status">{animFormWarning}</p>}
                  <div className="pixel-art-anim-form-actions">
                    <button type="submit" className="hierarchy-button" disabled={busy}>
                      {animFormIsNew ? 'Create Animation' : 'Apply Animation'}
                    </button>
                    <button
                      type="button"
                      className="hierarchy-button"
                      onClick={() => {
                        setAnimFormOpen(false);
                        setAnimFormWarning('');
                      }}
                    >
                      Cancel
                    </button>
                  </div>
                </form>
              )}
              </div>
            </div>

            <div className="pixel-art-panel pixel-art-export" role="group" aria-label="Export panel">
              <div className="pixel-art-panel-header">
                <span className="micro-label">EXPORT</span>
              </div>
              <div className="pixel-art-panel-body">
              <input
                className="pixel-art-input"
                aria-label="Export target path"
                value={exportTarget}
                onChange={(event) => setExportTarget(event.target.value)}
                placeholder={defaultExportTarget(doc.name)}
              />
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Export Cell PNG"
                onClick={() => runExport('cell')}
                disabled={busy || !docPath}
              >
                Export Cell PNG
              </button>
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Export Tilemap PNG"
                onClick={() => runExport('tilemap')}
                disabled={busy || !docPath}
              >
                Export Tilemap PNG
              </button>
              <button
                type="button"
                className="hierarchy-button"
                aria-label="Export Sheet Strip"
                onClick={() => runExport('sheet')}
                disabled={busy || !docPath}
              >
                Export Sheet Strip
              </button>
              <p className="pixel-art-canvas-hint">
                Cell export appends `_c&lt;cellId&gt;` before the extension; tilemap export composites
                the whole tilemap with flips/rotations; sheet export writes a horizontal strip.
                Unsaved edits are saved first (exports read the saved file).
              </p>
              </div>
            </div>

            <div className="pixel-art-panel pixel-art-validation">
              <div className="pixel-art-panel-header">
                <span className="micro-label">VALIDATION</span>
              </div>
              <div className="pixel-art-panel-body">
              {validationList.length === 0 ? (
                <p className="hierarchy-empty">No validation errors.</p>
              ) : (
                <ul className="pixel-art-validation-list" aria-label="Validation errors">
                  {validationList.map((item, index) => (
                    <li key={index}>{describeValidationError(item)}</li>
                  ))}
                </ul>
              )}
              </div>
            </div>
          </div>
        </div>
      )}

      {stripMenu && selectedAnim && (
        <div
          className="pixel-art-context-overlay"
          onPointerDown={closeStripMenu}
          onContextMenu={(event) => event.preventDefault()}
        >
          <div
            className="pixel-art-context-menu"
            role="menu"
            aria-label="Cell frame actions"
            style={{ left: stripMenu.x, top: stripMenu.y }}
            onPointerDown={(event) => event.stopPropagation()}
          >
            {stripMenuMode === 'range' ? (
              <>
                <button
                  type="button"
                  className="pixel-art-context-item"
                  role="menuitem"
                  aria-label="Set as start frame"
                  onClick={() => setStripRangeFrame(stripMenu.cellId, true)}
                >
                  Set as start frame
                </button>
                <button
                  type="button"
                  className="pixel-art-context-item"
                  role="menuitem"
                  aria-label="Set as end frame"
                  onClick={() => setStripRangeFrame(stripMenu.cellId, false)}
                >
                  Set as end frame
                </button>
              </>
            ) : (
              <>
                <button
                  type="button"
                  className="pixel-art-context-item"
                  role="menuitem"
                  aria-label="Append to frames"
                  onClick={() => stripAppendFrame(stripMenu.cellId)}
                >
                  Append to frames
                </button>
                <button
                  type="button"
                  className="pixel-art-context-item"
                  role="menuitem"
                  aria-label="Remove from frames"
                  onClick={() => stripRemoveFrame(stripMenu.cellId)}
                >
                  Remove from frames
                </button>
              </>
            )}
          </div>
        </div>
      )}
    </section>
  );
}
