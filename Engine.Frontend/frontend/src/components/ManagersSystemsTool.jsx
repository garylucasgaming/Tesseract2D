import { useCallback, useEffect, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

// Display order for update-policy groups; unknown policies fall under "Other".
const POLICY_ORDER = ['FrameUpdate', 'TickUpdate', 'FixedUpdate', 'EntityUpdate', 'Manual'];

function groupByPolicy(systems) {
  const groups = new Map();
  for (const system of systems) {
    const policy = POLICY_ORDER.includes(system.updatePolicy) ? system.updatePolicy : 'Other';
    if (!groups.has(policy)) groups.set(policy, []);
    groups.get(policy).push(system);
  }
  return [...groups.entries()]
    .sort((left, right) => {
      const leftIndex = POLICY_ORDER.indexOf(left[0]);
      const rightIndex = POLICY_ORDER.indexOf(right[0]);
      return (leftIndex < 0 ? POLICY_ORDER.length : leftIndex) -
        (rightIndex < 0 ? POLICY_ORDER.length + 1 : rightIndex);
    });
}

export default function ManagersSystemsTool() {
  const [lifecycle, setLifecycle] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [reloadStatus, setReloadStatus] = useState('');

  const refresh = useCallback(async () => {
    try {
      const dto = await sendCommand('lifecycle.list', {});
      setLifecycle(dto ?? null);
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to list the scene lifecycle.'));
    }
  }, []);

  useEffect(() => {
    const stop = subscribe((envelope) => {
      if (envelope?.name === 'SceneLifecycleChanged' || envelope?.name === 'ScriptTypesReloaded') {
        void refresh();
      }
    });
    void refresh();
    return stop;
  }, [refresh]);

  const mutate = useCallback(async (id, typeName) => {
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand(id, { typeName });
      setLifecycle(dto ?? null);
    } catch (failure) {
      setError(failureMessage(failure, `Failed to update the scene lifecycle.`));
    } finally {
      setBusy(false);
    }
  }, []);

  // A29: rebuild the gameplay project and swap the collectible assembly so the
  // Add dropdowns (and the Inspector component list) see user script types.
  const reloadTypes = useCallback(async () => {
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('scripts.reloadTypes', {});
      setReloadStatus(dto?.built
        ? `Rebuilt and reloaded${dto.sceneReloaded ? ' (scene saved and reloaded)' : ''} — ${dto.typeCount} types.`
        : dto?.issue || 'Reload reported no result.');
      setLifecycle(null);
      await refresh();
    } catch (failure) {
      setReloadStatus('');
      setError(failureMessage(failure, 'Failed to rebuild the gameplay scripts.'));
    } finally {
      setBusy(false);
    }
  }, [refresh]);

  const hasScene = Boolean(lifecycle?.scenePath);
  const managers = Array.isArray(lifecycle?.managers) ? lifecycle.managers : [];
  const systems = Array.isArray(lifecycle?.systems) ? lifecycle.systems : [];
  const availableManagers = Array.isArray(lifecycle?.availableManagers)
    ? lifecycle.availableManagers : [];
  const availableSystems = Array.isArray(lifecycle?.availableSystems)
    ? lifecycle.availableSystems : [];

  return (
    <section className="panel managers-systems-tool" aria-label="Managers and Systems tool">
      <span className="micro-label cyan">SCENE LIFECYCLE</span>
      {error && <p className="inspector-error">{error}</p>}
      <div className="lifecycle-reload-row">
        <button
          type="button"
          className="lifecycle-reload-types"
          aria-label="Reload script types"
          disabled={busy}
          onClick={() => void reloadTypes()}
        >
          {busy ? 'WORKING…' : 'Reload script types'}
        </button>
        <span className="muted" role="status" aria-label="Script reload status">
          {reloadStatus || 'Rebuilds the gameplay project and hot-swaps user script types.'}
        </span>
      </div>
      {!hasScene ? (
        <p className="muted" role="status">
          {lifecycle?.status || 'No scene open. Activate a scene to manage its lifecycle.'}
        </p>
      ) : (
        <div className="managers-systems-body">
          <div className="lifecycle-column" aria-label="Scene managers">
            <span className="console-filter">MANAGERS</span>
            <ul className="lifecycle-list">
              {managers.map((manager) => (
                <li className="lifecycle-row" key={manager.fullName}>
                  <span className="lifecycle-name">{manager.name}</span>
                  <span className="lifecycle-detail">{manager.assembly}</span>
                  <button
                    type="button"
                    className="lifecycle-remove"
                    aria-label={`Remove manager ${manager.name}`}
                    disabled={busy}
                    onClick={() => void mutate('lifecycle.removeManager', manager.fullName)}
                  >
                    Remove
                  </button>
                </li>
              ))}
              {managers.length === 0 && (
                <li className="muted">No managers registered.</li>
              )}
            </ul>
            <label className="inspector-field">
              <span className="inspector-label">Add manager</span>
              <select
                aria-label="Add manager type"
                disabled={busy || availableManagers.length === 0}
                defaultValue=""
                onChange={(event) => {
                  if (!event.target.value) return;
                  void mutate('lifecycle.addManager', event.target.value);
                  event.target.value = '';
                }}
              >
                <option value="">Select a manager type…</option>
                {availableManagers.map((type) => (
                  <option
                    key={type.fullName}
                    value={type.fullName}
                    disabled={type.alreadyAdded || busy}
                  >
                    {type.name}{type.alreadyAdded ? ' (Already Added)' : ''}
                  </option>
                ))}
              </select>
            </label>
          </div>

          <div className="lifecycle-column" aria-label="Scene systems">
            <span className="console-filter">SYSTEMS</span>
            <ul className="lifecycle-list">
              {groupByPolicy(systems).map(([policy, policySystems]) => (
                <FragmentGroup key={policy} policy={policy} systems={policySystems} busy={busy} mutate={mutate} />
              ))}
            </ul>
            <label className="inspector-field">
              <span className="inspector-label">Add system</span>
              <select
                aria-label="Add system type"
                disabled={busy || availableSystems.length === 0}
                defaultValue=""
                onChange={(event) => {
                  if (!event.target.value) return;
                  void mutate('lifecycle.addSystem', event.target.value);
                  event.target.value = '';
                }}
              >
                <option value="">Select a system type…</option>
                {availableSystems.map((type) => (
                  <option
                    key={type.fullName}
                    value={type.fullName}
                    disabled={type.alreadyAdded || busy}
                  >
                    {type.name}{type.alreadyAdded ? ' (Already Added)' : ''}
                  </option>
                ))}
              </select>
            </label>
          </div>
        </div>
      )}
    </section>
  );
}

function FragmentGroup({ policy, systems, busy, mutate }) {
  return (
    <>
      <li className="lifecycle-group" role="presentation">{policy}</li>
      {systems.map((system) => (
        <li className="lifecycle-row" key={system.fullName}>
          <span className="lifecycle-name">{system.name}</span>
          {system.removable ? (
            <button
              type="button"
              className="lifecycle-remove"
              aria-label={`Remove system ${system.name}`}
              disabled={busy}
              onClick={() => void mutate('lifecycle.removeSystem', system.fullName)}
            >
              Remove
            </button>
          ) : (
            <span className="lifecycle-core-tag" aria-label={`${system.name} is a core system and cannot be removed`}>
              core
            </span>
          )}
        </li>
      ))}
    </>
  );
}
