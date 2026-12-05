import { useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

export default function BuildTool() {
  const [targets, setTargets] = useState([]);
  const [selectedId, setSelectedId] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState(null);

  useEffect(() => {
    let active = true;
    sendCommand('build.targets.list')
      .then((dto) => {
        if (!active) return;
        const list = Array.isArray(dto?.targets) ? dto.targets : [];
        setTargets(list);
        setSelectedId((current) => (
          current || list.find((target) => target.available)?.id || list[0]?.id || ''
        ));
      })
      .catch((failure) => {
        if (active) setError(failureMessage(failure, 'Could not list build targets.'));
      });
    return () => {
      active = false;
    };
  }, []);

  const selected = targets.find((target) => target.id === selectedId);
  const canBuild = Boolean(selected?.available) && !busy;

  const run = useCallback(async () => {
    if (!selectedId) return;
    setBusy(true);
    setError('');
    setResult(null);
    try {
      const dto = await sendCommand('build.run', { target: selectedId });
      setResult(dto);
      if (!dto?.success) setError(dto?.message || 'The build failed.');
    } catch (failure) {
      setError(failureMessage(failure, 'The build failed.'));
    } finally {
      setBusy(false);
    }
  }, [selectedId]);

  // The packaged exe path is a button, like the Scripts tool's "Created" paths:
  // it asks the backend to reveal the package in File Explorer. The backend
  // re-derives the path from the open project and the target id.
  const reveal = useCallback(async () => {
    if (!result?.success) return;
    try {
      await sendCommand('build.reveal', { target: result.targetId });
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, 'Could not open the package in File Explorer.'));
    }
  }, [result?.success, result?.targetId]);

  return (
    <section className="panel build-tool" aria-label="Build tool">
      <span className="micro-label cyan">PACKAGE PROJECT</span>

      <div className="build-targets" role="radiogroup" aria-label="Build targets">
        {targets.map((target) => (
          <label
            className={`build-target${target.id === selectedId ? ' is-selected' : ''}`}
            key={target.id}
          >
            <input
              type="radio"
              name="build-target"
              value={target.id}
              checked={target.id === selectedId}
              disabled={busy}
              aria-label={`Build target ${target.title}`}
              onChange={() => setSelectedId(target.id)}
            />
            <span className="build-target-copy">
              <span className="build-target-title">{target.title}</span>
              <span className="build-meta">{target.description}</span>
              {!target.available && (
                <span className="build-meta build-unavailable">
                  {target.unavailableReason || 'Unavailable for this project.'}
                </span>
              )}
            </span>
          </label>
        ))}
        {!targets.length && !error && <span className="muted">Loading build targets…</span>}
      </div>

      <button
        type="button"
        className="build-run"
        aria-label="Run build"
        disabled={!canBuild}
        onClick={() => void run()}
      >
        {busy ? 'BUILDING…' : 'Build package'}
      </button>

      {error && <p className="inspector-error" role="alert">{error}</p>}

      {result && (
        <div className="build-result" role="status" aria-label="Build result">
          <span className="micro-label">{result.success ? 'PACKAGE READY' : 'PACKAGE FAILED'}</span>
          {result.success ? (
            <button
              type="button"
              className="build-exe-link"
              aria-label="Show the package in File Explorer"
              onClick={() => void reveal()}
            >
              <code className="build-exe">{result.executablePath}</code>
            </button>
          ) : (
            <code className="build-exe">{result.outputDirectory}</code>
          )}
          {result.outputLog && <pre className="build-log">{result.outputLog}</pre>}
        </div>
      )}
    </section>
  );
}
