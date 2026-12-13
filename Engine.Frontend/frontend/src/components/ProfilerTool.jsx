import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

const POLL_INTERVAL_MS = 500;

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

function formatMs(value) {
  if (value == null || Number.isNaN(Number(value))) return '—';
  const ms = Number(value);
  if (ms >= 100) return `${ms.toFixed(0)}`;
  if (ms >= 1) return `${ms.toFixed(2)}`;
  return `${ms.toFixed(3)}`;
}

function formatSeconds(value) {
  if (value == null || Number.isNaN(Number(value))) return '—';
  return `${Number(value).toFixed(4)}`;
}

// Sortable columns: the snapshot arrives ordered by totalMs descending from
// the backend, but the panel re-sorts locally so each column can be the
// primary lens (samples, avg/p95/max/total ms, or section name).
const COLUMNS = [
  { id: 'name', label: 'Section', field: 'name', numeric: false, ascDefault: true },
  { id: 'samples', label: 'Samples', field: 'samples', numeric: true, ascDefault: true },
  { id: 'avg', label: 'Avg ms', field: 'averageMs', numeric: true, ascDefault: false },
  { id: 'p95', label: 'P95 ms', field: 'p95Ms', numeric: true, ascDefault: false },
  { id: 'max', label: 'Max ms', field: 'maxMs', numeric: true, ascDefault: false },
  { id: 'total', label: 'Total ms', field: 'totalMs', numeric: true, ascDefault: false },
];

function sectionRows(sections) {
  return Array.isArray(sections) ? sections : [];
}

export default function ProfilerTool() {
  const [stats, setStats] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // Default lens: total ms descending (matches the backend snapshot order).
  const [sort, setSort] = useState({ key: 'total', dir: 'desc' });
  const pollTimer = useRef(null);

  const refresh = useCallback(async () => {
    try {
      const dto = await sendCommand('profiler.stats', {});
      setStats(dto ?? null);
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to read the profiler stats.'));
    }
  }, []);

  // Polled readout: profiler data is pull-based, so the panel polls
  // profiler.stats on a fixed interval instead of subscribing to events.
  useEffect(() => {
    void refresh();
    pollTimer.current = setInterval(() => {
      void refresh();
    }, POLL_INTERVAL_MS);
    return () => {
      if (pollTimer.current) clearInterval(pollTimer.current);
    };
  }, [refresh]);

  const toggleEnabled = useCallback(async (event) => {
    const enabled = event.target.checked;
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('profiler.setEnabled', { enabled });
      // Re-read immediately so the first poll after toggling shows fresh data.
      if (dto?.enabled) await refresh();
      else setStats((previous) => (previous ? { ...previous, enabled: false } : previous));
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to toggle the profiler.'));
    } finally {
      setBusy(false);
    }
  }, [refresh]);

  const resetProfiler = useCallback(async () => {
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('profiler.reset', {});
      setStats(dto ?? null);
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to reset the profiler.'));
    } finally {
      setBusy(false);
    }
  }, []);

  const enabled = Boolean(stats?.enabled);
  const frames = stats?.frames ?? null;
  const last = frames?.last ?? null;
  const frameMs = frames?.frameMs ?? null;
  const deltaSeconds = frames?.deltaSeconds ?? null;
  const sections = sectionRows(stats?.sections);

  const toggleSort = useCallback((event) => {
    const key = event.currentTarget.dataset.column;
    setSort((previous) => {
      if (previous.key === key) {
        return { key, dir: previous.dir === 'asc' ? 'desc' : 'asc' };
      }
      const column = COLUMNS.find((entry) => entry.id === key);
      return { key, dir: column?.ascDefault ? 'asc' : 'desc' };
    });
  }, []);

  const sortedSections = useMemo(() => {
    if (!sections.length) return sections;
    const column = COLUMNS.find((entry) => entry.id === sort.key);
    if (!column) return sections;
    const direction = sort.dir === 'asc' ? 1 : -1;
    return [...sections].sort((a, b) => {
      const av = a?.[column.field];
      const bv = b?.[column.field];
      if (typeof av === 'string' || typeof bv === 'string') {
        return String(av ?? '').localeCompare(String(bv ?? '')) * direction;
      }
      return ((Number(av) || 0) - (Number(bv) || 0)) * direction;
    });
  }, [sections, sort]);

  return (
    <section className="panel profiler-tool" aria-label="Profiler tool">
      <span className="micro-label cyan">ENGINE PROFILER</span>
      {error && <p className="inspector-error">{error}</p>}

      <div className="profiler-controls tool-buttons">
        <label className="profiler-toggle">
          <input
            type="checkbox"
            checked={enabled}
            disabled={busy}
            onChange={toggleEnabled}
          />
          <span>{enabled ? 'RECORDING' : 'OFF'}</span>
        </label>
        <button
          type="button"
          disabled={busy || !enabled}
          onClick={resetProfiler}
        >
          Reset
        </button>
        <span className="muted">{busy ? 'BUSY' : enabled ? 'POLLING' : 'IDLE'}</span>
      </div>

      {enabled && !sections.length && (
        <p className="muted">
          No samples yet — run a scene frame (play mode or headless RunFrames) with the profiler on.
        </p>
      )}

      {frames && (
        <div className="profiler-frames muted">
          <span>
            frames {frames.retained}/{frames.capacity}
          </span>
          <span>
            frame {formatMs(frameMs?.average)}ms avg / {formatMs(frameMs?.p95)}ms p95 /{' '}
            {formatMs(frameMs?.maximum)}ms max
          </span>
          <span>
            delta {formatSeconds(deltaSeconds?.average)}s avg
          </span>
          <span>
            max fixed steps {frames.maxFixedStepsRun ?? 0}
          </span>
          {last && (
            <span>
              last: {formatMs(last.frameMs)}ms, {last.fixedStepsRun} ticks,{' '}
              {formatMs(last.accumulatorRemainingMs)}ms accumulator left,{' '}
              {last.entityCount} entities
            </span>
          )}
        </div>
      )}

      {sections.length > 0 && (
        <div className="profiler-sections-scroll">
          <table className="profiler-sections">
            <thead>
              <tr>
                {COLUMNS.map((column) => {
                  const active = sort.key === column.id;
                  return (
                    <th
                      key={column.id}
                      aria-sort={active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}
                    >
                      <button
                        type="button"
                        className={active ? 'profiler-sort is-active' : 'profiler-sort'}
                        data-column={column.id}
                        onClick={toggleSort}
                        title={`Sort by ${column.label.toLowerCase()}`}
                      >
                        {column.label}
                        <span className="profiler-sort-arrow" aria-hidden="true">
                          {active ? (sort.dir === 'asc' ? '▲' : '▼') : ''}
                        </span>
                      </button>
                    </th>
                  );
                })}
              </tr>
            </thead>
            <tbody>
              {sortedSections.map((section) => (
                <tr key={section.name}>
                  <td className="profiler-name">{section.name}</td>
                  <td>{section.samples}</td>
                  <td>{formatMs(section.averageMs)}</td>
                  <td>{formatMs(section.p95Ms)}</td>
                  <td>{formatMs(section.maxMs)}</td>
                  <td>{formatMs(section.totalMs)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
