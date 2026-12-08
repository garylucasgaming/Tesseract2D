import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import { evaluateCurve } from '../curveMath.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['curve.save']);

const MODES = ['Linear', 'MonotoneCubic', 'Smooth'];
const KEY_MODES = ['', ...MODES]; // '' = curve default
const PAD = 36; // svg padding in px

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function finiteNumber(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

// Live mirror of Engine's Curve.Evaluate (shared with the inspector preview)
// so the preview reacts while editing; the saved round trip re-evaluates
// authoritatively on the engine side.
const evaluate = evaluateCurve;

export default function CurveEditorTool() {
  const [curves, setCurves] = useState([]);
  const [selectedPath, setSelectedPath] = useState('');
  const [edit, setEdit] = useState(null);
  const [selectedKey, setSelectedKey] = useState(-1);
  const [dragIndex, setDragIndex] = useState(-1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const mountedRef = useRef(true);
  const svgRef = useRef(null);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadCurves();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadCurves is stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const loadCurves = useCallback(async () => {
    setBusy(true);
    try {
      const list = await sendCommand('curve.list');
      if (!mountedRef.current) return;
      setCurves(Array.isArray(list?.curves) ? list.curves : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list curves.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadCurves();
  }, [loadCurves]);

  const openCurve = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const detail = await sendCommand('curve.get', { path });
      if (!mountedRef.current) return;
      setSelectedPath(detail?.path || path);
      setEdit({
        name: detail?.name || '',
        defaultMode: MODES.includes(detail?.defaultMode) ? detail.defaultMode : 'Smooth',
        keys: Array.isArray(detail?.keys)
          ? detail.keys.map((key) => ({
            time: finiteNumber(key?.time, 0),
            value: finiteNumber(key?.value, 0),
            interpolation: KEY_MODES.includes(key?.interpolation) ? key.interpolation : '',
          }))
          : [],
      });
      setSelectedKey(-1);
      setStatus(`Loaded ${detail?.path || path}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${path}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  const newCurve = useCallback(() => {
    setSelectedPath('');
    setSelectedKey(-1);
    setEdit({
      name: 'NewCurve',
      defaultMode: 'Smooth',
      keys: [
        { time: 0, value: 0, interpolation: '' },
        { time: 1, value: 1, interpolation: '' },
      ],
    });
    setStatus('New curve — save to write the .curve file.');
  }, []);

  const saveCurve = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('curve.save', {
        relativePath: selectedPath || null,
        name: edit.name,
        defaultMode: edit.defaultMode,
        keys: [...edit.keys]
          .sort((a, b) => a.time - b.time)
          .map((key) => ({
            time: key.time,
            value: key.value,
            interpolation: key.interpolation || '',
          })),
      });
      if (!mountedRef.current) return;
      const savedPath = result?.relativePath || selectedPath;
      setSelectedPath(savedPath || '');
      setStatus(`Saved ${savedPath}`);
      await loadCurves();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save curve.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadCurves]);

  // --- viewport mapping -----------------------------------------------------

  const bounds = edit ?? { keys: [] };
  const timeMin = finiteNumber(bounds.timeMin, Math.min(0, ...bounds.keys.map((k) => k.time)));
  const timeMax = finiteNumber(bounds.timeMax, Math.max(1, ...bounds.keys.map((k) => k.time)));
  const valueMin = finiteNumber(bounds.valueMin, Math.min(0, ...bounds.keys.map((k) => k.value)));
  const valueMax = finiteNumber(bounds.valueMax, Math.max(1, ...bounds.keys.map((k) => k.value)));
  const timeSpan = timeMax > timeMin ? timeMax - timeMin : 1;
  const valueSpan = valueMax > valueMin ? valueMax - valueMin : 1;

  const toX = (time) => PAD + ((time - timeMin) / timeSpan) * (1000 - 2 * PAD);
  const toY = (value) => 520 - PAD - ((value - valueMin) / valueSpan) * (520 - 2 * PAD);
  const fromX = (x) => timeMin + ((x - PAD) / (1000 - 2 * PAD)) * timeSpan;
  const fromY = (y) => valueMin + ((520 - PAD - y) / (520 - 2 * PAD)) * valueSpan;

  const previewPath = (() => {
    if (!edit || edit.keys.length < 2) return '';
    const sorted = [...edit.keys].sort((a, b) => a.time - b.time);
    const samples = [];
    for (let i = 0; i < sorted.length - 1; i++) {
      const a = sorted[i];
      const b = sorted[i + 1];
      const steps = 24;
      for (let s = 0; s <= steps; s++) {
        const time = a.time + ((b.time - a.time) * s) / steps;
        samples.push(`${toX(time).toFixed(2)},${toY(evaluate(sorted, time)).toFixed(2)}`);
      }
    }
    return `M ${samples.join(' L ')}`;
  })();

  const svgPoint = useCallback((event) => {
    const rect = svgRef.current?.getBoundingClientRect();
    if (!rect) return null;
    return {
      x: ((event.clientX - rect.left) / rect.width) * 1000,
      y: ((event.clientY - rect.top) / rect.height) * 520,
    };
  }, []);

  const onPointerMove = useCallback((event) => {
    if (dragIndex < 0 || !edit) return;
    const point = svgPoint(event);
    if (!point) return;
    const time = Math.max(timeMin, Math.min(timeMax, fromX(point.x)));
    const value = Math.max(valueMin, Math.min(valueMax, fromY(point.y)));
    setEdit((current) => {
      const keys = current.keys.map((key, index) => (index === dragIndex
        ? { ...key, time, value }
        : key));
      return { ...current, keys };
    });
  }, [dragIndex, edit, timeMin, timeMax, valueMin, valueMax, fromX, fromY, svgPoint]);

  const endDrag = useCallback(() => setDragIndex(-1), []);

  const addKeyAt = useCallback((event) => {
    if (!edit) return;
    const point = svgPoint(event);
    if (!point) return;
    const key = {
      time: Math.max(timeMin, Math.min(timeMax, fromX(point.x))),
      value: Math.max(valueMin, Math.min(valueMax, fromY(point.y))),
      interpolation: '',
    };
    setEdit((current) => ({ ...current, keys: [...current.keys, key] }));
    setSelectedKey(edit.keys.length);
  }, [edit, timeMin, timeMax, valueMin, valueMax, fromX, fromY, svgPoint]);

  const removeSelectedKey = useCallback(() => {
    if (!edit || selectedKey < 0 || edit.keys.length <= 1) return;
    setEdit((current) => {
      const keys = current.keys.filter((_, index) => index !== selectedKey);
      return { ...current, keys };
    });
    setSelectedKey(-1);
  }, [edit, selectedKey]);

  const updateSelected = useCallback((patch) => {
    if (!edit || selectedKey < 0) return;
    setEdit((current) => {
      const keys = current.keys.map((key, index) => (index === selectedKey
        ? { ...key, ...patch }
        : key));
      return { ...current, keys };
    });
  }, [edit, selectedKey]);

  const selected = edit && selectedKey >= 0 && selectedKey < edit.keys.length
    ? edit.keys[selectedKey]
    : null;

  // --- render ---------------------------------------------------------------

  return (
    <section className="panel curve-editor">
      <div className="curve-editor-layout" style={{ display: 'flex', gap: 12, height: '100%' }}>
        <aside style={{ width: 210, flexShrink: 0, overflowY: 'auto' }}>
          <span className="micro-label cyan">CURVES</span>
          <div className="tool-buttons">
            <button type="button" onClick={newCurve} disabled={busy}>New curve</button>
          </div>
          <ul className="curve-list" style={{ listStyle: 'none', padding: 0, margin: '8px 0' }}>
            {curves.map((curve) => (
              <li key={curve.relativePath}>
                <button
                  type="button"
                  onClick={() => openCurve(curve.relativePath)}
                  disabled={busy}
                  style={curve.relativePath === selectedPath ? { fontWeight: 700 } : undefined}
                >
                  {curve.relativePath}
                  {curve.issue ? ` ⚠ ${curve.issue}` : ''}
                </button>
              </li>
            ))}
            {curves.length === 0 && <li className="muted">No .curve files yet.</li>}
          </ul>
        </aside>

        <div style={{ flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', gap: 8 }}>
          {edit ? (
            <>
              <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
                <label>
                  Name{' '}
                  <input
                    value={edit.name}
                    onChange={(event) => setEdit({ ...edit, name: event.target.value })}
                  />
                </label>
                <label>
                  Default mode{' '}
                  <select
                    value={edit.defaultMode}
                    onChange={(event) => setEdit({ ...edit, defaultMode: event.target.value })}
                  >
                    {MODES.map((mode) => <option key={mode} value={mode}>{mode}</option>)}
                  </select>
                </label>
                <button type="button" onClick={saveCurve} disabled={busy}>
                  {selectedPath ? 'Save' : 'Save as new'}
                </button>
              </div>

              <svg
                ref={svgRef}
                viewBox="0 0 1000 520"
                style={{ width: '100%', flex: 1, background: 'var(--t2d-canvas)', borderRadius: 6, touchAction: 'none' }}
                onPointerMove={onPointerMove}
                onPointerUp={endDrag}
                onPointerLeave={endDrag}
                onDoubleClick={addKeyAt}
              >
                <rect
                  x={PAD}
                  y={PAD}
                  width={1000 - 2 * PAD}
                  height={520 - 2 * PAD}
                  style={{ fill: 'var(--bg-input)', stroke: 'var(--border-subtle)' }}
                />
                {previewPath && <path d={previewPath} fill="none" strokeWidth={2} style={{ stroke: 'var(--neon-cyan)' }} />}
                {edit.keys.map((key, index) => (
                  <circle
                    key={index}
                    cx={toX(key.time)}
                    cy={toY(key.value)}
                    r={index === selectedKey ? 8 : 6}
                    style={{
                      fill: index === selectedKey ? 'var(--neon-amber)' : 'var(--neon-cyan)',
                      stroke: 'var(--bg-input)',
                      cursor: 'grab',
                    }}
                    onPointerDown={(event) => {
                      event.preventDefault();
                      setSelectedKey(index);
                      setDragIndex(index);
                    }}
                  />
                ))}
              </svg>

              <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                <label>
                  Time min <input
                    type="number"
                    style={{ width: 70 }}
                    value={timeMin}
                    onChange={(event) => setEdit({ ...edit, timeMin: Number(event.target.value) })}
                  />
                </label>
                <label>
                  Time max <input
                    type="number"
                    style={{ width: 70 }}
                    value={timeMax}
                    onChange={(event) => setEdit({ ...edit, timeMax: Number(event.target.value) })}
                  />
                </label>
                <label>
                  Value min <input
                    type="number"
                    style={{ width: 70 }}
                    value={valueMin}
                    onChange={(event) => setEdit({ ...edit, valueMin: Number(event.target.value) })}
                  />
                </label>
                <label>
                  Value max <input
                    type="number"
                    style={{ width: 70 }}
                    value={valueMax}
                    onChange={(event) => setEdit({ ...edit, valueMax: Number(event.target.value) })}
                  />
                </label>
                <span className="muted">Double-click the canvas to add a key.</span>
              </div>

              {selected ? (
                <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
                  <label>
                    Time <input
                      type="number"
                      style={{ width: 80 }}
                      value={selected.time}
                      onChange={(event) => updateSelected({ time: Number(event.target.value) })}
                    />
                  </label>
                  <label>
                    Value <input
                      type="number"
                      style={{ width: 80 }}
                      value={selected.value}
                      onChange={(event) => updateSelected({ value: Number(event.target.value) })}
                    />
                  </label>
                  <label>
                    Mode{' '}
                    <select
                      value={selected.interpolation}
                      onChange={(event) => updateSelected({ interpolation: event.target.value })}
                    >
                      {KEY_MODES.map((mode) => (
                        <option key={mode} value={mode}>{mode || 'Default'}</option>
                      ))}
                    </select>
                  </label>
                  <button type="button" onClick={removeSelectedKey} disabled={edit.keys.length <= 1}>
                    Delete key
                  </button>
                </div>
              ) : (
                <p className="muted">Select a key to edit time, value, and segment mode.</p>
              )}
            </>
          ) : (
            <p className="muted">Open a curve from the list, or create a new one.</p>
          )}

          {status && <p className="muted">{status}</p>}
          {error && <p style={{ color: 'var(--danger-text)' }}>{error}</p>}
        </div>
      </div>
    </section>
  );
}
