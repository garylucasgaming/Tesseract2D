import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['spritesheet.save']);

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function numberValue(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : fallback;
}

// Live mirror of Engine's Spritesheet.ComputeGrid so the canvas reacts while
// editing; the saved round trip recomputes it authoritatively on the backend.
function computeGrid(cellWidth, cellHeight, spacing, margin, textureWidth, textureHeight) {
  if (cellWidth <= 0 || cellHeight <= 0 || textureWidth <= 0 || textureHeight <= 0) {
    return { columns: 0, rows: 0 };
  }

  const stepX = cellWidth + Math.max(0, spacing);
  const stepY = cellHeight + Math.max(0, spacing);
  const columns = Math.max(0, Math.floor(
    (textureWidth - 2 * Math.max(0, margin) + Math.max(0, spacing)) / stepX));
  const rows = Math.max(0, Math.floor(
    (textureHeight - 2 * Math.max(0, margin) + Math.max(0, spacing)) / stepY));
  return { columns, rows };
}

function cellRectangle(index, cellWidth, cellHeight, spacing, margin, columns) {
  if (columns <= 0 || index < 0) return null;
  const column = index % columns;
  const row = Math.floor(index / columns);
  return {
    x: Math.max(0, margin) + column * (cellWidth + Math.max(0, spacing)),
    y: Math.max(0, margin) + row * (cellHeight + Math.max(0, spacing)),
    width: cellWidth,
    height: cellHeight,
  };
}

export default function SpriteEditorTool() {
  const [sheets, setSheets] = useState([]);
  const [selectedPath, setSelectedPath] = useState('');
  const [edit, setEdit] = useState(null);
  const [textureKeys, setTextureKeys] = useState([]);
  const [texturePreview, setTexturePreview] = useState(null);
  const [selectedCell, setSelectedCell] = useState(-1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadSheets();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadSheets is stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const loadSheets = useCallback(async () => {
    setBusy(true);
    try {
      const [list, textures] = await Promise.all([
        sendCommand('spritesheet.list'),
        sendCommand('spritesheet.textures').catch(() => null),
      ]);
      if (!mountedRef.current) return;
      setSheets(Array.isArray(list?.sheets) ? list.sheets : []);
      setTextureKeys(Array.isArray(textures?.keys) ? textures.keys : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list spritesheets.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadSheets();
  }, [loadSheets]);

  const openSheet = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const detail = await sendCommand('spritesheet.get', { path });
      if (!mountedRef.current) return;
      setSelectedPath(detail?.path || path);
      setEdit({
        name: detail?.name || '',
        texturePath: detail?.texturePath || '',
        cellWidth: numberValue(detail?.cellWidth, 32),
        cellHeight: numberValue(detail?.cellHeight, 32),
        spacing: numberValue(detail?.spacing, 0),
        margin: numberValue(detail?.margin, 0),
        slices: Array.isArray(detail?.slices) ? detail.slices : [],
      });
      setTexturePreview({
        width: numberValue(detail?.textureWidth, 0),
        height: numberValue(detail?.textureHeight, 0),
        dataUrl: detail?.textureDataUrl || '',
        issue: detail?.textureIssue || null,
      });
      setSelectedCell(-1);
      setStatus(`Loaded ${detail?.path || path}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${path}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  const startNewSheet = useCallback(() => {
    setError('');
    setSelectedPath('');
    setEdit({
      name: 'NewSheet',
      texturePath: '',
      cellWidth: 32,
      cellHeight: 32,
      spacing: 0,
      margin: 0,
      slices: [],
    });
    setTexturePreview(null);
    setSelectedCell(-1);
    setStatus('New spritesheet (not saved yet)');
  }, []);

  const refreshTexturePreview = useCallback(async (texturePath) => {
    const clean = String(texturePath || '').trim();
    if (!clean) {
      setTexturePreview(null);
      return;
    }

    try {
      const preview = await sendCommand('spritesheet.previewTexture', { texturePath: clean });
      if (!mountedRef.current) return;
      setTexturePreview({
        width: numberValue(preview?.textureWidth, 0),
        height: numberValue(preview?.textureHeight, 0),
        dataUrl: preview?.textureDataUrl || '',
        issue: preview?.textureIssue || null,
      });
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to preview the texture.'));
    }
  }, []);

  const updateEdit = useCallback((patch) => {
    setEdit((current) => (current ? { ...current, ...patch } : current));
  }, []);

  const commitTexturePath = useCallback((value) => {
    updateEdit({ texturePath: value });
    refreshTexturePreview(value);
  }, [refreshTexturePreview, updateEdit]);

  const saveSheet = useCallback(async () => {
    if (!edit) return;
    const name = String(edit.name || '').trim();
    if (!name) {
      setError('Spritesheet name cannot be empty.');
      return;
    }
    if (!String(edit.texturePath || '').trim()) {
      setError('A texture asset key is required.');
      return;
    }
    if (!(edit.cellWidth > 0) || !(edit.cellHeight > 0)) {
      setError('Cell width and height must be greater than zero.');
      return;
    }

    setError('');
    setBusy(true);
    try {
      const saved = await sendCommand('spritesheet.save', {
        relativePath: selectedPath || undefined,
        name,
        texturePath: String(edit.texturePath).trim(),
        cellWidth: numberValue(edit.cellWidth, 0),
        cellHeight: numberValue(edit.cellHeight, 0),
        spacing: numberValue(edit.spacing, 0),
        margin: numberValue(edit.margin, 0),
        slices: (edit.slices || []).map((slice) => ({
          name: String(slice.name || '').trim(),
          index: numberValue(slice.index, 0),
        })),
      });
      if (!mountedRef.current) return;
      const savedPath = saved?.path || '';
      setStatus(`Saved ${savedPath}`);
      await loadSheets();
      if (savedPath) await openSheet(savedPath);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save the spritesheet.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, loadSheets, openSheet, selectedPath]);

  const addSliceForSelectedCell = useCallback(() => {
    if (selectedCell < 0 || !edit) return;
    if (edit.slices.some((slice) => Number(slice.index) === selectedCell)) return;
    updateEdit({
      slices: [...edit.slices, { name: `slice_${selectedCell}`, index: selectedCell }],
    });
  }, [edit, selectedCell, updateEdit]);

  // A35: fill the slice list with every grid cell in row-major order — the
  // one-click setup for sequential animation sheets. Replaces existing slices
  // only after an explicit confirm.
  const autoGenerateSlices = useCallback(() => {
    if (!edit || !texturePreview) {
      setError('Load a texture before auto-generating slices.');
      return;
    }

    const grid = computeGrid(
      numberValue(edit.cellWidth, 0),
      numberValue(edit.cellHeight, 0),
      numberValue(edit.spacing, 0),
      numberValue(edit.margin, 0),
      texturePreview.width,
      texturePreview.height);
    const total = grid.columns * grid.rows;
    if (total <= 0) {
      setError('No grid cells fit in the texture with the current cell size, spacing, and margin.');
      return;
    }

    if (edit.slices.length > 0 &&
        !window.confirm(`Replace all ${edit.slices.length} existing slice(s) with ${total} auto-generated cells?`)) {
      return;
    }

    const generated = [];
    for (let index = 0; index < total; index++) {
      generated.push({ name: `slice_${index}`, index });
    }
    updateEdit({ slices: generated });
    setStatus(`Auto-generated ${total} slices.`);
  }, [edit, texturePreview, updateEdit]);

  const removeSlice = useCallback((index) => {
    if (!edit) return;
    updateEdit({ slices: edit.slices.filter((slice) => Number(slice.index) !== index) });
  }, [edit, updateEdit]);

  const handleCanvasClick = useCallback((event) => {
    if (!edit || !texturePreview) return;
    const { width, height } = texturePreview;
    if (width <= 0 || height <= 0) return;
    const grid = computeGrid(
      numberValue(edit.cellWidth, 0),
      numberValue(edit.cellHeight, 0),
      numberValue(edit.spacing, 0),
      numberValue(edit.margin, 0),
      width,
      height);
    if (grid.columns <= 0 || grid.rows <= 0) return;

    const bounds = event.currentTarget.getBoundingClientRect();
    const x = ((event.clientX - bounds.left) / bounds.width) * width;
    const y = ((event.clientY - bounds.top) / bounds.height) * height;
    const column = Math.floor((x - Math.max(0, numberValue(edit.margin, 0))) /
      (numberValue(edit.cellWidth, 0) + Math.max(0, numberValue(edit.spacing, 0))));
    const row = Math.floor((y - Math.max(0, numberValue(edit.margin, 0))) /
      (numberValue(edit.cellHeight, 0) + Math.max(0, numberValue(edit.spacing, 0))));
    if (column < 0 || row < 0 || column >= grid.columns || row >= grid.rows) {
      setSelectedCell(-1);
      return;
    }

    setSelectedCell(row * grid.columns + column);
  }, [edit, texturePreview]);

  const grid = edit && texturePreview
    ? computeGrid(
      numberValue(edit.cellWidth, 0),
      numberValue(edit.cellHeight, 0),
      numberValue(edit.spacing, 0),
      numberValue(edit.margin, 0),
      texturePreview.width,
      texturePreview.height)
    : { columns: 0, rows: 0 };
  const selectedRect = edit && grid.columns > 0 && selectedCell >= 0
    ? cellRectangle(
      selectedCell,
      numberValue(edit.cellWidth, 0),
      numberValue(edit.cellHeight, 0),
      numberValue(edit.spacing, 0),
      numberValue(edit.margin, 0),
      grid.columns)
    : null;

  return (
    <section className="panel sprite-editor-tool" aria-label="SpriteEditor">
      {error && <div className="hierarchy-error sprite-editor-error" role="alert">{error}</div>}

      <div className="sprite-editor-toolbar">
        <label className="hierarchy-field sprite-editor-control">
          <span className="micro-label">SPRITESHEET</span>
          <select
            className="hierarchy-scene-select"
            aria-label="Select spritesheet"
            value={selectedPath || ''}
            disabled={busy}
            onChange={(event) => {
              const path = event.target.value;
              if (path) openSheet(path);
            }}
          >
            <option value="">{sheets.length ? 'Select a spritesheet…' : 'No .sprsheet files yet'}</option>
            {sheets.map((sheet) => (
              <option key={sheet.path} value={sheet.path}>
                {sheet.name || sheet.path}{sheet.error ? ' (unreadable)' : ''}
              </option>
            ))}
          </select>
        </label>
        <button type="button" className="hierarchy-button" onClick={startNewSheet} disabled={busy}>
          New
        </button>
        <button type="button" className="hierarchy-button" onClick={loadSheets} disabled={busy}>
          Refresh
        </button>
        <button type="button" className="hierarchy-button" onClick={saveSheet} disabled={busy || !edit}>
          Save
        </button>
        <span className="console-filter">{busy ? 'BUSY' : edit ? 'EDITING' : 'EMPTY'}</span>
      </div>

      {!edit ? (
        <p className="hierarchy-empty">
          Select a .sprsheet asset or start a new one. Spritesheets live under the project&apos;s
          Spritesheets assets folder; sprites bind them through SpriteComponent.
        </p>
      ) : (
        <div className="sprite-editor-layout">
          <div className="sprite-editor-canvas-pane">
            <div className="sprite-editor-canvas-wrap" onClick={handleCanvasClick} role="presentation">
              {texturePreview?.dataUrl ? (
                <svg
                  className="sprite-editor-canvas"
                  viewBox={`0 0 ${texturePreview.width} ${texturePreview.height}`}
                  preserveAspectRatio="xMidYMid meet"
                  aria-label="Spritesheet grid preview"
                >
                  <image href={texturePreview.dataUrl} x="0" y="0"
                    width={texturePreview.width} height={texturePreview.height} />
                  {Array.from({ length: grid.columns + 1 }, (_, index) => {
                    const x = Math.max(0, numberValue(edit.margin, 0)) +
                      index * (numberValue(edit.cellWidth, 0) + Math.max(0, numberValue(edit.spacing, 0)));
                    return (
                      <line key={`v${index}`} x1={x} y1={0} x2={x} y2={texturePreview.height}
                        className="sprite-editor-grid-line" />
                    );
                  })}
                  {Array.from({ length: grid.rows + 1 }, (_, index) => {
                    const y = Math.max(0, numberValue(edit.margin, 0)) +
                      index * (numberValue(edit.cellHeight, 0) + Math.max(0, numberValue(edit.spacing, 0)));
                    return (
                      <line key={`h${index}`} x1={0} y1={y} x2={texturePreview.width} y2={y}
                        className="sprite-editor-grid-line" />
                    );
                  })}
                  {selectedRect && (
                    <rect x={selectedRect.x} y={selectedRect.y}
                      width={selectedRect.width} height={selectedRect.height}
                      className="sprite-editor-cell-selected" />
                  )}
                </svg>
              ) : (
                <p className="hierarchy-empty">
                  {texturePreview?.issue === 'not-png'
                    ? 'Texture preview requires a PNG source; grid values stay editable.'
                    : texturePreview?.issue === 'missing'
                      ? 'Texture not found under the project\'s Textures folder.'
                      : 'Set a texture asset key to preview the grid.'}
                </p>
              )}
            </div>
            <p className="sprite-editor-canvas-hint">
              {grid.columns > 0 && grid.rows > 0
                ? `${grid.columns} × ${grid.rows} = ${grid.columns * grid.rows} cells · selected ${selectedCell >= 0 ? `#${selectedCell}` : 'none'}`
                : 'No cells: check cell size and texture dimensions.'}
            </p>
          </div>

          <div className="sprite-editor-side">
            <div className="sprite-editor-grid-controls">
              <label className="hierarchy-field sprite-editor-control">
                <span className="micro-label">NAME</span>
                <input
                  aria-label="Spritesheet name"
                  value={edit.name}
                  onChange={(event) => updateEdit({ name: event.target.value })}
                />
              </label>
              <label className="hierarchy-field sprite-editor-control">
                <span className="micro-label">TEXTURE KEY</span>
                <input
                  aria-label="Texture asset key"
                  list="sprite-editor-texture-keys"
                  value={edit.texturePath}
                  onChange={(event) => updateEdit({ texturePath: event.target.value })}
                  onBlur={(event) => commitTexturePath(event.target.value)}
                />
              </label>
              <datalist id="sprite-editor-texture-keys">
                {textureKeys.map((key) => <option key={key} value={key} />)}
              </datalist>
              <div className="sprite-editor-grid-numbers">
                {[
                  ['CELL W', 'cellWidth'],
                  ['CELL H', 'cellHeight'],
                  ['SPACING', 'spacing'],
                  ['MARGIN', 'margin'],
                ].map(([label, field]) => (
                  <label className="hierarchy-field sprite-editor-control sprite-editor-number" key={field}>
                    <span className="micro-label">{label}</span>
                    <input
                      type="number"
                      min="0"
                      aria-label={`Grid ${field}`}
                      value={edit[field]}
                      onChange={(event) => updateEdit({ [field]: numberValue(event.target.value, 0) })}
                    />
                  </label>
                ))}
              </div>
            </div>

            <div className="sprite-editor-slices">
              <div className="sprite-editor-slices-header">
                <span className="micro-label">NAMED SLICES</span>
                <button
                  type="button"
                  className="hierarchy-button"
                  onClick={addSliceForSelectedCell}
                  disabled={selectedCell < 0 || busy}
                >
                  Add Selected Cell
                </button>
                <button
                  type="button"
                  className="hierarchy-button"
                  onClick={autoGenerateSlices}
                  disabled={busy || !texturePreview}
                  aria-label="Auto-generate slices"
                  title="Fill the slice list with every grid cell in order (row-major) — for sequential animation sheets"
                >
                  Auto-Generate
                </button>
              </div>
              {edit.slices.length === 0 ? (
                <p className="hierarchy-empty">No named slices; sprites can still use raw cell indices.</p>
              ) : (
                <div className="sprite-editor-slice-list">
                  {edit.slices.map((slice) => {
                    const index = numberValue(slice.index, 0);
                    return (
                      <div className="sprite-editor-slice-row" key={index}>
                        <input
                          aria-label={`Name for slice ${index}`}
                          value={slice.name}
                          onChange={(event) => updateEdit({
                            slices: edit.slices.map((candidate) => (candidate === slice
                              ? { ...candidate, name: event.target.value }
                              : candidate)),
                          })}
                        />
                        <span className="muted">#{index}</span>
                        <button
                          type="button"
                          className="hierarchy-button sprite-editor-slice-remove"
                          aria-label={`Remove slice ${index}`}
                          onClick={() => removeSlice(index)}
                        >
                          ×
                        </button>
                      </div>
                    );
                  })}
                </div>
              )}
            </div>
          </div>
        </div>
      )}

      <div className="panel-footer">
        <span>{status || 'READY'}</span>
        <span className="muted">{sheets.length} SHEET(S)</span>
      </div>
    </section>
  );
}
