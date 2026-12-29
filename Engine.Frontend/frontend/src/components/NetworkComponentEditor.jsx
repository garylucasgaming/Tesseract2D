import { useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';

const OWNERSHIP_CHOICES = ['Server', 'PlayerOwner'];

// component.types.list excludes TransformComponent (it is mandatory, not
// attachable), but syncing the transform is the canonical replication case —
// so the picklist always offers it first, sourced alongside the command's list.
const EXTRA_PICKLIST_TYPES = ['TransformComponent'];

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

/**
 * NetworkComponent inspector section (Networking plan Phase 1 — React path
 * only; WinForms is frozen). Rendered inside the NetworkComponent card body
 * and backed by the network.component.get/update commands: a component
 * picklist (multi-select of replicated component type names), an ownership
 * dropdown (Server default / PlayerOwner) and a sync interval override
 * (empty = session default, otherwise non-negative seconds).
 */
export default function NetworkComponentSection({ entityId, componentTypes, disabled }) {
  const [dto, setDto] = useState(null);
  const [loadError, setLoadError] = useState('');
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  const [intervalDraft, setIntervalDraft] = useState('');

  const load = useCallback(async () => {
    try {
      const got = await sendCommand('network.component.get', { entityId });
      if (got) {
        setDto(got);
        setIntervalDraft(got?.syncIntervalOverride == null ? '' : String(got.syncIntervalOverride));
      } else {
        setDto(null);
      }
      setLoadError('');
    } catch (failure) {
      setDto(null);
      setLoadError(failureMessage(failure, 'Failed to read the NetworkComponent.'));
    }
  }, [entityId]);

  useEffect(() => {
    setDto(null);
    setLoadError('');
    setError('');
    load();
  }, [load]);

  const commit = useCallback(async (next) => {
    setSaving(true);
    setError('');
    try {
      const updated = await sendCommand('network.component.update', {
        entityId,
        syncedComponentTypeNames: next.syncedComponentTypeNames,
        ownership: next.ownership,
        syncIntervalOverride: next.syncIntervalOverride,
      });
      setDto(updated);
      setIntervalDraft(updated?.syncIntervalOverride == null ? '' : String(updated.syncIntervalOverride));
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to save the NetworkComponent settings.'));
      await load();
    } finally {
      setSaving(false);
    }
  }, [entityId, load]);

  if (dto == null) {
    return (
      <div className="inspector-network-section" data-testid="network-component-section">
        <div className="inspector-divider">Network Replication</div>
        {loadError && <p className="inspector-error" role="alert">{loadError}</p>}
        <p className="inspector-empty">No NetworkComponent on this entity.</p>
      </div>
    );
  }

  const selected = new Set(Array.isArray(dto?.syncedComponentTypeNames) ? dto.syncedComponentTypeNames : []);
  const ownership = OWNERSHIP_CHOICES.includes(String(dto?.ownership)) ? String(dto?.ownership) : 'Server';
  const picklistNames = [...new Set([
    ...EXTRA_PICKLIST_TYPES,
    ...(Array.isArray(componentTypes) ? componentTypes.map((type) => String(type?.name || '')).filter(Boolean) : []),
  ])].sort((a, b) => a.localeCompare(b));

  const toggleType = (name) => {
    if (selected.has(name)) {
      selected.delete(name);
    } else {
      selected.add(name);
    }
    void commit({ syncedComponentTypeNames: [...selected], ownership, syncIntervalOverride: dto?.syncIntervalOverride ?? null });
  };

  const commitInterval = () => {
    const text = intervalDraft.trim();
    if (text === '') {
      void commit({ syncedComponentTypeNames: [...selected], ownership, syncIntervalOverride: null });
      return;
    }
    const value = Number(text);
    if (!Number.isFinite(value) || value < 0) {
      setError('Sync interval must be a non-negative number of seconds, or empty for the session default.');
      return;
    }
    void commit({ syncedComponentTypeNames: [...selected], ownership, syncIntervalOverride: value });
  };

  return (
    <div className="inspector-network-section" data-testid="network-component-section">
      <div className="inspector-divider">Network Replication</div>
      {error && <p className="inspector-error" role="alert">{error}</p>}
      <div className="inspector-field-block">
        <span className="inspector-field-label" style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Replicated components
        </span>
        {picklistNames.length === 0 && <p className="inspector-empty">No component types available.</p>}
        {picklistNames.map((name) => (
          <label key={name} className="inspector-field" style={{ flexDirection: 'row', alignItems: 'center', gap: 6 }}>
            <input
              type="checkbox"
              checked={selected.has(name)}
              disabled={disabled || saving}
              onChange={() => toggleType(name)}
            />
            <span style={{ fontSize: 11 }}>{name}</span>
          </label>
        ))}
      </div>
      <label className="inspector-field" style={{ marginTop: 6 }}>
        <span style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>Ownership</span>
        <select
          value={ownership}
          disabled={disabled || saving}
          onChange={(event) => void commit({
            syncedComponentTypeNames: [...selected],
            ownership: event.target.value,
            syncIntervalOverride: dto?.syncIntervalOverride ?? null,
          })}
        >
          {OWNERSHIP_CHOICES.map((choice) => <option key={choice} value={choice}>{choice}</option>)}
        </select>
      </label>
      <label className="inspector-field" style={{ marginTop: 6 }}>
        <span style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>Sync interval override (seconds; empty = session default)</span>
        <input
          type="number"
          min="0"
          step="any"
          placeholder="session default"
          value={intervalDraft}
          disabled={disabled || saving}
          onChange={(event) => setIntervalDraft(event.target.value)}
          onBlur={commitInterval}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              commitInterval();
            }
          }}
        />
      </label>
      <p className="muted" style={{ fontSize: 9, marginTop: 4 }}>
        An empty list replicates nothing. PlayerOwner lets one player write the object locally; the server still corrects it.
      </p>
    </div>
  );
}
