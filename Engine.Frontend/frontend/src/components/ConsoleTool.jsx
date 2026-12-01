import { useEffect, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const MAX_LINES = 500;
const LEVELS = ['All', 'Info', 'Warning', 'Error', 'Print'];

function formatTime(timestamp) {
  if (!timestamp) return '--:--:--';
  const date = new Date(timestamp);
  return Number.isNaN(date.getTime()) ? String(timestamp) : date.toLocaleTimeString();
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
            onChange={(event) => setQuery(event.target.value.trim().toLowerCase())}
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
