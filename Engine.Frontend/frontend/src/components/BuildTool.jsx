import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

const STAGE_LABELS = {
  queued: 'Queued…',
  content: 'Building content…',
  publish: 'Publishing package…',
};

export default function BuildTool() {
  const [targets, setTargets] = useState([]);
  const [loadingTargets, setLoadingTargets] = useState(true);
  const [selectedId, setSelectedId] = useState('');
  const [job, setJob] = useState(null); // { jobId, state, stage } while running
  const [error, setError] = useState('');
  const [result, setResult] = useState(null);
  const jobRef = useRef(null);
  const cancelTargetsRef = useRef(null);

  useEffect(() => {
    jobRef.current = job;
  }, [job]);

  // A tool window's request/response round trip can get lost (the editor busy
  // while the window opens), which used to leave "Loading build targets…" on
  // screen forever. The target list load therefore runs under a watchdog: if
  // nothing settles within 10 seconds the body surfaces a recoverable error
  // with a retry instead of a pending label.
  const loadTargets = useCallback(() => {
    cancelTargetsRef.current?.();
    let active = true;
    let timer = 0;
    const settle = () => {
      active = false;
      clearTimeout(timer);
    };
    timer = setTimeout(() => {
      if (active) {
        active = false;
        setLoadingTargets(false);
        setError('The build target list did not load. The editor may be busy — retry.');
      }
    }, 10000);
    cancelTargetsRef.current = settle;
    setLoadingTargets(true);
    setError('');
    sendCommand('build.targets.list')
      .then((dto) => {
        const wasActive = active;
        settle();
        if (!wasActive) return;
        const list = Array.isArray(dto?.targets) ? dto.targets : [];
        setTargets(list);
        setLoadingTargets(false);
        setSelectedId((current) => (
          current || list.find((target) => target.available)?.id || list[0]?.id || ''
        ));
      })
      .catch((failure) => {
        const wasActive = active;
        settle();
        if (!wasActive) return;
        setLoadingTargets(false);
        setError(failureMessage(failure, 'Could not list build targets.'));
      });
  }, []);

  useEffect(() => {
    loadTargets();
    // A tool reload mid-job resyncs from the backend instead of assuming idle.
    let statusActive = true;
    sendCommand('build.jobs.status')
      .then((dto) => {
        if (!statusActive) return;
        const status = dto?.job;
        if (status?.state === 'queued' || status?.state === 'running') {
          setJob({ jobId: status.jobId, state: status.state, stage: status.stage });
        }
      })
      .catch(() => {});
    return () => {
      statusActive = false;
      cancelTargetsRef.current?.();
    };
  }, [loadTargets]);

  // Build jobs report progress and completion from the backend's job thread,
  // so the body listens on the event bridge instead of polling status.
  useEffect(() => subscribe((envelope) => {
    const payload = envelope?.payload;
    if (envelope?.name === 'BuildJobUpdated' && payload?.jobId === jobRef.current?.jobId) {
      setJob((current) => current && {
        ...current,
        state: payload.state || current.state,
        stage: payload.stage || current.stage,
      });
    } else if (envelope?.name === 'BuildJobCompleted' && payload?.jobId === jobRef.current?.jobId) {
      setJob(null);
      setResult({
        success: Boolean(payload.success),
        message: payload.message || '',
        targetId: payload.target || '',
        executablePath: payload.executablePath || '',
        outputDirectory: payload.outputDirectory || '',
        outputLog: payload.outputLog || '',
      });
      if (!payload.success) setError(payload.message || 'The build failed.');
    }
  }), []);

  const busy = job !== null;
  const selected = targets.find((target) => target.id === selectedId);
  const canBuild = Boolean(selected?.available) && !busy;

  const run = useCallback(async () => {
    if (!selectedId) return;
    setError('');
    setResult(null);
    try {
      const dto = await sendCommand('build.jobs.start', { kind: 'package', target: selectedId });
      setJob({ jobId: dto?.jobId, state: 'queued', stage: 'queued' });
    } catch (failure) {
      setError(failureMessage(failure, 'The build failed.'));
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
        {!targets.length && loadingTargets && <span className="muted">Loading build targets…</span>}
        {!targets.length && !loadingTargets && !error && (
          <span className="muted">No build targets are available for this project.</span>
        )}
        {!targets.length && !loadingTargets && error && (
          <button
            type="button"
            aria-label="Retry loading build targets"
            style={{
              minHeight: 24,
              padding: '2px 8px',
              border: '1px solid var(--t2d-border-active)',
              borderRadius: 6,
              color: 'var(--t2d-text-primary)',
              background: 'color-mix(in srgb, var(--t2d-cyan) 10%, transparent)',
              font: 'inherit',
              fontSize: 10,
              cursor: 'pointer',
              alignSelf: 'flex-start',
            }}
            onClick={() => loadTargets()}
          >
            Retry
          </button>
        )}
      </div>

      <button
        type="button"
        className="build-run"
        aria-label="Run build"
        disabled={!canBuild}
        onClick={() => void run()}
      >
        {busy ? (STAGE_LABELS[job?.stage] || 'BUILDING…') : 'Build package'}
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
