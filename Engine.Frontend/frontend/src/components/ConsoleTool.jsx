import { useCallback, useEffect, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const MAX_LINES = 500;
const LEVELS = ['All', 'Info', 'Warning', 'Error', 'Print'];
const RUNTIME_POLL_INTERVAL_MS = 1000;

function formatTime(timestamp) {
  if (!timestamp) return '--:--:--';
  const date = new Date(timestamp);
  return Number.isNaN(date.getTime()) ? String(timestamp) : date.toLocaleTimeString();
}

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

function normalizeLevel(severity) {
  const value = String(severity || '').toLowerCase();
  if (value === 'warn' || value === 'warning') return 'Warning';
  if (value === 'error') return 'Error';
  if (value === 'print') return 'Print';
  return 'Info';
}

function matchesFilter(entry, query, level) {
  if (level !== 'All' && normalizeLevel(entry.severity) !== level) return false;
  if (!query) return true;
  return [entry.message, entry.source, entry.category]
    .some((value) => String(value ?? '').toLowerCase().includes(query));
}

export default function ConsoleTool() {
  const [lines, setLines] = useState([]);
  const [query, setQuery] = useState('');
  const [level, setLevel] = useState('All');
  // Runtime console (debug tools plan, Tool 5): the polled console.status
  // snapshot drives the runtime command row; console.exec routes the typed
  // command string to the live runtime GameHost through the backend bridge.
  const [runtime, setRuntime] = useState(null);
  const [runtimeCommand, setRuntimeCommand] = useState('');
  const [runtimeBusy, setRuntimeBusy] = useState(false);
  const [runtimeError, setRuntimeError] = useState('');

  useEffect(() => {
    let active = true;
    sendCommand('log.replay')
      .then((entries) => {
        if (active && Array.isArray(entries)) {
          setLines(entries.slice(-MAX_LINES));
        }
      })
      .catch(() => {
        // An empty replay is fine; live events still populate the console.
      });

    const stop = subscribe((envelope) => {
      if (envelope.name !== 'LogEntryReceived' || !envelope.payload) return;
      setLines((current) => [...current, envelope.payload].slice(-MAX_LINES));
    });

    return () => {
      active = false;
      stop();
    };
  }, []);

  // Polled readout (same mechanism as the profiler/test-runner panels):
  // console.status is pull-based, so the runtime row polls it on a fixed
  // interval instead of subscribing to events.
  useEffect(() => {
    let active = true;
    const refresh = () => {
      sendCommand('console.status', {})
        .then((status) => {
          if (active) setRuntime(status ?? null);
        })
        .catch(() => {
          if (active) setRuntime(null);
        });
    };
    refresh();
    const timer = setInterval(refresh, RUNTIME_POLL_INTERVAL_MS);
    return () => {
      active = false;
      clearInterval(timer);
    };
  }, []);

  const toggleRuntime = useCallback(async (event) => {
    const enabled = event.target.checked;
    setRuntimeBusy(true);
    setRuntimeError('');
    try {
      const status = await sendCommand('console.setEnabled', { enabled });
      setRuntime(status ?? null);
    } catch (failure) {
      setRuntimeError(failureMessage(failure, 'Failed to toggle the runtime console.'));
    } finally {
      setRuntimeBusy(false);
    }
  }, []);

  const appendRuntimeOutput = (text, result) => {
    const ok = Boolean(result?.ok);
    const output = String(result?.output ?? '');
    setLines((current) => [...current, {
      timestamp: Date.now(),
      severity: ok ? 'info' : 'warning',
      source: 'runtime',
      category: 'command',
      message: `> ${text}${output ? ` — ${output}` : ''}`,
    }].slice(-MAX_LINES));
  };

  const runRuntimeCommand = useCallback(async () => {
    const text = runtimeCommand.trim();
    if (!text) return;
    setRuntimeBusy(true);
    setRuntimeError('');
    try {
      const result = await sendCommand('console.exec', { command: text });
      appendRuntimeOutput(text, result);
      setRuntimeCommand('');
    } catch (failure) {
      setRuntimeError(failureMessage(failure, 'Failed to execute the runtime command.'));
    } finally {
      setRuntimeBusy(false);
    }
  }, [runtimeCommand]);

  const runtimeEnabled = Boolean(runtime?.enabled);
  const runtimeHostAvailable = Boolean(runtime?.hostAvailable);
  let runtimeNote = '';
  if (!runtime) {
    runtimeNote = 'Runtime console status unavailable.';
  } else if (!runtimeEnabled) {
    runtimeNote = 'Runtime console tool is off — enable it with the toggle (seeded by TESSERACT2D_TOOL_RUNTIME_CONSOLE).';
  } else if (!runtimeHostAvailable) {
    runtimeNote = 'No live runtime host — open a project scene first.';
  }
  const runtimeDisabled = runtimeBusy || !runtimeEnabled || !runtimeHostAvailable;

  const visibleLines = lines.filter((entry) => matchesFilter(entry, query, level));

  return (
    <section className="panel console-panel live-console console-tool">
      <div className="console-toolbar">
        <span className="console-count" aria-live="polite">
          {visibleLines.length} / {lines.length} · MAX {MAX_LINES}
        </span>
        <label className="console-search">
          <span className="micro-label">Search log</span>
          <input
            type="text"
            aria-label="Search log"
            placeholder="Message, source or category"
            value={query}
            // No trim(): stripping the trailing space per keystroke makes
            // multi-word queries ("foo bar") impossible to type.
            onChange={(event) => setQuery(event.target.value.toLowerCase())}
          />
        </label>
        <fieldset className="console-levels" aria-label="Log level">
          <legend className="micro-label">Log level</legend>
          {LEVELS.map((choice) => (
            <button
              key={choice}
              type="button"
              className={`console-level ${level === choice ? 'active' : ''}`}
              aria-pressed={level === choice}
              onClick={() => setLevel(choice)}
            >
              {choice}
            </button>
          ))}
        </fieldset>
      </div>
      <div className="console-runtime">
        <label className="console-runtime-toggle">
          <input
            type="checkbox"
            checked={runtimeEnabled}
            disabled={runtimeBusy}
            onChange={toggleRuntime}
          />
          <span>{runtimeEnabled ? 'RUNTIME ON' : 'RUNTIME OFF'}</span>
        </label>
        <input
          type="text"
          className="console-runtime-input"
          aria-label="Runtime command"
          placeholder={runtimeEnabled && runtimeHostAvailable ? 'Runtime command (e.g. scene.reload)' : 'Runtime console unavailable'}
          value={runtimeCommand}
          disabled={runtimeDisabled}
          onChange={(event) => setRuntimeCommand(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') void runRuntimeCommand();
          }}
        />
        <button
          type="button"
          className="console-runtime-run"
          disabled={runtimeDisabled || !runtimeCommand.trim()}
          onClick={() => void runRuntimeCommand()}
        >
          Run
        </button>
      </div>
      {runtimeError && <p className="muted console-runtime-note console-runtime-error">{runtimeError}</p>}
      {runtimeNote && <p className="muted console-runtime-note">{runtimeNote}</p>}
      <div className="console-lines" aria-live="polite">
        {visibleLines.length === 0 ? (
          <p className="muted empty-note console-empty">
            {lines.length === 0 ? 'Waiting for engine log entries.' : 'No matching log entries.'}
          </p>
        ) : (
          visibleLines.map((entry, index) => (
            <div className="console-line" key={`${entry.timestamp || 'entry'}-${index}`}>
              <span className="console-time">{formatTime(entry.timestamp)}</span>
              <span className={`console-kind ${String(entry.severity || '').toLowerCase()}`}>●</span>
              <span className="console-source">{entry.source || 'engine'}</span>
              <span className={`console-message ${normalizeLevel(entry.severity).toLowerCase()}`}>{entry.message || ''}</span>
            </div>
          ))
        )}
      </div>
    </section>
  );
}
