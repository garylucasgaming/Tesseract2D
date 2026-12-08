import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged', 'SceneHierarchyChanged']);
// hierarchy.refresh emits SceneHierarchyChanged; ignoring that one source prevents
// the tool's own entity read from re-arming itself (same convention as the
// inspector). timeline.save stays filtered because ProjectFilesChanged would
// otherwise loop the list reload.
const SELF_SOURCES = new Set(['timeline.save', 'hierarchy.refresh']);

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function finiteNumber(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function shortTypeName(typeName) {
  const name = String(typeName || '');
  return name.endsWith('Component') ? name.slice(0, -'Component'.length) : name || '(component)';
}

function entityLabel(entity) {
  return entity?.name || entity?.id || '(unnamed)';
}

function eventTitle(action, entities) {
  const target = entities.find((entity) => entity.id === action.targetGameObjectId);
  return `${entityLabel(target)} · ${shortTypeName(action.targetComponentTypeName)}.${action.methodName || '(no method)'}`;
}

// The tool presents a timeline as one flat ordered step list (a timeline is a
// one-off sequence of waits and events, not named chains). The .timeline file
// keeps its chain shape: steps flatten into a single implicit 'main' chain on
// save, and any chain structure in a loaded file is flattened in order.
// Unimplemented type tokens pass through untouched so future schemas survive
// an open/save cycle.
function flattenChains(chains) {
  const flat = [];
  (Array.isArray(chains) ? chains : []).forEach((chain) => {
    (Array.isArray(chain?.actions) ? chain.actions : []).forEach((action) => {
      flat.push({
        type: action?.type === 'event' ? 'event' : action?.type === 'wait' ? 'wait' : String(action?.type || 'unknown'),
        seconds: finiteNumber(action?.seconds, 0),
        targetGameObjectId: action?.targetGameObjectId || '',
        targetComponentTypeName: action?.targetComponentTypeName || '',
        methodName: action?.methodName || '',
      });
    });
  });
  return flat;
}

function stepSummary(action, entities) {
  if (action.type === 'wait') return `Wait : ${finiteNumber(action.seconds, 0).toFixed(2)}s`;
  if (action.type === 'event') return eventTitle(action, entities);
  return `(unsupported '${action.type}')`;
}

export default function TimelineEditorTool() {
  const [timelines, setTimelines] = useState([]);
  const [selectedPath, setSelectedPath] = useState('');
  const [edit, setEdit] = useState(null);
  const [selectedIndex, setSelectedIndex] = useState(-1);
  const [entities, setEntities] = useState([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const mountedRef = useRef(true);
  const dragRef = useRef(null);
  const [dropHint, setDropHint] = useState(null);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadTimelines();
      loadEntities();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadTimelines/loadEntities are stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const loadTimelines = useCallback(async () => {
    setBusy(true);
    try {
      const list = await sendCommand('timeline.list');
      if (!mountedRef.current) return;
      setTimelines(Array.isArray(list?.timelines) ? list.timelines : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list timelines.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  // Scene entities feed the event-action target dropdown; component choices
  // come from the entity's componentTypeNames like the inspector GameEvent
  // widget. A missing scene leaves the picker empty (target stays free-form).
  const loadEntities = useCallback(async () => {
    try {
      const dto = await sendCommand('hierarchy.refresh');
      if (!mountedRef.current) return;
      setEntities(Array.isArray(dto?.entities) ? dto.entities : []);
    } catch {
      // No open scene is normal for asset-only work; keep the last list.
    }
  }, []);

  useEffect(() => {
    loadTimelines();
    loadEntities();
  }, [loadTimelines, loadEntities]);

  const openTimeline = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const detail = await sendCommand('timeline.get', { path });
      if (!mountedRef.current) return;
      setSelectedPath(detail?.path || path);
      setEdit({
        name: detail?.name || '',
        actions: flattenChains(detail?.chains),
      });
      setSelectedIndex(-1);
      setStatus(`Loaded ${detail?.path || path}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${path}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  const newTimeline = useCallback(() => {
    setSelectedPath('');
    setSelectedIndex(-1);
    setEdit({
      name: 'NewTimeline',
      actions: [],
    });
    setStatus('New timeline — save to write the .timeline file.');
  }, []);

  const saveTimeline = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('timeline.save', {
        relativePath: selectedPath || null,
        name: edit.name,
        // One implicit chain: the flat step list is the timeline.
        chains: [{
          name: 'main',
          actions: edit.actions.map((action) => (action.type === 'wait'
            ? { type: 'wait', seconds: finiteNumber(action.seconds, 0) }
            : action.type === 'event'
              ? {
                type: 'event',
                seconds: 0,
                targetGameObjectId: action.targetGameObjectId,
                targetComponentTypeName: action.targetComponentTypeName,
                methodName: action.methodName,
              }
              : { ...action })),
        }],
      });
      if (!mountedRef.current) return;
      const savedPath = result?.relativePath || selectedPath;
      setSelectedPath(savedPath || '');
      setStatus(`Saved ${savedPath}`);
      await loadTimelines();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save timeline.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadTimelines]);

  // --- step mutations ---------------------------------------------------------

  const addAction = useCallback((type) => {
    if (!edit) return;
    const action = type === 'event'
      ? { type: 'event', seconds: 0, targetGameObjectId: '', targetComponentTypeName: '', methodName: '' }
      : { type: 'wait', seconds: 1, targetGameObjectId: '', targetComponentTypeName: '', methodName: '' };
    setEdit((current) => ({ ...current, actions: [...current.actions, action] }));
    setSelectedIndex(edit.actions.length);
  }, [edit]);

  const updateStep = useCallback((patch) => {
    if (!edit || selectedIndex < 0) return;
    setEdit((current) => ({
      ...current,
      actions: current.actions.map((action, i) => (i === selectedIndex ? { ...action, ...patch } : action)),
    }));
  }, [edit, selectedIndex]);

  const removeStep = useCallback(() => {
    if (!edit || selectedIndex < 0) return;
    setEdit((current) => ({ ...current, actions: current.actions.filter((_, i) => i !== selectedIndex) }));
    setSelectedIndex(-1);
  }, [edit, selectedIndex]);

  const moveStep = useCallback((delta) => {
    if (!edit || selectedIndex < 0) return;
    const target = selectedIndex + delta;
    if (target < 0 || target >= edit.actions.length) return;
    setEdit((current) => {
      const actions = [...current.actions];
      const [moved] = actions.splice(selectedIndex, 1);
      actions.splice(target, 0, moved);
      return { ...current, actions };
    });
    setSelectedIndex(target);
  }, [edit, selectedIndex]);

  // --- drag to reorder --------------------------------------------------------
  // Rows drop above/below other rows in the step list; the arrow buttons stay
  // as the keyboard-friendly equivalent.

  const moveStepTo = useCallback((from, to) => {
    if (!edit) return;
    if (from < 0 || from >= edit.actions.length) return;
    let insert = to;
    if (from < to) insert -= 1;
    insert = Math.max(0, Math.min(insert, edit.actions.length));
    setEdit((current) => {
      const actions = [...current.actions];
      const [moved] = actions.splice(from, 1);
      if (!moved) return current;
      actions.splice(insert, 0, moved);
      return { ...current, actions };
    });
    setSelectedIndex(insert);
  }, [edit]);

  const handleDragStart = useCallback((index) => (event) => {
    dragRef.current = { index };
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', String(index));
  }, []);

  const handleRowDragOver = useCallback((index) => (event) => {
    if (!dragRef.current) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = 'move';
    const rect = event.currentTarget.getBoundingClientRect();
    const before = event.clientY < rect.top + rect.height / 2;
    setDropHint({ index, before });
  }, []);

  const handleRowDrop = useCallback((index) => (event) => {
    event.preventDefault();
    const drag = dragRef.current;
    dragRef.current = null;
    setDropHint(null);
    if (!drag) return;
    const rect = event.currentTarget.getBoundingClientRect();
    const before = event.clientY < rect.top + rect.height / 2;
    moveStepTo(drag.index, before ? index : index + 1);
  }, [moveStepTo]);

  const clearDrag = useCallback(() => {
    dragRef.current = null;
    setDropHint(null);
  }, []);

  // --- render ---------------------------------------------------------------

  const selectedStep = edit && selectedIndex >= 0 && selectedIndex < edit.actions.length
    ? edit.actions[selectedIndex]
    : null;
  const selectedTarget = selectedStep
    ? entities.find((entity) => entity.id === selectedStep.targetGameObjectId)
    : null;
  const componentOptions = Array.isArray(selectedTarget?.componentTypeNames)
    ? selectedTarget.componentTypeNames
    : [];

  return (
    <section className="panel timeline-editor">
      <div className="timeline-editor-layout">
        <aside className="timeline-sidebar">
          <span className="micro-label cyan">TIMELINES</span>
          <div className="tool-buttons">
            <button type="button" onClick={newTimeline} disabled={busy}>New timeline</button>
          </div>
          <ul className="timeline-list">
            {timelines.map((timeline) => (
              <li key={timeline.relativePath}>
                <button
                  type="button"
                  className={`timeline-file${timeline.relativePath === selectedPath ? ' is-selected' : ''}`}
                  onClick={() => openTimeline(timeline.relativePath)}
                  disabled={busy}
                  title={timeline.issue || timeline.relativePath}
                >
                  {timeline.relativePath}
                  {timeline.issue ? ` ⚠ ${timeline.issue}` : ''}
                </button>
              </li>
            ))}
            {timelines.length === 0 && <li className="muted">No .timeline files yet.</li>}
          </ul>
        </aside>

        <div className="timeline-main">
          {edit ? (
            <>
              <div className="timeline-toolbar">
                <label className="timeline-field">
                  <span>Name</span>
                  <input
                    type="text"
                    value={edit.name}
                    onChange={(event) => setEdit({ ...edit, name: event.target.value })}
                  />
                </label>
                <button type="button" onClick={saveTimeline} disabled={busy}>
                  {selectedPath ? 'Save' : 'Save as new'}
                </button>
              </div>

              <div className="timeline-actionbar">
                <button
                  type="button"
                  onClick={() => addAction('event')}
                  disabled={busy}
                  title="Add a GameEvent step"
                >
                  Add event
                </button>
                <button
                  type="button"
                  onClick={() => addAction('wait')}
                  disabled={busy}
                  title="Add a wait step"
                >
                  Add wait
                </button>
                <span className="timeline-actionbar-sep" aria-hidden="true" />
                <button
                  type="button"
                  onClick={() => moveStep(-1)}
                  disabled={busy || selectedIndex <= 0}
                  title="Move the selected step up"
                >
                  ▲
                </button>
                <button
                  type="button"
                  onClick={() => moveStep(1)}
                  disabled={busy || selectedIndex < 0 || selectedIndex >= edit.actions.length - 1}
                  title="Move the selected step down"
                >
                  ▼
                </button>
                <button
                  type="button"
                  onClick={removeStep}
                  disabled={busy || !selectedStep}
                  title="Delete the selected step"
                >
                  Delete
                </button>
              </div>

              <div className="timeline-workspace">
                <div className="timeline-steps">
                  {edit.actions.map((action, index) => {
                  const isBefore = dropHint?.index === index && dropHint.before;
                  const isAfter = dropHint?.index === index && !dropHint.before;
                  return (
                    <div
                      key={index}
                      className={`timeline-step${selectedIndex === index ? ' is-selected' : ''}${isBefore ? ' is-drop-before' : ''}${isAfter ? ' is-drop-after' : ''}`}
                      draggable
                      onDragStart={handleDragStart(index)}
                      onDragOver={handleRowDragOver(index)}
                      onDrop={handleRowDrop(index)}
                      onDragEnd={clearDrag}
                      onClick={() => setSelectedIndex(index)}
                    >
                      <span className="timeline-step-index">{index + 1}</span>
                      <span className="timeline-step-summary">{stepSummary(action, entities)}</span>
                    </div>
                  );
                })}
                {edit.actions.length === 0 && (
                  <p className="muted timeline-steps-empty">
                    No steps yet — add an event or wait above.
                  </p>
                )}
              </div>

              <aside className="timeline-inspector">
                {selectedStep ? (
                  <fieldset className="timeline-step-editor">
                    <legend>Step {selectedIndex + 1}{selectedStep.type === 'wait' ? ' — wait' : selectedStep.type === 'event' ? ' — event' : ''}</legend>
                    {selectedStep.type === 'wait' ? (
                      <label className="timeline-field">
                        <span>Seconds</span>
                        <input
                          type="number"
                          min={0}
                          step={0.05}
                          value={selectedStep.seconds}
                          onChange={(event) => updateStep({ seconds: Math.max(0, Number(event.target.value) || 0) })}
                        />
                      </label>
                    ) : selectedStep.type === 'event' ? (
                      <>
                        <label className="timeline-field">
                          <span>Target Object</span>
                          <select
                            value={selectedStep.targetGameObjectId}
                            onChange={(event) => updateStep({ targetGameObjectId: event.target.value })}
                          >
                            <option value="">None</option>
                            {entities.map((entity) => (
                              <option key={entity.id} value={entity.id}>{entityLabel(entity)}</option>
                            ))}
                          </select>
                        </label>
                        <label className="timeline-field">
                          <span>Target Component</span>
                          <select
                            value={selectedStep.targetComponentTypeName}
                            disabled={!selectedStep.targetGameObjectId}
                            onChange={(event) => updateStep({ targetComponentTypeName: event.target.value })}
                          >
                            <option value="">None</option>
                            {componentOptions.map((name) => (
                              <option key={name} value={name}>{shortTypeName(name)}</option>
                            ))}
                          </select>
                        </label>
                        <label className="timeline-field">
                          <span>Target Method</span>
                          <input
                            type="text"
                            value={selectedStep.methodName}
                            placeholder="Parameterless public void method"
                            disabled={!selectedStep.targetGameObjectId}
                            onChange={(event) => updateStep({ methodName: event.target.value })}
                          />
                        </label>
                      </>
                    ) : (
                      <p className="muted">
                        '{selectedStep.type}' steps are preserved but not editable in this build.
                      </p>
                    )}
                  </fieldset>
                ) : (
                  <p className="muted">Select a step to edit it here.</p>
                )}
              </aside>
              </div>
            </>
          ) : (
            <p className="muted">Open a timeline from the list, or create a new one.</p>
          )}

          {status && <p className="muted">{status}</p>}
          {error && <p style={{ color: 'var(--danger-text)' }}>{error}</p>}
        </div>
      </div>
    </section>
  );
}
