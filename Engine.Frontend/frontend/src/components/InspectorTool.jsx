import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['SelectionChanged', 'SceneHierarchyChanged', 'ScriptTypesReloaded']);
// TransformChanged is deliberately NOT a full-refresh event: gizmo drags emit it
// every frame, and the targeted transform-card patch handles it live.
// hierarchy.refresh emits SceneHierarchyChanged; ignoring that one source prevents
// the inspector's own read from re-arming itself. SelectionChanged from the
// hierarchy tool remains a real refresh signal. Viewport gizmo moves dispatch
// under the "viewport.gizmo" source and must live-refresh the Transform card.
const OWN_REFRESH_SOURCES = new Set([
  'hierarchy.refresh',
  'component.add',
  'component.remove',
  'entity.rename',
]);

// A38: live transforms track the drag itself. This is a throttle (leading +
// trailing), not a debounce: a continuous drag patches the Transform card about
// eleven times per second instead of once after the drag ends.
const TRANSFORM_PATCH_INTERVAL_MS = 90;

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function shortTypeName(typeName) {
  const name = String(typeName || '');
  return name.endsWith('Component') ? name.slice(0, -'Component'.length) : name || '(component)';
}

function splitGameEventToken(token) {
  const parts = String(token ?? '').split('|');
  return [parts[0] ?? '', parts[1] ?? '', parts[2] ?? ''];
}

function entityLabel(entity) {
  return entity?.name || entity?.id || '(unnamed)';
}

function assetListIdForField(name) {
  if (name === 'SoundPath') return 'inspector-audio-keys';
  if (name === 'TexturePath') return 'inspector-texture-keys';
  if (name === 'SpriteSheetPath') return 'inspector-sheet-keys';
  return null;
}

function InspectorField({ typeName, field, value, entities, disabled, onCommit, assetKeys }) {
  const current = value || {};
  const label = current.displayName || field.displayName || field.name;
  const rawValue = String(current.value ?? '');
  const readOnly = Boolean(disabled || current.readOnly || field.readOnly);
  const hintId = `inspector-hint-${typeName}-${field.name}`;
  const [draft, setDraft] = useState(rawValue);
  const editableItems = Array.isArray(current.items);
  const joinedItems = editableItems ? current.items.join(', ') : null;

  useEffect(() => {
    setDraft(rawValue);
  }, [rawValue]);

  // Collection fields edit a joined token; the list itself is the change signal.
  useEffect(() => {
    if (joinedItems !== null) setDraft(joinedItems);
  }, [joinedItems]);

  const commit = (nextValue) => {
    if (!readOnly) onCommit(typeName, field, nextValue);
  };

  const commitDraft = () => {
    if (draft === rawValue) return;
    commit(draft);
  };

  if (field.kind === 'gameEvent') {
    const [targetId, componentTypeName, methodName] = splitGameEventToken(rawValue);
    const targetEntity = entities.find((entity) => entity.id === targetId);
    const componentOptions = Array.isArray(targetEntity?.componentTypeNames)
      ? targetEntity.componentTypeNames
      : [];
    const methodOptions = Array.isArray(current.methodChoices) ? current.methodChoices : [];
    const methods = methodOptions.includes(methodName) || !methodName
      ? methodOptions
      : [methodName, ...methodOptions];

    return (
      <fieldset className="inspector-gameevent">
        <legend>{label}</legend>
        <label className="inspector-field gameevent-field">
          <span className="inspector-label">Target Object</span>
          <select
            aria-label={`${label} Target Object`}
            value={targetId}
            disabled={readOnly}
            onChange={(event) => commit(`${event.target.value}||`)}
          >
            <option value="">None</option>
            {entities.map((entity) => (
              <option key={entity.id} value={entity.id}>{entityLabel(entity)}</option>
            ))}
          </select>
          <span className="gameevent-value">{targetEntity ? entityLabel(targetEntity) : 'None'}</span>
        </label>
        <label className="inspector-field gameevent-field">
          <span className="inspector-label">Target Component</span>
          <select
            aria-label={`${label} Target Component`}
            value={componentTypeName}
            disabled={readOnly || !targetId}
            onChange={(event) => commit(`${targetId}|${event.target.value}|`)}
          >
            <option value="">None</option>
            {componentOptions.map((name) => (
              <option key={name} value={name}>{shortTypeName(name)}</option>
            ))}
          </select>
          <span className="gameevent-value">{componentTypeName ? shortTypeName(componentTypeName) : 'None'}</span>
        </label>
        <label className="inspector-field gameevent-field">
          <span className="inspector-label">Target Method</span>
          <select
            aria-label={`${label} Target Method`}
            value={methodName}
            disabled={readOnly || !componentTypeName}
            onChange={(event) => commit(`${targetId}|${componentTypeName}|${event.target.value}`)}
          >
            <option value="">None</option>
            {methods.map((name) => (
              <option key={name} value={name}>{name}</option>
            ))}
          </select>
          <span className="gameevent-value">{methodName || 'None'}</span>
        </label>
      </fieldset>
    );
  }

  if (field.kind === 'boolean') {
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="checkbox"
          aria-label={label}
          checked={rawValue.toLowerCase() === 'true'}
          disabled={readOnly}
          onChange={(event) => commit(String(event.target.checked))}
        />
      </label>
    );
  }

  const allowedValues = Array.isArray(current.allowedValues)
    ? current.allowedValues
    : Array.isArray(field.allowedValues) ? field.allowedValues : [];
  if (field.kind === 'enum' && allowedValues.length > 0) {
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <select
          aria-label={label}
          value={rawValue}
          disabled={readOnly}
          onChange={(event) => commit(event.target.value)}
        >
          {allowedValues.map((name) => (
            <option key={name} value={name}>{name}</option>
          ))}
        </select>
      </label>
    );
  }

  if (field.kind === 'collection') {
    const count = Number.isInteger(current.count) ? current.count : rawValue;
    if (editableItems) {
      return (
        <label className="inspector-field">
          <span className="inspector-label">{label}</span>
          <input
            type="text"
            aria-label={label}
            aria-describedby={hintId}
            placeholder="Comma-separated values, e.g. 0,1,2"
            value={draft}
            readOnly={readOnly}
            disabled={readOnly}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key !== 'Enter') return;
              event.preventDefault();
              commit(draft);
            }}
            onBlur={() => commit(draft)}
          />
          <span className="inspector-hint" id={hintId}>
            {field.name === 'Frames'
              ? 'Slice indices; leave empty to play every cell of the sheet in order.'
              : 'Comma-separated list, committed on Enter or blur.'}
          </span>
        </label>
      );
    }

    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="text"
          aria-label={label}
          aria-describedby={hintId}
          value={`${count} item(s)`}
          readOnly
          disabled
        />
        <span className="inspector-hint" id={hintId}>Collection editing is not available in Alpha.</span>
      </label>
    );
  }

  const assetListId = assetListIdForField(field.name);
  if (field.kind === 'string' && assetListId) {
    const keys = assetListId === 'inspector-audio-keys'
      ? assetKeys?.audio
      : assetListId === 'inspector-texture-keys'
        ? assetKeys?.texture
        : assetKeys?.sheets;
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="text"
          aria-label={label}
          list={assetListId}
          value={draft}
          readOnly={readOnly}
          disabled={readOnly}
          onChange={(event) => setDraft(event.target.value)}
          onKeyDown={(event) => {
            if (event.key !== 'Enter') return;
            event.preventDefault();
            commitDraft();
          }}
          onBlur={commitDraft}
        />
        <datalist id={assetListId}>
          {(Array.isArray(keys) ? keys : []).map((key) => (
            <option key={key} value={key} />
          ))}
        </datalist>
        <span className="inspector-hint" id={hintId}>
          Asset key without extension; pick from discovered assets or type one.
        </span>
      </label>
    );
  }

  return (
    <label className="inspector-field">
      <span className="inspector-label">{label}</span>
      <input
        type={field.kind === 'number' ? 'number' : 'text'}
        aria-label={label}
        value={draft}
        placeholder={field.kind === 'vector2' ? 'x,y' : undefined}
        readOnly={readOnly}
        disabled={readOnly}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          commitDraft();
        }}
        onBlur={commitDraft}
      />
    </label>
  );
}

export default function InspectorTool() {
  const [hierarchy, setHierarchy] = useState(null);
  const [cards, setCards] = useState([]);
  const [componentTypes, setComponentTypes] = useState([]);
  const [pendingComponentType, setPendingComponentType] = useState('');
  const [nameDraft, setNameDraft] = useState('');
  const [expanded, setExpanded] = useState({});
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [saving, setSaving] = useState(false);
  const [assetKeys, setAssetKeys] = useState(null);
  const mountedRef = useRef(true);
  const transformRefreshTimerRef = useRef(null);
  const lastTransformPatchAtRef = useRef(0);
  const transformPatchSeqRef = useRef(0);
  const requestRef = useRef(0);
  const cardsRef = useRef([]);
  const hierarchyRef = useRef(null);

  useEffect(() => {
    cardsRef.current = cards;
  }, [cards]);

  useEffect(() => {
    hierarchyRef.current = hierarchy;
  }, [hierarchy]);

  // Discovered asset keys for SoundPath/TexturePath/SpriteSheetPath pickers.
  // Reloaded per scene so a different project's assets never leak in; failures
  // leave the previous lists (the fields stay free-text).
  useEffect(() => {
    let active = true;
    Promise.all([
      sendCommand('assets.keys', { assetType: 'audio' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'texture' }).catch(() => null),
      sendCommand('spritesheet.keys').catch(() => null),
    ]).then(([audio, texture, sheets]) => {
      if (!active) return;
      setAssetKeys({
        audio: Array.isArray(audio?.keys) ? audio.keys : [],
        texture: Array.isArray(texture?.keys) ? texture.keys : [],
        sheets: Array.isArray(sheets?.keys) ? sheets.keys : [],
      });
    });
    return () => { active = false; };
  }, [hierarchy?.scenePath]);

  const loadCards = useCallback(async (dto, request) => {
    if (!mountedRef.current || request !== requestRef.current) return;

    setHierarchy(dto || null);
    const selectedId = dto?.selectedId ?? null;
    const entities = Array.isArray(dto?.entities) ? dto.entities : [];
    const selected = selectedId == null
      ? null
      : entities.find((entity) => entity.id === String(selectedId));
    const typeNames = Array.isArray(selected?.componentTypeNames)
      ? selected.componentTypeNames
      : [];

    if (!selectedId || typeNames.length === 0) {
      setCards([]);
      return;
    }

    const loaded = await Promise.all(typeNames.map(async (typeName) => {
      try {
        const schema = await sendCommand('property.describe', { typeName });
        const fields = Array.isArray(schema?.fields) ? schema.fields : [];
        const values = {};
        for (const field of fields) {
          try {
            values[field.name] = await sendCommand('property.get', {
              entityId: selectedId,
              componentTypeName: typeName,
              propertyName: field.name,
            });
          } catch (failure) {
            setError(failureMessage(failure, `Failed to read '${field.name}'.`));
          }
        }

        return {
          typeName,
          schema: schema || { displayName: shortTypeName(typeName) },
          values,
          error: '',
        };
      } catch (failure) {
        return {
          typeName,
          schema: { displayName: shortTypeName(typeName) },
          values: {},
          error: failureMessage(failure, `Failed to describe '${typeName}'.`),
        };
      }
    }));

    if (mountedRef.current && request === requestRef.current) setCards(loaded);
  }, []);

  const loadInspector = useCallback(async () => {
    const request = ++requestRef.current;
    setBusy(true);
    try {
      const dto = await sendCommand('hierarchy.refresh');
      await loadCards(dto, request);
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, 'Failed to refresh the inspector.'));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, [loadCards]);

  // A38: live transform display — patches ONLY the Transform card's values
  // (cheap property.get calls) so dragging a gizmo shows live coordinates
  // without a full hierarchy reload. Runs for the selected entity only; other
  // entities' transforms are irrelevant to the Inspector.
  const refreshTransformCard = useCallback(async (entityId) => {
    const selectedId = hierarchyRef.current?.selectedId
      ? String(hierarchyRef.current.selectedId)
      : '';
    if (!selectedId || selectedId !== String(entityId)) return;

    const card = cardsRef.current.find((candidate) => candidate.typeName === 'TransformComponent');
    const fieldNames = Array.isArray(card?.schema?.fields)
      ? card.schema.fields.map((field) => field.name)
      : [];
    if (fieldNames.length === 0) return;

    // Stale patches must not overwrite newer ones: gizmo drags can have several
    // reads in flight at once.
    const sequence = ++transformPatchSeqRef.current;
    const values = { ...card.values };
    await Promise.all(fieldNames.map(async (fieldName) => {
      try {
        values[fieldName] = await sendCommand('property.get', {
          entityId,
          componentTypeName: 'TransformComponent',
          propertyName: fieldName,
        });
      } catch {
        // Keep the previously displayed value on a failed read.
      }
    }));

    if (!mountedRef.current || sequence !== transformPatchSeqRef.current) return;
    if (String(hierarchyRef.current?.selectedId ?? '') !== String(entityId)) return;
    setCards((previous) => previous.map((candidate) => candidate.typeName === 'TransformComponent'
      ? { ...candidate, values }
      : candidate));
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (envelope?.name === 'TransformChanged') {
        // Live transform display: only when the moved entity is the one the
        // Inspector is showing, and patched card-local (see refreshTransformCard).
        const movedId = envelope?.payload?.entityId ? String(envelope.payload.entityId) : '';
        const selectedId = hierarchyRef.current?.selectedId
          ? String(hierarchyRef.current.selectedId)
          : '';
        if (!movedId || !selectedId || movedId !== selectedId) return;

        const now = Date.now();
        const sinceLastPatch = now - lastTransformPatchAtRef.current;
        if (sinceLastPatch >= TRANSFORM_PATCH_INTERVAL_MS) {
          if (transformRefreshTimerRef.current) {
            clearTimeout(transformRefreshTimerRef.current);
            transformRefreshTimerRef.current = null;
          }
          lastTransformPatchAtRef.current = now;
          void refreshTransformCard(movedId);
        } else if (!transformRefreshTimerRef.current) {
          // Trailing patch: the last event of a burst still lands, so the final
          // position is exact even if the drag ends between ticks.
          transformRefreshTimerRef.current = setTimeout(() => {
            transformRefreshTimerRef.current = null;
            lastTransformPatchAtRef.current = Date.now();
            if (mountedRef.current) void refreshTransformCard(movedId);
          }, TRANSFORM_PATCH_INTERVAL_MS - sinceLastPatch);
        }
        return;
      }

      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (OWN_REFRESH_SOURCES.has(envelope?.source)) return;

      loadInspector();
      // A29: fresh gameplay types arrive with ScriptTypesReloaded, so the
      // Add-Component picker must refetch its list alongside the scene read.
      sendCommand('component.types.list')
        .then((dto) => {
          if (mountedRef.current) {
            setComponentTypes(Array.isArray(dto?.types) ? dto.types : []);
          }
        })
        .catch(() => { });
    });

    loadInspector();
    sendCommand('component.types.list')
      .then((dto) => {
        if (mountedRef.current) {
          setComponentTypes(Array.isArray(dto?.types) ? dto.types : []);
        }
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setError(failureMessage(failure, 'Failed to list component types.'));
        }
      });
    return () => {
      mountedRef.current = false;
      stop();
      if (transformRefreshTimerRef.current) {
        clearTimeout(transformRefreshTimerRef.current);
        transformRefreshTimerRef.current = null;
      }
    };
  }, [loadInspector, refreshTransformCard]);

  const applyValue = useCallback(async (typeName, field, rawValue) => {
    const selectedId = hierarchy?.selectedId ?? null;
    if (!selectedId) {
      setError('Select an entity before editing a property.');
      return;
    }

    setError('');
    setSaving(true);
    try {
      const updated = await sendCommand('property.set', {
        entityId: selectedId,
        componentTypeName: typeName,
        propertyName: field.name,
        rawValue,
        gameEventComponentTypeName: field.kind === 'gameEvent'
          ? splitGameEventToken(rawValue)[1]
          : undefined,
      });
      setCards((current) => current.map((card) => card.typeName === typeName
        ? { ...card, values: { ...card.values, [field.name]: updated } }
        : card));
    } catch (failure) {
      setError(failureMessage(failure, `Failed to set '${field.name}'.`));
    } finally {
      setSaving(false);
    }
  }, [hierarchy?.selectedId]);

  const commitName = useCallback(async () => {
    const entityId = hierarchy?.selectedId ?? null;
    if (!entityId) return;

    const name = nameDraft.trim();
    if (!name) {
      setError('Entity name cannot be empty.');
      return;
    }

    setError('');
    setSaving(true);
    try {
      const dto = await sendCommand('entity.rename', { id: entityId, name });
      if (!mountedRef.current) return;
      setNameDraft(name);
      if (dto) setHierarchy(dto);
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, 'Failed to rename the entity.'));
      }
    } finally {
      if (mountedRef.current) setSaving(false);
    }
  }, [hierarchy?.selectedId, nameDraft]);

  // Editor-only audio previews: navigation-grade side effects, never scene
  // mutations. Preview uses the committed SoundPath; stop is always safe.
  const previewAudio = useCallback(async (cardTypeName) => {
    const entityId = hierarchy?.selectedId ?? null;
    if (!entityId) {
      setError('Select an entity before previewing audio.');
      return;
    }

    setError('');
    try {
      await sendCommand('audio.preview', { entityId, componentTypeName: cardTypeName });
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, 'Failed to preview the audio clip.'));
      }
    }
  }, [hierarchy?.selectedId]);

  const stopAudioPreview = useCallback(async () => {
    setError('');
    try {
      await sendCommand('audio.stopPreview', {});
    } catch (failure) {
      if (mountedRef.current) {
        setError(failureMessage(failure, 'Failed to stop the audio preview.'));
      }
    }
  }, []);

  const mutateComponents = useCallback(async (commandId, requestedType = pendingComponentType) => {
    const entityId = hierarchy?.selectedId ?? null;
    const componentType = requestedType;
    if (!entityId || !componentType) {
      setError('Select an entity and a component type first.');
      return;
    }
    if (commandId === 'component.remove' && componentType === 'TransformComponent') {
      setError('TransformComponent cannot be removed.');
      return;
    }

    const request = ++requestRef.current;
    setError('');
    setBusy(true);
    try {
      const dto = await sendCommand(commandId, { entityId, componentType });
      if (!mountedRef.current || request !== requestRef.current) return;
      setPendingComponentType('');
      await loadCards(dto, request);
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, `Failed to ${commandId === 'component.add' ? 'add' : 'remove'} component.`));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, [hierarchy?.selectedId, loadCards, pendingComponentType]);

  const selectedId = hierarchy?.selectedId ?? null;
  const entities = Array.isArray(hierarchy?.entities) ? hierarchy.entities : [];
  const selectedEntity = selectedId == null
    ? null
    : entities.find((entity) => entity.id === String(selectedId)) ?? null;
  const selectedName = selectedEntity?.name || (selectedId == null ? null : String(selectedId));
  const attachedTypeNames = Array.isArray(selectedEntity?.componentTypeNames)
    ? selectedEntity.componentTypeNames
    : [];
  const attachedTypes = new Set(attachedTypeNames);
  const selectedTypeAttached = Boolean(pendingComponentType) &&
    attachedTypeNames.some((name) =>
      name === pendingComponentType ||
      (name === shortTypeName(pendingComponentType) && pendingComponentType !== 'TransformComponent'));
  const canAddComponent = Boolean(selectedId && pendingComponentType && !selectedTypeAttached && !busy);

  useEffect(() => {
    setNameDraft(selectedEntity?.name ?? '');
  }, [selectedEntity?.id, selectedEntity?.name]);

  return (
    <section className="panel inspector-tool" aria-label="Inspector">
      <div className="inspector-status">
        <span>{selectedName ? `SELECTED ${selectedName}` : 'NO SELECTION'}</span>
        <span className="console-filter">{saving ? 'SAVING' : busy ? 'LOADING' : 'LIVE'}</span>
        <span className="muted">{cards.length} COMPONENT(S)</span>
      </div>

      <div className="inspector-actions">
        <label className="inspector-component-picker">
          <span className="inspector-label">Component</span>
          <select
            className="inspector-component-menu"
            aria-label="Component type"
            value={pendingComponentType}
            disabled={!selectedId || busy}
            onChange={(event) => setPendingComponentType(event.target.value)}
          >
            <option value="">Choose a component…</option>
            {componentTypes.map((type) => {
              const value = type.fullName || type.name;
              const alreadyAttached = attachedTypes.has(type.name) || attachedTypes.has(shortTypeName(type.name));
              return (
                <option key={value} value={value} disabled={alreadyAttached}>
                  {shortTypeName(type.name)}{alreadyAttached ? ' (Already Attached)' : ''}
                </option>
              );
            })}
          </select>
        </label>
        <button
          type="button"
          className="inspector-add"
          aria-label="Add Component"
          disabled={!canAddComponent}
          onClick={() => mutateComponents('component.add')}
        >
          Add Component
        </button>
      </div>

      {error && (
        <div className="hierarchy-error inspector-error" role="alert">
          {error}
        </div>
      )}

      <div className="inspector-cards">
        {selectedEntity && (
          <article
            className="inspector-card inspector-gameobject-card"
            aria-label={`GameObject properties for ${selectedName}`}
          >
            <div className="inspector-card-header inspector-gameobject-header">
              <span className="inspector-card-glyph" aria-hidden="true">◆</span>
              <span>GAMEOBJECT</span>
            </div>
            <div className="inspector-card-body inspector-gameobject-fields">
              <label className="inspector-field">
                <span className="inspector-label">Name</span>
                <input
                  type="text"
                  aria-label="GameObject Name"
                  value={nameDraft}
                  onChange={(event) => setNameDraft(event.target.value)}
                  onKeyDown={(event) => {
                    if (event.key !== 'Enter') return;
                    event.preventDefault();
                    commitName();
                  }}
                  onBlur={commitName}
                />
              </label>
              <div className="inspector-gameobject-id-row">
                <span className="inspector-label">Id</span>
                <button
                  type="button"
                  className="inspector-id-copy"
                  aria-label={`Copy GameObject Id ${selectedEntity.id || ''}`}
                  title="Copy Id"
                  onClick={() => navigator.clipboard?.writeText(selectedEntity.id || '').catch(() => {})}
                >
                  <span className="inspector-id-value">{selectedEntity.id || ''}</span>
                  <span aria-hidden="true">⧉</span>
                </button>
              </div>
              <label className="inspector-toggle-row">
                <input
                  type="checkbox"
                  aria-label="GameObject Active"
                  checked={Boolean(selectedEntity.isActive)}
                  readOnly
                  disabled
                />
                <span className="inspector-label">Active</span>
              </label>
              <span className="inspector-hint">Press Enter or blur to commit the name; hierarchy edits use entity commands.</span>
            </div>
          </article>
        )}
        {cards.length === 0 && !selectedEntity && (
          <p className="inspector-empty">Select an entity in the hierarchy to inspect its components.</p>
        )}
        {cards.length === 0 && selectedEntity && (
          <p className="inspector-empty">This entity has no component properties.</p>
        )}
        {cards.map((card) => {
          const key = `${selectedId}|${card.typeName}`;
          const isExpanded = expanded[key] !== false;
          const fields = Array.isArray(card.schema?.fields) ? card.schema.fields : [];
          const isAudioCard = String(card.typeName || '').endsWith('AudioComponent');
          const audioSoundPath = isAudioCard
            ? String(card.values?.SoundPath?.value ?? '').trim()
            : '';

          return (
            <article className="inspector-card" key={key}>
              <div className="inspector-card-header-row">
                <button
                  type="button"
                  className="inspector-card-header"
                  aria-expanded={isExpanded}
                  aria-label={`${card.schema?.displayName || shortTypeName(card.typeName)} component properties`}
                  onClick={() => setExpanded((current) => ({ ...current, [key]: !isExpanded }))}
                >
                  <span className="inspector-card-glyph" aria-hidden="true">{isExpanded ? '▼' : '►'}</span>
                  <span>{card.schema?.displayName || shortTypeName(card.typeName)}</span>
                </button>
                {isAudioCard && (
                  <>
                    <button
                      type="button"
                      className="inspector-card-audio-preview"
                      aria-label="Preview audio clip"
                      title="Preview the committed clip"
                      disabled={busy || saving || audioSoundPath.length === 0}
                      onClick={() => previewAudio(card.typeName)}
                    >
                      ▶
                    </button>
                    <button
                      type="button"
                      className="inspector-card-audio-stop"
                      aria-label="Stop audio preview"
                      title="Stop the preview"
                      disabled={busy || saving}
                      onClick={stopAudioPreview}
                    >
                      ■
                    </button>
                  </>
                )}
                {card.typeName !== 'TransformComponent' && (
                  <button
                    type="button"
                    className="inspector-card-remove"
                    aria-label={`Remove ${shortTypeName(card.typeName)}`}
                    title={`Remove ${shortTypeName(card.typeName)}`}
                    disabled={busy || saving}
                    onClick={() => mutateComponents('component.remove', card.typeName)}
                  >
                    ×
                  </button>
                )}
              </div>
              {isExpanded && (
                <div className="inspector-card-body">
                  {card.error && <p className="inspector-error" role="alert">{card.error}</p>}
                  {fields.length === 0 && !card.error ? (
                    <p className="inspector-empty">No editable properties.</p>
                  ) : fields.map((field) => (
                    <InspectorField
                      key={field.name}
                      typeName={card.typeName}
                      field={field}
                      value={card.values?.[field.name]}
                      entities={entities}
                      disabled={saving}
                      onCommit={applyValue}
                      assetKeys={assetKeys}
                    />
                  ))}
                </div>
              )}
            </article>
          );
        })}
      </div>

      <div className="panel-footer">
        <span>{hierarchy?.isLoaded ? 'SCENE LOADED' : 'NO SCENE'}</span>
        <span className="muted">{saving ? 'WAIT FOR SAVE' : 'COMMANDS ONLY'}</span>
      </div>
    </section>
  );
}
