import { useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';

const MIN_CLIENTS = 1;
const MAX_CLIENTS = 8;
// Spawned-instances state is pull-based (backend tracks the Process objects it
// launched), so the list refreshes on a fixed poll like the console/profiler
// panels instead of subscribing to events.
const LIST_POLL_INTERVAL_MS = 2000;

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

function formatTime(startedAt) {
  const date = new Date(startedAt);
  return Number.isNaN(date.getTime()) ? String(startedAt) : date.toLocaleTimeString();
}

export default function MultiplayerTestTool() {
  const [count, setCount] = useState(2);
  const [extraArgs, setExtraArgs] = useState('');
  const [instances, setInstances] = useState([]);
  const [artifactPath, setArtifactPath] = useState('');
  const [spawning, setSpawning] = useState(false);
  const [stopping, setStopping] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const refresh = useCallback(() => {
    sendCommand('multiplayer.test.listSpawned')
      .then((dto) => {
        setInstances(Array.isArray(dto?.instances) ? dto.instances : []);
        setArtifactPath(dto?.executablePath || '');
      })
      .catch(() => {
        // A lost poll leaves the last snapshot on screen; the next tick retries.
      });
  }, []);

  useEffect(() => {
    refresh();
    const timer = setInterval(refresh, LIST_POLL_INTERVAL_MS);
    return () => clearInterval(timer);
  }, [refresh]);

  const spawn = useCallback(async () => {
    setSpawning(true);
    setError('');
    setNotice('');
    try {
      const dto = await sendCommand('multiplayer.test.spawnClients', {
        count,
        extraArgs: extraArgs || undefined,
      });
      setInstances((current) => [
        ...current,
        ...(Array.isArray(dto?.spawned) ? dto.spawned : []),
      ]);
      setArtifactPath(dto?.executablePath || artifactPath);
      setNotice(dto?.message || 'Instances launched.');
    } catch (failure) {
      setError(failureMessage(failure, 'Could not spawn the game instances.'));
    } finally {
      setSpawning(false);
    }
  }, [count, extraArgs, artifactPath]);

  const stopAll = useCallback(async () => {
    setStopping(true);
    setError('');
    setNotice('');
    try {
      const dto = await sendCommand('multiplayer.test.stopAll');
      setInstances([]);
      const stopped = dto?.stopped ?? 0;
      const alreadyExited = dto?.alreadyExited ?? 0;
      setNotice(`Stopped ${stopped} instance${stopped === 1 ? '' : 's'}`
        + (alreadyExited > 0 ? ` (${alreadyExited} had already exited).` : '.'));
    } catch (failure) {
      setError(failureMessage(failure, 'Could not stop the spawned instances.'));
    } finally {
      setStopping(false);
    }
  }, []);

  const aliveCount = instances.filter((instance) => instance.alive).length;
  const hasProject = Boolean(artifactPath);

  return (
    <section className="panel multiplayer-test-tool" aria-label="Multiplayer test tool">
      <span className="micro-label cyan">MULTIPLAYER TEST</span>

      <p className="muted multiplayer-test-help">
        Spawn copies of your packaged DesktopGL game for manual connection
        testing. Build the package first (Build tool), then spawn instances:
        host a session in one (<code>NetworkSession.Host</code>) and connect
        from the others (<code>NetworkSession.Connect</code>) using typed
        addresses. No instance auto-connects — your gameplay code drives it.
      </p>

      <div className="multiplayer-test-controls">
        <label className="multiplayer-test-count">
          <span>Instances</span>
          <select
            aria-label="Number of game instances to spawn"
            value={count}
            disabled={spawning}
            onChange={(event) => setCount(Number(event.target.value))}
          >
            {Array.from({ length: MAX_CLIENTS - MIN_CLIENTS + 1 }, (_, index) => index + MIN_CLIENTS)
              .map((value) => (
                <option key={value} value={value}>{value}</option>
              ))}
          </select>
        </label>
        <label className="multiplayer-test-args">
          <span>Extra arguments</span>
          <input
            type="text"
            aria-label="Extra command-line arguments passed to every instance"
            placeholder="optional pass-through args"
            value={extraArgs}
            disabled={spawning}
            onChange={(event) => setExtraArgs(event.target.value)}
          />
        </label>
      </div>

      <div className="multiplayer-test-buttons">
        <button
          type="button"
          aria-label="Spawn game instances"
          disabled={spawning || !hasProject}
          onClick={() => void spawn()}
        >
          {spawning ? 'Spawning…' : `Spawn ${count} instance${count === 1 ? '' : 's'}`}
        </button>
        <button
          type="button"
          aria-label="Stop all spawned game instances"
          disabled={stopping || instances.length === 0}
          onClick={() => void stopAll()}
        >
          {stopping ? 'Stopping…' : 'Stop all'}
        </button>
      </div>

      {error && <p className="inspector-error" role="alert">{error}</p>}
      {notice && !error && <p className="muted" role="status">{notice}</p>}
      {!hasProject && !error && (
        <p className="muted">
          No DesktopGL package found — run “Build package” (DesktopGL target) in
          the Build tool first.
        </p>
      )}

      <div className="multiplayer-test-instances" aria-label="Spawned instances">
        <span className="micro-label">
          {`SPAWNED INSTANCES${instances.length ? ` (${aliveCount}/${instances.length} alive)` : ''}`}
        </span>
        {instances.length === 0 && <span className="muted">No instances spawned.</span>}
        {instances.map((instance) => (
          <div className="multiplayer-test-instance" key={instance.pid}>
            <span className="multiplayer-test-instance-state" data-alive={instance.alive ? 'yes' : 'no'}>
              {instance.alive ? 'Running' : 'Exited'}
            </span>
            <span className="multiplayer-test-instance-pid">PID {instance.pid}</span>
            <span className="multiplayer-test-instance-time">since {formatTime(instance.startedAt)}</span>
          </div>
        ))}
      </div>
    </section>
  );
}
