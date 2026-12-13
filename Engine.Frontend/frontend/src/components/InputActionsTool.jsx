import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

const ACTION_TYPES = ['Button', 'Axis'];
const DEVICES = ['Keyboard', 'Mouse', 'Gamepad'];
const MOUSE_CODES = ['Left', 'Right', 'Middle', 'DeltaX', 'DeltaY'];
const GAMEPAD_AXIS_CODES = ['Axis0', 'Axis1', 'Axis2', 'Axis3', 'TriggerLeft', 'TriggerRight'];
const POLL_MS = 120;

const W3C_TO_MONOGAME_KEYS = {
  ControlLeft: 'LeftControl',
  ControlRight: 'RightControl',
  ShiftLeft: 'LeftShift',
  ShiftRight: 'RightShift',
  AltLeft: 'LeftAlt',
  AltRight: 'RightAlt',
  MetaLeft: 'LeftWindows',
  MetaRight: 'RightWindows',
  ArrowLeft: 'Left',
  ArrowRight: 'Right',
  ArrowUp: 'Up',
  ArrowDown: 'Down',
  Space: 'Space',
  Enter: 'Enter',
  Escape: 'Escape',
  Tab: 'Tab',
  Backspace: 'Back',
  Delete: 'Delete',
  CapsLock: 'CapsLock',
};

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function keyNameFromEvent(event) {
  const code = event.code || '';
  if (code.startsWith('Key')) return code.slice(3);
  if (code.startsWith('Digit')) return `D${code.slice(5)}`;
  if (/^F\d{1,2}$/.test(code)) return code;
  if (/^Numpad\d$/.test(code)) return `NumPad${code.slice(6)}`;
  const special = {
    NumpadAdd: 'Add',
    NumpadSubtract: 'Subtract',
    NumpadMultiply: 'Multiply',
    NumpadDivide: 'Divide',
    NumpadDecimal: 'Decimal',
    NumpadEnter: 'Enter',
    Minus: 'OemMinus',
    Equal: 'OemPlus',
    Backquote: 'OemTilde',
    Comma: 'OemComma',
    Period: 'OemPeriod',
  };
  if (special[code]) return special[code];
  return W3C_TO_MONOGAME_KEYS[code] || null;
}

function modifiersFromEvent(event) {
  const modifiers = [];
  if (event.ctrlKey) modifiers.push('LeftControl');
  if (event.altKey) modifiers.push('LeftAlt');
  if (event.shiftKey) modifiers.push('LeftShift');
  if (event.metaKey) modifiers.push('LeftWindows');
  return modifiers;
}

function isModifierOnly(name) {
  return ['LeftControl', 'RightControl', 'LeftShift', 'RightShift', 'LeftAlt', 'RightAlt', 'LeftWindows', 'RightWindows'].includes(name);
}

function deviceGroups(bindings) {
  return DEVICES.map((device) => ({
    device,
    bindings: bindings.filter((binding) => binding.device === device),
  })).filter((group) => group.bindings.length > 0);
}

export default function InputActionsTool() {
  const [list, setList] = useState(null);
  const [tab, setTab] = useState('actions');
  const [selected, setSelected] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [adding, setAdding] = useState({ name: '', type: 'Button' });
  const [listen, setListen] = useState(null);
  const [monitor, setMonitor] = useState(null);
  const [keysDown, setKeysDown] = useState([]);
  const [mouseDown, setMouseDown] = useState([]);
  const mountedRef = useRef(true);
  const listenRef = useRef(null);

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
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to load the input action map.'));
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
  const conflicts = Array.isArray(list?.conflicts) ? list.conflicts : [];
  const conflictByBinding = useMemo(() => {
    const map = new Map();
    for (const conflict of conflicts) map.set(conflict.binding, conflict);
    return map;
  }, [conflicts]);
  const selectedAction = actions.find((action) => action.name === selected) || null;

  const run = useCallback(async (id, input, fallback) => {
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand(id, input);
      if (mountedRef.current && dto?.configPath && Array.isArray(dto.actions)) setList(dto);
      return dto;
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, fallback));
      return null;
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  // ---- listen mode -----------------------------------------------------

  const captureBinding = useCallback(async (binding) => {
    const current = listenRef.current;
    if (!current) return;
    setListen(null);
    listenRef.current = null;
    await run('input.binding.add', {
      actionName: current.actionName,
      binding,
    }, `Failed to add the captured binding to '${current.actionName}'.`);
  }, [run]);

  useEffect(() => {
    listenRef.current = listen;
    if (!listen) return undefined;

    const onKeyDown = (event) => {
      if (event.key === 'Escape') {
        setListen(null);
        listenRef.current = null;
        return;
      }
      event.preventDefault();
      if (event.repeat) return;
      const name = keyNameFromEvent(event);
      if (!name || isModifierOnly(name)) return;
      void captureBinding({
        device: 'Keyboard',
        code: name,
        sign: 1,
        modifiers: modifiersFromEvent(event),
      });
    };

    const onMouseDown = (event) => {
      event.preventDefault();
      const codes = ['Left', 'Middle', 'Right'];
      void captureBinding({
        device: 'Mouse',
        code: codes[event.button] || 'Left',
        sign: 1,
        modifiers: [],
      });
    };

    window.addEventListener('keydown', onKeyDown, true);
    window.addEventListener('mousedown', onMouseDown, true);
    return () => {
      window.removeEventListener('keydown', onKeyDown, true);
      window.removeEventListener('mousedown', onMouseDown, true);
    };
  }, [listen, captureBinding]);

  // ---- monitor poll (monitor tab + gamepad listen) ----------------------

  useEffect(() => {
    if (tab !== 'monitor' && !listen) return undefined;
    let cancelled = false;
    const tick = async () => {
      try {
        const dto = await sendCommand('input.monitor.poll');
        if (cancelled || !mountedRef.current) return;
        setMonitor(dto || null);
        if (listenRef.current && dto?.activity) {
          void captureBinding({
            device: dto.activity.device,
            code: dto.activity.code,
            sign: dto.activity.sign,
            modifiers: [],
          });
        }
      } catch {
        // The monitor is best-effort; the next tick retries.
      }
    };
    const timer = setInterval(tick, POLL_MS);
    void tick();
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [tab, listen, captureBinding]);

  // ---- local keyboard/mouse echo for the monitor tab ---------------------

  useEffect(() => {
    if (tab !== 'monitor') return undefined;
    const onKeyDown = (event) => {
      const name = keyNameFromEvent(event);
      if (!name) return;
      setKeysDown((current) => (current.includes(name) ? current : [...current, name]));
    };
    const onKeyUp = (event) => {
      const name = keyNameFromEvent(event);
      if (!name) return;
      setKeysDown((current) => current.filter((candidate) => candidate !== name));
    };
    const onMouseDown = (event) => {
      const codes = ['Left', 'Middle', 'Right'];
      const name = codes[event.button] || 'Left';
      setMouseDown((current) => (current.includes(name) ? current : [...current, name]));
    };
    const onMouseUp = (event) => {
      const codes = ['Left', 'Middle', 'Right'];
      const name = codes[event.button] || 'Left';
      setMouseDown((current) => current.filter((candidate) => candidate !== name));
    };
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('keyup', onKeyUp);
    window.addEventListener('mousedown', onMouseDown);
    window.addEventListener('mouseup', onMouseUp);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('keyup', onKeyUp);
      window.removeEventListener('mousedown', onMouseDown);
      window.removeEventListener('mouseup', onMouseUp);
    };
  }, [tab]);

  // ---- action mutations --------------------------------------------------

  const addAction = useCallback(async () => {
    const name = adding.name.trim();
    if (!name) return;
    const dto = await run('input.action.add', { name, type: adding.type }, `Failed to add '${name}'.`);
    if (dto) {
      setAdding({ name: '', type: 'Button' });
      setSelected(name);
    }
  }, [adding, run]);

  const duplicateAction = useCallback(async (action) => {
    let name = `${action.name}Copy`;
    let suffix = 2;
    while (actions.some((candidate) => candidate.name.toLowerCase() === name.toLowerCase())) {
      name = `${action.name}Copy${suffix}`;
      suffix += 1;
    }
    const dto = await run('input.action.add', { name, type: action.type }, `Failed to duplicate '${action.name}'.`);
    if (!dto) return;
    for (const binding of action.bindings) {
      const added = await run('input.binding.add', {
        actionName: name,
        binding: {
          device: binding.device,
          code: binding.code,
          sign: binding.sign,
          modifiers: binding.modifiers,
        },
      }, `Failed to copy a binding to '${name}'.`);
      if (!added) return;
    }
    if (action.deadzone !== undefined || action.invert || action.sensitivity !== undefined) {
      await run('input.action.setProperties', {
        name,
        deadzone: action.deadzone,
        invert: action.invert,
        sensitivity: action.sensitivity,
      }, `Failed to copy properties to '${name}'.`);
    }
    setSelected(name);
  }, [actions, run]);

  const removeAction = useCallback(async (action) => {
    const dto = await run('input.action.remove', { name: action.name }, `Failed to remove '${action.name}'.`);
    if (dto && selected === action.name) setSelected('');
  }, [run, selected]);

  const renameAction = useCallback(async (action, nextName) => {
    const name = nextName.trim();
    if (!name || name === action.name) return;
    const dto = await run('input.action.rename', { from: action.name, to: name }, `Failed to rename '${action.name}'.`);
    if (dto) setSelected(name);
  }, [run]);

  const setActionType = useCallback((action, type) => {
    if (type === action.type) return;
    void run('input.action.setType', { name: action.name, type }, `Failed to set the type of '${action.name}'.`);
  }, [run]);

  const commitProperty = useCallback((action, property, value) => {
    void run('input.action.setProperties', {
      name: action.name,
      [property]: value,
    }, `Failed to update ${property} on '${action.name}'.`);
  }, [run]);

  const removeBinding = useCallback((action, binding) => {
    void run('input.binding.remove', {
      actionName: action.name,
      binding: {
        device: binding.device,
        code: binding.code,
        sign: binding.sign,
        modifiers: binding.modifiers,
      },
    }, `Failed to remove '${binding.label}' from '${action.name}'.`);
  }, [run]);

  const addBinding = useCallback((action, binding) => {
    void run('input.binding.add', {
      actionName: action.name,
      binding: {
        device: binding.device,
        code: binding.code,
        sign: binding.sign,
        modifiers: binding.modifiers || [],
      },
    }, `Failed to add a binding to '${action.name}'.`);
  }, [run]);

  const [overrides, setOverrides] = useState(null);
  const refreshOverrides = useCallback(async () => {
    try {
      const dto = await sendCommand('input.overrides.get');
      if (mountedRef.current) setOverrides(dto || null);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to read user overrides.'));
    }
  }, []);

  useEffect(() => {
    void refreshOverrides();
  }, [refreshOverrides]);

  const clearOverrides = useCallback(async (actionName) => {
    const dto = await run('input.overrides.clear', actionName ? { actionName } : {}, 'Failed to clear user overrides.');
    if (dto) await refreshOverrides();
    return dto;
  }, [run, refreshOverrides]);

  const startListen = useCallback((action) => {
    setError('');
    setListen({ actionName: action.name });
  }, []);

  // ---- render ------------------------------------------------------------

  return (
    <section className="input-actions-tool" aria-label="Input Actions">
      <div className="input-actions-head">
        <p className="input-actions-config" aria-live="polite">
          {list?.configPath ? `Map: ${list.configPath}` : 'Map: loading…'}
        </p>
        <div className="input-actions-tabs" role="group" aria-label="Input tool tabs">
          <button
            type="button"
            className={tab === 'actions' ? 'input-tab active' : 'input-tab'}
            onClick={() => setTab('actions')}
          >
            Actions
          </button>
          <button
            type="button"
            className={tab === 'monitor' ? 'input-tab active' : 'input-tab'}
            onClick={() => setTab('monitor')}
          >
            Monitor
          </button>
        </div>
      </div>

      {tab === 'actions' ? (
        <ActionsTab
          actions={actions}
          conflicts={conflictByBinding}
          selected={selectedAction}
          busy={busy}
          adding={adding}
          setAdding={setAdding}
          onAdd={addAction}
          onSelect={setSelected}
          onSetType={setActionType}
          onCommitProperty={commitProperty}
          onAddBinding={addBinding}
          onRemoveBinding={removeBinding}
          onDuplicate={duplicateAction}
          onRemove={removeAction}
          onRename={renameAction}
          onStartListen={startListen}
          listen={listen}
          onCancelListen={() => setListen(null)}
        />
      ) : (
        <MonitorTab
          monitor={monitor}
          keysDown={keysDown}
          mouseDown={mouseDown}
        />
      )}

      <div className="input-actions-foot">
        <div className="input-actions-overrides">
          <span className="overrides-title">
            {overrides?.exists
              ? `User overrides: ${overrides.actions.length}`
              : 'User overrides: none'}
          </span>
          {overrides?.exists && overrides.actions.length > 0
            ? overrides.actions.map((entry) => (
              <span key={entry.name} className="binding-chip">
                {entry.name}
                <button
                  type="button"
                  className="binding-chip-remove"
                  aria-label={`Clear override for ${entry.name}`}
                  disabled={busy}
                  onClick={() => void clearOverrides(entry.name)}
                >
                  ×
                </button>
              </span>
            ))
            : null}
        </div>
        <button
          type="button"
          className="input-actions-save"
          disabled={busy}
          onClick={() => {
            void clearOverrides();
          }}
        >
          Clear all user overrides
        </button>
        <div className="input-actions-status" aria-live="polite">
          {listen
            ? `Listening for ${listen.actionName}… press a key, click a mouse button, or press a gamepad control. Esc cancels.`
            : 'Select an action to edit its bindings, deadzone, invert, and sensitivity.'}
        </div>
      </div>
      {error && <p className="input-actions-error" role="alert">{error}</p>}
    </section>
  );
}

function ActionsTab({
  actions,
  conflicts,
  selected,
  busy,
  adding,
  setAdding,
  onAdd,
  onSelect,
  onSetType,
  onCommitProperty,
  onAddBinding,
  onRemoveBinding,
  onDuplicate,
  onRemove,
  onRename,
  onStartListen,
  listen,
  onCancelListen,
}) {
  return (
    <>
      <form
        className="input-add-form"
        onSubmit={(event) => {
          event.preventDefault();
          onAdd();
        }}
      >
        <input
          className="input-add-name"
          aria-label="New action name"
          type="text"
          placeholder="Action name"
          value={adding.name}
          disabled={busy}
          onChange={(event) => setAdding((current) => ({ ...current, name: event.target.value }))}
        />
        <select
          className="input-add-type"
          aria-label="New action type"
          value={adding.type}
          disabled={busy}
          onChange={(event) => setAdding((current) => ({ ...current, type: event.target.value }))}
        >
          {ACTION_TYPES.map((type) => (
            <option key={type} value={type}>{type}</option>
          ))}
        </select>
        <button type="submit" className="input-add-button" disabled={busy || !adding.name.trim()}>
          Add action
        </button>
      </form>

      <table className="actions-table" aria-label="Input actions">
        <thead>
          <tr>
            <th scope="col">Action</th>
            <th scope="col">Type</th>
            <th scope="col">Bindings</th>
            <th scope="col" aria-label="Row actions" />
          </tr>
        </thead>
        <tbody>
          {actions.map((action) => {
            const isSelected = selected?.name === action.name;
            const actionConflicts = action.bindings
              .filter((binding) => conflicts.has(bindingToKey(binding)))
              .map((binding) => conflicts.get(bindingToKey(binding)));
            const conflictingActions = new Set(actionConflicts.flatMap((conflict) => conflict.actions));
            return (
              <ActionRow
                key={action.name}
                action={action}
                isSelected={isSelected}
                hasConflict={actionConflicts.length > 0}
                conflictingActions={conflictingActions}
                busy={busy}
                listen={listen}
                conflicts={conflicts}
                onSelect={onSelect}
                onSetType={onSetType}
                onCommitProperty={onCommitProperty}
                onAddBinding={onAddBinding}
                onRemoveBinding={onRemoveBinding}
                onDuplicate={onDuplicate}
                onRemove={onRemove}
                onRename={onRename}
                onStartListen={onStartListen}
                onCancelListen={onCancelListen}
              />
            );
          })}
        </tbody>
      </table>
    </>
  );
}

function bindingToKey(binding) {
  return binding.compact || `binding:${binding.device}:${binding.code}:${binding.sign < 0 ? '-' : '+'}`;
}

function ActionRow({
  action,
  isSelected,
  hasConflict,
  conflictingActions,
  busy,
  listen,
  conflicts,
  onSelect,
  onSetType,
  onCommitProperty,
  onAddBinding,
  onRemoveBinding,
  onDuplicate,
  onRemove,
  onRename,
  onStartListen,
  onCancelListen,
}) {
  const [draftName, setDraftName] = useState(action.name);
  useEffect(() => {
    setDraftName(action.name);
  }, [action.name]);
  return (
    <>
      <tr className={isSelected ? 'selected' : ''}>
        <td className="action-name-cell">
          <button
            type="button"
            className="action-name-button"
            aria-label={`Select action ${action.name}`}
            disabled={busy}
            onClick={() => onSelect(action.name)}
          >
            {action.name}
            {hasConflict ? <span className="conflict-badge" title="This action shares a binding with another action"> ⚠</span> : null}
          </button>
        </td>
        <td>
          <select
            className="action-type-select"
            aria-label={`Type for ${action.name}`}
            value={action.type}
            disabled={busy}
            onChange={(event) => onSetType(action, event.target.value)}
          >
            {ACTION_TYPES.map((type) => (
              <option key={type} value={type}>{type}</option>
            ))}
          </select>
        </td>
        <td className="binding-cell">
          {action.bindings.length === 0
            ? <span className="binding-empty">(unbound)</span>
            : action.bindings.map((binding) => (
              <span
                key={bindingToKey(binding)}
                className={conflicts.has(bindingToKey(binding)) ? 'binding-chip conflict' : 'binding-chip'}
                title={binding.label}
              >
                {binding.label}
              </span>
            ))}
        </td>
        <td className="row-actions">
          <button
            type="button"
            aria-label={`Duplicate ${action.name}`}
            disabled={busy}
            onClick={() => onDuplicate(action)}
          >
            Duplicate
          </button>
          <button
            type="button"
            aria-label={`Remove ${action.name}`}
            disabled={busy}
            onClick={() => onRemove(action)}
          >
            Remove
          </button>
        </td>
      </tr>
      {isSelected ? (
        <tr className="action-details-row">
          <td colSpan={4}>
            <div className="action-details">
              <div className="action-properties">
                <label className="prop-field">
                  <span>Name</span>
                  <input
                    type="text"
                    className="prop-input"
                    aria-label={`Rename ${action.name}`}
                    value={draftName}
                    disabled={busy}
                    onChange={(event) => setDraftName(event.target.value)}
                    onKeyDown={(event) => {
                      if (event.key === 'Enter') {
                        event.preventDefault();
                        onRename(action, draftName);
                      }
                    }}
                    onBlur={() => onRename(action, draftName)}
                  />
                </label>
                <label className="prop-field">
                  <span>Deadzone</span>
                  <input
                    type="number"
                    className="prop-input"
                    aria-label={`Deadzone for ${action.name}`}
                    min="0"
                    max="0.95"
                    step="0.05"
                    value={action.deadzone}
                    disabled={busy}
                    onChange={(event) => {
                      const value = Number(event.target.value);
                      if (!Number.isNaN(value)) onCommitProperty(action, 'deadzone', value);
                    }}
                  />
                </label>
                <label className="prop-field">
                  <span>Invert</span>
                  <input
                    type="checkbox"
                    aria-label={`Invert ${action.name}`}
                    checked={action.invert}
                    disabled={busy}
                    onChange={(event) => onCommitProperty(action, 'invert', event.target.checked)}
                  />
                </label>
                <label className="prop-field">
                  <span>Sensitivity</span>
                  <input
                    type="number"
                    className="prop-input"
                    aria-label={`Sensitivity for ${action.name}`}
                    min="0.05"
                    step="0.05"
                    value={action.sensitivity}
                    disabled={busy}
                    onChange={(event) => {
                      const value = Number(event.target.value);
                      if (!Number.isNaN(value) && value > 0) onCommitProperty(action, 'sensitivity', value);
                    }}
                  />
                </label>
              </div>

              <div className="binding-groups">
                {deviceGroups(action.bindings).map((group) => (
                  <div key={group.device} className="binding-group">
                    <span className="binding-group-title">{group.device}</span>
                    {group.bindings.map((binding) => (
                      <span
                        key={bindingToKey(binding)}
                        className={conflicts.has(bindingToKey(binding)) ? 'binding-chip conflict' : 'binding-chip'}
                      >
                        {binding.label}
                        <button
                          type="button"
                          className="binding-chip-remove"
                          aria-label={`Remove binding ${binding.label} from ${action.name}`}
                          disabled={busy}
                          onClick={() => onRemoveBinding(action, binding)}
                        >
                          ×
                        </button>
                      </span>
                    ))}
                  </div>
                ))}
                {action.bindings.length === 0 && (
                  <span className="binding-empty">No bindings yet — use Listen or add one manually below.</span>
                )}
              </div>

              {listen?.actionName === action.name ? (
                <div className="listen-banner">
                  <span>Listening… press any key, mouse button, or gamepad control.</span>
                  <button type="button" onClick={onCancelListen}>Cancel</button>
                </div>
              ) : (
                <AddBindingRow action={action} busy={busy} onStartListen={onStartListen} onAddBinding={onAddBinding} />
              )}

              {conflictingActions.size > 0 && (
                <p className="conflict-warning" role="alert">
                  {`Conflicts: this binding is also used by ${[...conflictingActions].filter((name) => name !== action.name).join(', ') || 'another action'}.`}
                </p>
              )}
            </div>
          </td>
        </tr>
      ) : null}
    </>
  );
}

function AddBindingRow({ action, busy, onStartListen, onAddBinding }) {
  const [device, setDevice] = useState('Keyboard');
  const [code, setCode] = useState('');
  const [sign, setSign] = useState('+');
  const [manual, setManual] = useState(false);

  const manualVisible = device === 'Gamepad' || (device === 'Keyboard' && manual);

  const addManual = async () => {
    if (!code.trim()) return;
    await onAddBinding(action, {
      device,
      code: code.trim(),
      sign: sign === '-' ? -1 : 1,
      modifiers: [],
    });
    setCode('');
  };

  return (
    <div className="binding-add-row">
      <button
        type="button"
        className="listen-button"
        aria-label={`Listen for a binding on ${action.name}`}
        disabled={busy}
        onClick={() => onStartListen(action)}
      >
        ● Listen
      </button>
      <select
        aria-label={`Manual binding device for ${action.name}`}
        value={device}
        disabled={busy}
        onChange={(event) => {
          setDevice(event.target.value);
          setCode('');
        }}
      >
        {DEVICES.map((candidate) => (
          <option key={candidate} value={candidate}>{candidate}</option>
        ))}
      </select>
      {device === 'Mouse' ? (
        <select
          aria-label={`Mouse code for ${action.name}`}
          value={code}
          disabled={busy}
          onChange={(event) => setCode(event.target.value)}
        >
          <option value="">Code…</option>
          {MOUSE_CODES.map((candidate) => (
            <option key={candidate} value={candidate}>{candidate}</option>
          ))}
        </select>
      ) : null}
      {device === 'Keyboard' ? (
        <button
          type="button"
          className="manual-toggle"
          disabled={busy}
          onClick={() => setManual((current) => !current)}
        >
          {manual ? 'Hide manual code' : 'Manual code'}
        </button>
      ) : null}
      {manualVisible ? (
        <input
          type="text"
          className="manual-code"
          aria-label={`Manual binding code text for ${action.name}`}
          placeholder={device === 'Keyboard' ? 'Keys name, e.g. D1' : 'Buttons / Axis0-3 / TriggerLeft'}
          value={code}
          disabled={busy}
          onChange={(event) => setCode(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              void addManual();
            }
          }}
        />
      ) : null}
      <label className="sign-toggle">
        <span>Sign</span>
        <select aria-label={`Sign for manual binding on ${action.name}`} value={sign} disabled={busy} onChange={(event) => setSign(event.target.value)}>
          <option value="+">+</option>
          <option value="-">-</option>
        </select>
      </label>
      <button type="button" disabled={busy || !code.trim()} onClick={() => void addManual()}>
        Add binding
      </button>
    </div>
  );
}

function MonitorTab({ monitor, keysDown, mouseDown }) {
  const gamepad = monitor?.gamepad;
  const pressedActions = Array.isArray(monitor?.pressedActions) ? monitor.pressedActions : [];

  return (
    <div className="input-monitor">
      <div className="monitor-panel">
        <h3>Gamepad</h3>
        {gamepad?.connected ? (
          <>
            <div className="monitor-axes">
              <AxisBar label="Left stick X" value={gamepad.leftX} />
              <AxisBar label="Left stick Y" value={gamepad.leftY} />
              <AxisBar label="Right stick X" value={gamepad.rightX} />
              <AxisBar label="Right stick Y" value={gamepad.rightY} />
              <AxisBar label="Left trigger" value={gamepad.triggerLeft} />
              <AxisBar label="Right trigger" value={gamepad.triggerRight} />
            </div>
            <div className="monitor-buttons">
              {(gamepad.buttons || []).length === 0
                ? <span className="binding-empty">No buttons held.</span>
                : (gamepad.buttons || []).map((button) => (
                  <span key={button} className="binding-chip">{button}</span>
                ))}
            </div>
          </>
        ) : (
          <span className="binding-empty">No gamepad connected.</span>
        )}
      </div>

      <div className="monitor-panel">
        <h3>Keyboard &amp; Mouse (webview)</h3>
        <div className="monitor-buttons">
          {keysDown.length === 0 && mouseDown.length === 0
            ? <span className="binding-empty">Hold keys or mouse buttons to see them here.</span>
            : null}
          {keysDown.map((key) => (
            <span key={key} className="binding-chip">{key}</span>
          ))}
          {mouseDown.map((button) => (
            <span key={button} className="binding-chip">{`Mouse ${button}`}</span>
          ))}
        </div>
      </div>

      <div className="monitor-panel">
        <h3>Pressed actions</h3>
        {pressedActions.length === 0
          ? <span className="binding-empty">No actions pressed. Values appear here during play mode.</span>
          : pressedActions.map((entry) => (
            <div key={entry.name} className="pressed-action">
              <span>{entry.name}</span>
              <div className="pressed-bar-track">
                <div
                  className="pressed-bar"
                  style={{ width: `${Math.min(100, Math.abs(entry.value) * 100)}%` }}
                />
              </div>
              <span className="pressed-value">{entry.value.toFixed(2)}</span>
            </div>
          ))}
      </div>
    </div>
  );
}

function AxisBar({ label, value }) {
  const percent = Math.min(100, Math.abs(value) * 100) || 0;
  return (
    <div className="axis-row">
      <span className="axis-label">{label}</span>
      <div className="axis-track">
        <div className="axis-center" />
        <div
          className={value < 0 ? 'axis-fill negative' : 'axis-fill'}
          style={{ width: `${percent}%` }}
        />
      </div>
      <span className="axis-value">{value.toFixed(2)}</span>
    </div>
  );
}
