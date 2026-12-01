import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['MapTileChanged', 'MapPaintModeChanged']);
const SELF_SOURCES = new Set(['map.list', 'map.select', 'map.tile.select', 'map.tile.size', 'map.paint.mode.set']);
const TEXTURE_DATA_URL_PREFIX = 'data:image/png;base64,';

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
  const [tileSize, setTileSize] = useState(32);
  const [scale, setScale] = useState(1);
  const [selectedTileIndex, setSelectedTileIndex] = useState(-1);
  const [selectedRowId, setSelectedRowId] = useState('');
  const [value, setValue] = useState(0);
  const [paintMode, setPaintMode] = useState(false);
  const [paintX, setPaintX] = useState(0);
  const [paintY, setPaintY] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const mountedRef = useRef(true);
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
      const nextTileIndex = nextPicker.selectedTileIndex == null
        ? -1
        : numberValue(nextPicker.selectedTileIndex, -1);
      setSelectedTileIndex(nextTileIndex);
      setSelectedRowId(nextPicker.selectedRowId ?? '');
      setValue(numberValue(nextPicker.values?.[nextTileIndex], nextTileIndex));
      setPaintMode(nextPicker.paintMode === true);
    }
    return nextPicker;
  }, []);

  const refresh = useCallback(async (preferredMap) => {
    const maps = await sendCommand('map.list');
    if (!mountedRef.current) return maps;

    setList(maps);
    readPicker(maps);
    const name = preferredMap || maps?.activeMapName || maps?.maps?.[0]?.name || '';
    setMapName(name);
    if (name) {
      const selected = await sendCommand('map.select', { mapName: name });
      readPicker(selected);
    }
    return maps;
  }, [readPicker]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      refresh().catch((failure) => {
        if (mountedRef.current) setError(failureMessage(failure, 'Failed to refresh the tilemap.'));
      });
    });

    refresh().catch((failure) => {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to load maps.'));
    });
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

  const chooseMap = useCallback((name) => {
    setMapName(name);
    run(async () => {
      const selected = await sendCommand('map.select', { mapName: name });
      readPicker(selected);
    }, `Failed to select map '${name}'.`);
  }, [readPicker, run]);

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

  const togglePaintMode = useCallback(() => {
    run(async () => {
      if (!paintMode) {
        await sendCommand('viewport.mode.set', { mode: 'TilePaint' });
      }
      const dto = await sendCommand('map.paint.mode.set', { enabled: !paintMode });
      readPicker(dto);
    }, 'Failed to change paint mode.');
  }, [paintMode, readPicker, run]);

  const paintCell = useCallback(() => {
    run(async () => {
      await sendCommand('map.tile.paint', {
        x: numberValue(paintX, 0),
        y: numberValue(paintY, 0),
      });
    }, 'Failed to paint the tile.');
  }, [paintX, paintY, run]);

  const maps = Array.isArray(list?.maps) ? list.maps : [];
  const rowIds = Array.isArray(picker?.rowIds) ? picker.rowIds : [];
  const rowNames = Array.isArray(picker?.rowNames) ? picker.rowNames : [];
  const tileSizePixels = Math.max(1, numberValue(tileSize, 32));
  const cellPixels = Math.max(1, numberValue(picker?.cellPixels, tileSizePixels * numberValue(scale, 1)));
  const textureWidth = numberValue(picker?.textureWidth, 0);
  const textureHeight = numberValue(picker?.textureHeight, 0);
  const sheetColumns = textureWidth > 0 ? Math.max(1, Math.floor(textureWidth / tileSizePixels)) : 8;
  const sheetRows = textureHeight > 0 ? Math.max(1, Math.floor(textureHeight / tileSizePixels)) : 4;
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
      <div className="tile-picker" aria-label="Tile picker">
        <label className="tilemap-field">
          <span>Select map</span>
          <select
            className="tilemap-map-select"
            aria-label="Select map"
            value={mapName}
            onChange={(event) => chooseMap(event.target.value)}
          >
            {maps.length === 0 && <option value="">No maps</option>}
            {maps.map((map) => (
              <option key={map.name} value={map.name}>{map.name}</option>
            ))}
          </select>
        </label>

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
        </div>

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
                width: cellPixels,
                height: cellPixels,
                backgroundImage: textureImage,
                backgroundSize: `${sheetColumns * cellPixels}px ${sheetRows * cellPixels}px`,
                backgroundPosition: `-${(index % sheetColumns) * cellPixels}px -${Math.floor(index / sheetColumns) * cellPixels}px`,
              }}
              aria-label={`Select tile ${index}`}
              onClick={() => selectTile(index)}
            >
              {index === selectedTileIndex && selectedValue !== null
                ? <span className="tile-value-overlay">{selectedValue}</span>
                : null}
            </button>
          ))}
        </div>

        <div className="tile-value-editor" aria-label="Tile value">
          <label className="tilemap-field">
            <span>Tile value</span>
            <input
              type="number"
              aria-label="Tile value"
              value={value}
              onChange={(event) => setValue(event.target.value)}
            />
          </label>
          <button type="button" aria-label="Set tile value" onClick={commitTileValue} disabled={busy}>
            Set tile value
          </button>
        </div>

        <div className="tilemap-paint-form">
          <label className="tilemap-field">
            <span>Grid Column</span>
            <input type="number" aria-label="Grid Column" value={paintX} onChange={(event) => setPaintX(event.target.value)} />
          </label>
          <label className="tilemap-field">
            <span>Grid Row</span>
            <input type="number" aria-label="Grid Row" value={paintY} onChange={(event) => setPaintY(event.target.value)} />
          </label>
          <button type="button" aria-label="Paint grid cell" onClick={paintCell} disabled={busy}>
            Paint grid cell
          </button>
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

      {error && (
        <div className="tilemap-error" role="alert">
          {error}
        </div>
      )}
    </section>
  );
}
