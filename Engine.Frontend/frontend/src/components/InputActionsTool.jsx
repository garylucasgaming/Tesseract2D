import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

export default function InputActionsTool() {
  const [list, setList] = useState(null);
  const [editing, setEditing] = useState(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const mountedRef = useRef(true);
  const committingRef = useRef(false);

  const refresh = useCallback(async () => {
    setBusy(true);
    try {
      const dto = await sendCommand('input.actions.list');
      if (mountedRef.current) {
        setList(dto || null);
        setError('');
      }
      return dto;
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, 'Failed to load input actions.'));
      }
      return null;
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    refresh();
    return () => {
      mountedRef.current = false;
    };
  }, [refresh]);

  const actions = Array.isArray(list?.actions) ? list.actions : [];

  const beginEdit = useCallback((action) => {
    committingRef.current = false;
    setEditing({
      actionName: action.name,
      scope: action.scope,
      value: String(action.binding ?? ''),
    });
    setError('');
  }, []);

  const commitBinding = useCallback(async () => {
    if (!editing || committingRef.current) return;
    committingRef.current = true;

    const current = editing;
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('input.action.set', {
        actionName: current.actionName,
        binding: current.value.trim(),
        scope: current.scope,
      });
      if (mountedRef.current) {
        setList(dto || null);
        setEditing(null);
      }
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, `Failed to set '${current.actionName}'.`));
      }
    } finally {
      committingRef.current = false;
      if (mountedRef.current) setBusy(false);
    }
  }, [editing]);

  const saveActions = useCallback(async () => {
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('input.actions.save');
      if (mountedRef.current) setList(dto || null);
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, 'Failed to save input actions.'));
      }
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  return (
    <section className="input-actions-tool" aria-label="Input Actions">
      <p className="micro-label cyan">EDITOR INPUT ACTION METADATA</p>
      <p className="input-actions-config" aria-live="polite">
        {`Config: ${list?.configPath || 'loading…'}`}
      </p>
      <table className="actions-table" aria-label="Input actions">
        <thead>
          <tr>
            <th scope="col">Action</th>
            <th scope="col">Binding</th>
            <th scope="col">Action scope</th>
          </tr>
        </thead>
        <tbody>
          {actions.map((action) => {
            const key = `${action.name}:${action.scope}`;
            const isEditing = editing?.actionName === action.name && editing?.scope === action.scope;
            return (
              <tr className={isEditing ? 'selected' : ''} key={key}>
                <td>{action.name}</td>
                <td className="binding-cell">
                  {isEditing ? (
                    <input
                      aria-label={`Binding for ${action.name} (${action.scope})`}
                      className="binding-input binding-cell-editor"
                      type="text"
                      autoFocus
                      value={editing.value}
                      disabled={busy}
                      onChange={(event) => setEditing((current) => ({ ...current, value: event.target.value }))}
                      onBlur={commitBinding}
                      onKeyDown={(event) => {
                        if (event.key !== 'Enter') return;
                        event.preventDefault();
                        commitBinding();
                      }}
                    />
                  ) : (
                    <button
                      type="button"
                      className="binding-cell-button"
                      aria-label={`Edit binding for ${action.name} (${action.scope})`}
                      disabled={busy}
                      onClick={() => beginEdit(action)}
                    >
                      {action.binding || '(unbound)'}
                    </button>
                  )}
                </td>
                <td className="action-scope" title={`Scope: ${action.scope}`}>
                  {action.scope}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      <div className="input-actions-status" aria-live="polite">
        {editing
          ? `Editing ${editing.actionName} · ${editing.scope} · Enter or blur commits`
          : 'Click a binding cell to edit. Scope comes from the selected action row.'}
      </div>
      <button
        type="button"
        className="input-actions-save"
        disabled={busy}
        onClick={saveActions}
      >
        Save actions
      </button>
      {error && <p className="input-actions-error" role="alert">{error}</p>}
    </section>
  );
}
