import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

const POLL_INTERVAL_MS = 1000;

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

// Long-running design: dotnet test takes minutes, so the panel polls
// testrunner.status after kicking the run off; the run command itself returns
// immediately after the backend spawns the process.
export default function TestRunnerTool() {
  const [projects, setProjects] = useState([]);
  const [status, setStatus] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const pollTimer = useRef(null);

  const refreshStatus = useCallback(async () => {
    try {
      const dto = await sendCommand('testrunner.status', {});
      setStatus(dto ?? null);
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to read the test runner status.'));
    }
  }, []);

  const refreshList = useCallback(async () => {
    try {
      const dto = await sendCommand('testrunner.list', {});
      setProjects(Array.isArray(dto?.projects) ? dto.projects : []);
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to list the test projects.'));
    }
  }, []);

  useEffect(() => {
    void refreshList();
    void refreshStatus();
    pollTimer.current = setInterval(() => {
      void refreshStatus();
    }, POLL_INTERVAL_MS);
    return () => {
      if (pollTimer.current) clearInterval(pollTimer.current);
    };
  }, [refreshList, refreshStatus]);

  const toggleEnabled = useCallback(async (event) => {
    const enabled = event.target.checked;
    setBusy(true);
    setError('');
    try {
      await sendCommand('testrunner.setEnabled', { enabled });
      await Promise.all([refreshList(), refreshStatus()]);
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to toggle the test runner.'));
    } finally {
      setBusy(false);
    }
  }, [refreshList, refreshStatus]);

  const runProject = useCallback(async (projectId) => {
    setBusy(true);
    setError('');
    try {
      await sendCommand('testrunner.run', { project: projectId });
      await refreshStatus();
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to start the test run.'));
      await refreshStatus();
    } finally {
      setBusy(false);
    }
  }, [refreshStatus]);

  const enabled = Boolean(status?.enabled);
  const run = status?.run ?? null;
  const running = Boolean(run?.phase === 'running');
  const results = run?.results ?? null;
  const failedTests = Array.isArray(results?.failedTests) ? results.failedTests : [];

  return (
    <section className="panel test-runner-tool" aria-label="Test Runner tool">
      <span className="micro-label cyan">TEST RUNNER</span>
      {error && <p className="inspector-error">{error}</p>}

      <div className="test-runner-controls tool-buttons">
        <label className="test-runner-toggle">
          <input
            type="checkbox"
            checked={enabled}
            disabled={busy}
            onChange={toggleEnabled}
          />
          <span>{enabled ? 'RUNS ENABLED' : 'OFF'}</span>
        </label>
        <span className="muted">{running ? 'RUNNING' : 'IDLE'}</span>
      </div>

      {run && run.phase !== 'idle' && (
        <div className="test-runner-run muted">
          <span>
            {run.phase === 'running'
              ? `running ${run.project ?? ''}…`
              : `${run.project ?? ''}: ${run.phase}`}
          </span>
          {run.exitCode != null && <span>exit code {run.exitCode}</span>}
          {results && (
            <span>
              passed {results.passed} / failed {results.failed} / skipped {results.skipped}
            </span>
          )}
        </div>
      )}

      {run?.error && <p className="inspector-error">{run.error}</p>}

      <ul className="test-runner-projects">
        {projects.map((project) => (
          <li key={project.id} className="test-runner-project">
            <span className="test-runner-project-name">{project.id}</span>
            <button
              type="button"
              disabled={busy || !enabled || running}
              onClick={() => void runProject(project.id)}
            >
              Run
            </button>
          </li>
        ))}
      </ul>

      {failedTests.length > 0 && (
        <div className="test-runner-failures">
          <span className="micro-label">FAILING TESTS ({failedTests.length})</span>
          <ul>
            {failedTests.map((name) => (
              <li key={name}>{name}</li>
            ))}
          </ul>
        </div>
      )}

      {run?.outputTail && (
        <pre className="test-runner-output">{run.outputTail}</pre>
      )}
    </section>
  );
}
