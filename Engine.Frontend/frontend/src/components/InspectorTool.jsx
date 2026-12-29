import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import { evaluateCurve } from '../curveMath.js';
import ShaderParametersSection from './ShaderParameterEditor.jsx';
import NetworkComponentSection from './NetworkComponentEditor.jsx';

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

const GAMEOBJECT_TYPE_NAME = 'Engine.Core.ECS.GameObject';

// Component card ordering. 'az' (default) reproduces the alphabetical order the
// backend reports in componentTypeNames; the other modes use the attach order
// the session tracks in componentAttachOrder (order the components were added).
const CARD_SORT_MODES = [
  { id: 'az', label: 'A→Z', title: 'Sort components alphabetically' },
  { id: 'added-asc', label: 'Added ↑', title: 'Added oldest→newest' },
  { id: 'added-desc', label: 'Added ↓', title: 'Added newest→first' },
];
// Module-level so the chosen mode survives InspectorTool remounts for the
// whole frontend session (no localStorage; resets on app restart).
let sessionCardSortMode = 'az';

// Ordinal comparison — matches the backend's StringComparer.Ordinal ordering
// for componentTypeNames so the default mode reproduces the current behavior.
function compareOrdinal(a, b) {
  if (a < b) return -1;
  if (a > b) return 1;
  return 0;
}

// Stable card sort for the selected entity. Cards whose type name is missing
// from the attach order keep alphabetical order after the known entries.
function sortCards(cards, mode, attachOrder) {
  const list = [...cards];
  if (mode === 'az') {
    return list.sort((a, b) => compareOrdinal(String(a.typeName), String(b.typeName)));
  }

  const rank = new Map((Array.isArray(attachOrder) ? attachOrder : []).map((name, index) => [String(name), index]));
  const unknown = mode === 'added-asc' ? Number.MAX_SAFE_INTEGER : Number.MAX_SAFE_INTEGER;
  const keyed = list.map((card) => {
    const typeName = String(card.typeName);
    const index = rank.get(typeName);
    return {
      card,
      key: index === undefined ? unknown : (mode === 'added-asc' ? index : -index),
      typeName,
    };
  });
  keyed.sort((a, b) => (a.key - b.key) || compareOrdinal(a.typeName, b.typeName));
  return keyed.map((entry) => entry.card);
}

// Asset pickers prefer the annotation's asset type and fall back to the legacy
// member-name convention for unannotated members.
function assetListIdForField(field) {
  const assetType = String(field?.references?.assetType || '');
  if (assetType.includes('SoundEffect')) return 'inspector-audio-keys';
  if (assetType.includes('Effect')) return 'inspector-effect-keys';
  if (assetType.includes('Spritesheet')) return 'inspector-sheet-keys';
  if (assetType.includes('Texture2D')) return 'inspector-texture-keys';
  if (assetType.includes('Curve')) return 'inspector-curve-keys';
  if (assetType.includes('Timeline')) return 'inspector-timeline-keys';
  if (assetType.includes('NoiseGraph')) return 'inspector-noise-keys';
  if (assetType.includes('AnimTree')) return 'inspector-animtree-keys';
  if (assetType.includes('NodeGraph')) return 'inspector-graph-keys';

  const name = field?.name;
  if (name === 'SoundPath') return 'inspector-audio-keys';
  if (name === 'Bus') return 'inspector-bus-keys';
  if (name === 'TexturePath') return 'inspector-texture-keys';
  if (name === 'SpriteSheetPath') return 'inspector-sheet-keys';
  if (name === 'CurvePath') return 'inspector-curve-keys';
  if (name === 'TimelinePath') return 'inspector-timeline-keys';
  if (name === 'NoisePath') return 'inspector-noise-keys';
  if (name === 'AnimTreePath') return 'inspector-animtree-keys';
  if (name === 'GraphPath') return 'inspector-graph-keys';
  return null;
}

// A 'Default<State>'-style string field (StateComponent.DefaultState ↔
// States) suggests its values from the sibling '<base>s' string-collection
// field's live value, so the choices follow chip adds/removes/renames. The
// input itself always shows the raw token, so a stale default (not currently
// in the list) still displays and free text always works.
function defaultChoiceSourceFor(fieldName, siblingValues) {
  const name = String(fieldName || '');
  if (!name.startsWith('Default') || name.length <= 'Default'.length) return null;
  const collectionName = `${name.slice('Default'.length)}s`;
  const sibling = siblingValues?.[collectionName];
  return sibling?.kind === 'collection' && Array.isArray(sibling?.items)
    ? collectionName
    : null;
}

// The inverse mapping, used by the chip editor's rename cascade: a
// '<State>s' collection follows renames into the 'Default<State>' string
// sibling when that sibling currently holds the old name.
function defaultSiblingFor(collectionName, siblingValues) {
  const name = String(collectionName || '');
  if (!name.endsWith('s') || name.length <= 1) return null;
  const candidate = `Default${name.slice(0, -1)}`;
  const sibling = siblingValues?.[candidate];
  return sibling?.kind === 'string' ? candidate : null;
}

// [PlayerControllerComponent] The '<X>Action' fields bind to names declared in
// the project's single input action map.
const PLAYER_ACTION_FIELDS = new Set([
  'HorizontalAction', 'VerticalAction', 'JumpAction', 'FireAction', 'InteractAction',
]);

// [PlayerControllerComponent] The '<X>State' fields optionally bind that
// action's press edge to a StateComponent state on the same GameObject.
const PLAYER_STATE_FIELDS = new Set(['JumpState', 'FireState', 'InteractState']);

function isTruthyToken(token) {
  const text = String(token ?? '').trim().toLowerCase();
  if (!text) return false;
  return text !== 'false' && text !== '0' && text !== 'none';
}

function isFieldVisible(field, values) {
  const conditions = Array.isArray(field?.showIf) ? field.showIf : [];
  if (conditions.length === 0) return true;
  return conditions.every((condition) => {
    const actual = String(values?.[condition.memberName]?.value ?? '').trim();
    const expected = condition.expectedValue;
    if (expected === null || expected === undefined || expected === '') {
      return isTruthyToken(actual);
    }
    return actual.toLowerCase() === String(expected).trim().toLowerCase();
  });
}

function entityMatchesReference(entity, requiredComponentType) {
  if (!requiredComponentType) return true;
  const names = Array.isArray(entity?.componentTypeNames) ? entity.componentTypeNames : [];
  return names.some((name) => name === requiredComponentType ||
    shortTypeName(name) === shortTypeName(requiredComponentType));
}

// Consecutive fields sharing a foldout group become one collapsible block.
function buildFieldBlocks(fields, values) {
  const visible = (Array.isArray(fields) ? fields : []).filter((field) => isFieldVisible(field, values));
  const blocks = [];
  let index = 0;
  while (index < visible.length) {
    const group = visible[index]?.layout?.group;
    if (!group) {
      blocks.push({ kind: 'field', field: visible[index] });
      index += 1;
      continue;
    }

    const run = [];
    while (index < visible.length && visible[index]?.layout?.group === group) {
      run.push(visible[index]);
      index += 1;
    }
    blocks.push({
      kind: 'group',
      group,
      groupExpanded: run[0]?.layout?.groupExpanded,
      fields: run,
    });
  }
  return blocks;
}

// Debounced sparkline preview of the bound .curve asset, rendered below the
// [Curve] field's key input. Samples the shared evaluateCurve mirror so the
// shape matches what the engine samples; clicking opens the CurveEditor tool.
const CURVE_PREVIEW_SAMPLES = 48;
const CURVE_PREVIEW_DEBOUNCE_MS = 250;

function CurvePreview({ path }) {
  const [keys, setKeys] = useState(null);
  const [loadError, setLoadError] = useState('');
  // Bumped by curve file changes (ProjectFilesChanged) so editing a curve in
  // the CurveEditor refreshes the preview even though the bound path is
  // unchanged.
  const [assetRevision, setAssetRevision] = useState(0);

  const trimmedPath = String(path ?? '').trim();

  useEffect(() => subscribe((envelope) => {
    if (envelope?.name !== 'ProjectFilesChanged') return;
    setAssetRevision((revision) => revision + 1);
  }), []);

  useEffect(() => {
    let cancelled = false;
    if (!trimmedPath) {
      setKeys(null);
      setLoadError('');
      return undefined;
    }
    const timer = setTimeout(() => {
      sendCommand('curve.get', { path: trimmedPath })
        .then((detail) => {
          if (cancelled) return;
          setKeys(Array.isArray(detail?.keys) ? detail.keys : []);
          setLoadError('');
        })
        .catch((failure) => {
          if (cancelled) return;
          setKeys(null);
          setLoadError(failureMessage(failure, `Failed to load '${trimmedPath}'.`));
        });
    }, CURVE_PREVIEW_DEBOUNCE_MS);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [trimmedPath, assetRevision]);

  if (!trimmedPath) return null;

  const openCurveEditor = () => {
    sendCommand('tools.open', { id: 'curve-editor' }).catch(() => {});
  };

  let content;
  if (loadError) {
    content = <span className="inspector-curve-preview-message">{loadError}</span>;
  } else if (keys === null) {
    content = <span className="inspector-curve-preview-message">Loading…</span>;
  } else if (keys.length === 0) {
    content = (
      <span className="inspector-curve-preview-message">
        No keys yet — open in the CurveEditor to add some.
      </span>
    );
  } else {
    const sorted = [...keys]
      .map((key) => ({
        time: Number.isFinite(Number(key?.time)) ? Number(key.time) : 0,
        value: Number.isFinite(Number(key?.value)) ? Number(key.value) : 0,
      }))
      .sort((a, b) => a.time - b.time);
    const timeMin = sorted[0].time;
    const timeMax = sorted[sorted.length - 1].time;
    const values = sorted.map((key) => key.value);
    // Zero stays in the value range so the baseline is always visible.
    const valueMin = Math.min(0, ...values);
    const valueMax = Math.max(0, ...values);
    const timeSpan = timeMax > timeMin ? timeMax - timeMin : 1;
    const valueSpan = valueMax > valueMin ? valueMax - valueMin : 1;

    const PREVIEW_WIDTH = 200;
    const PREVIEW_HEIGHT = 56;
    const PAD = 6;
    const toX = (time) => PAD + ((time - timeMin) / timeSpan) * (PREVIEW_WIDTH - 2 * PAD);
    const toY = (value) => PREVIEW_HEIGHT - PAD - ((value - valueMin) / valueSpan) * (PREVIEW_HEIGHT - 2 * PAD);

    const samples = [];
    for (let s = 0; s <= CURVE_PREVIEW_SAMPLES; s++) {
      const time = timeMin + (timeSpan * s) / CURVE_PREVIEW_SAMPLES;
      samples.push(`${toX(time).toFixed(2)},${toY(evaluateCurve(sorted, time)).toFixed(2)}`);
    }
    const linePath = `M ${samples.join(' L ')}`;
    const baselineY = toY(0).toFixed(2);

    content = (
      <svg
        viewBox={`0 0 ${PREVIEW_WIDTH} ${PREVIEW_HEIGHT}`}
        width="100%"
        height={PREVIEW_HEIGHT}
        aria-hidden="true"
      >
        <line
          x1={PAD}
          y1={baselineY}
          x2={PREVIEW_WIDTH - PAD}
          y2={baselineY}
          style={{ stroke: 'var(--border-subtle)' }}
          strokeWidth={1}
        />
        <path d={linePath} fill="none" strokeWidth={1.5} style={{ stroke: 'var(--neon-cyan)' }} />
      </svg>
    );
  }

  return (
    <button
      type="button"
      className="inspector-curve-preview"
      title={`Open '${trimmedPath}' in the CurveEditor`}
      aria-label={`Preview of ${trimmedPath}; opens in the CurveEditor`}
      onClick={openCurveEditor}
    >
      {content}
    </button>
  );
}

// String-element collections (StateComponent.States and friends) render as
// tag chips: typing a name + Enter adds a chip, ✕ removes it, and
// double-clicking a chip turns it into an inline rename field. The list
// round-trips through the same comma-joined token the backend collection
// kind parses (names containing commas are rejected client-side), and a
// rename of the value currently held by the sibling 'Default<State>' string
// field follows the rename in the same save.
function TagChipEditor({
  label, hintId, items, readOnly, onCommitList,
  defaultFieldName, defaultValue, onCommitSibling,
}) {
  const [nameDraft, setNameDraft] = useState('');
  const [renameIndex, setRenameIndex] = useState(null);
  const [renameDraft, setRenameDraft] = useState('');

  const validName = (name, skipIndex = null) =>
    name.length > 0 && !name.includes(',') &&
    !items.some((item, index) => index !== skipIndex && item === name);

  const commitItems = (next) => onCommitList(next);

  const addChip = () => {
    const name = nameDraft.trim();
    if (!validName(name)) return;
    commitItems([...items, name]);
    setNameDraft('');
  };

  const removeChip = (index) => commitItems(items.filter((_, itemIndex) => itemIndex !== index));

  const startRename = (index) => {
    setRenameIndex(index);
    setRenameDraft(items[index]);
  };

  const finishRename = () => {
    const index = renameIndex;
    const name = renameDraft.trim();
    setRenameIndex(null);
    if (index === null || name === items[index] || !validName(name, index)) return;
    commitItems(items.map((item, itemIndex) => (itemIndex === index ? name : item)));
    if (defaultFieldName && onCommitSibling && defaultValue === items[index]) {
      onCommitSibling(name);
    }
  };

  return (
    <div className="inspector-field">
      <span className="inspector-label">{label}</span>
      {items.length === 0 && (
        <span className="inspector-hint">No names yet; type one below and press Enter.</span>
      )}
      <span className="inspector-chip-list">
        {items.map((item, index) => (
          index === renameIndex ? (
            <input
              key={`${item}-${index}-rename`}
              className="inspector-chip-rename"
              aria-label={`${label} rename item ${index + 1}`}
              value={renameDraft}
              autoFocus
              onChange={(event) => setRenameDraft(event.target.value)}
              onBlur={finishRename}
              onKeyDown={(event) => {
                if (event.key === 'Enter') {
                  event.preventDefault();
                  finishRename();
                } else if (event.key === 'Escape') {
                  setRenameIndex(null);
                }
              }}
            />
          ) : (
            <span key={`${item}-${index}`} className="inspector-chip">
              <button
                type="button"
                className="inspector-chip-name"
                title={`Double-click to rename '${item}'`}
                disabled={readOnly}
                onDoubleClick={() => startRename(index)}
              >
                {item}
              </button>
              <button
                type="button"
                className="inspector-chip-remove"
                aria-label={`Remove ${item}`}
                disabled={readOnly}
                onClick={() => removeChip(index)}
              >
                ✕
              </button>
            </span>
          )
        ))}
      </span>
      <input
        type="text"
        className="inspector-chip-input"
        aria-label={`${label} add item`}
        aria-describedby={hintId}
        placeholder="Add a name, press Enter"
        value={nameDraft}
        readOnly={readOnly}
        disabled={readOnly}
        onChange={(event) => setNameDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          addChip();
        }}
        onBlur={addChip}
      />
      <span className="inspector-hint" id={hintId}>
        {`Enter adds a chip; ✕ removes; double-click a chip to rename.` +
          (defaultFieldName
            ? ` Renaming the current ${defaultFieldName} value follows the rename.`
            : '')}
      </span>
    </div>
  );
}

// Collapsed-summary flags-mask picker for [Flags] enum fields (collision
// category/mask): a summary button opening a compact searchable popup instead
// of a wall of inline checkboxes. `categoryNames` are optional project-manifest
// display names (index 0 names Cat1); unnamed bits fall back to the enum name.
function FlagsMaskPicker({ label, mask, options, readOnly, onCommit }) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState('');
  const rootRef = useRef(null);

  // Close on outside click or Escape. Committing stays open so several bits
  // can be toggled in one pass; the summary updates live.
  useEffect(() => {
    if (!open) return undefined;
    const onPointerDown = (event) => {
      if (rootRef.current && !rootRef.current.contains(event.target)) setOpen(false);
    };
    const onKeyDown = (event) => {
      if (event.key === 'Escape') setOpen(false);
    };
    document.addEventListener('mousedown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('mousedown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [open]);

  const allBits = options.reduce((accumulator, option) => accumulator | option.bit, 0);
  const selected = options.filter((option) => (mask & option.bit) === option.bit);
  const query = search.trim().toLowerCase();
  const visible = query
    ? options.filter((option) => option.name.toLowerCase().includes(query))
    : options;
  const summary = mask === 0
    ? 'None'
    : mask === allBits
      ? 'All'
      : selected.length <= 2
        ? selected.map((option) => option.name).join(', ') || 'None'
        : `${selected.length} selected`;

  return (
    <div className="inspector-field inspector-flags" role="group" aria-label={label}>
      <span className="inspector-label">{label}</span>
      <div className="inspector-flags-picker" ref={rootRef}>
        <button
          type="button"
          className="inspector-flags-summary"
          aria-haspopup="listbox"
          aria-expanded={open}
          aria-label={label}
          disabled={readOnly}
          onClick={() => setOpen((value) => !value)}
        >
          <span className="inspector-flags-summary-text">{summary}</span>
          <span aria-hidden="true">{open ? '▲' : '▼'}</span>
        </button>
        {open && (
          <div className="inspector-flags-popup" role="listbox" aria-label={`${label} bits`}>
            <div className="inspector-flags-toolbar">
              <input
                type="search"
                className="inspector-flags-search"
                placeholder="Filter…"
                aria-label={`Filter ${label} bits`}
                value={search}
                onChange={(event) => setSearch(event.target.value)}
              />
              <button type="button" aria-label={`${label} set all`} disabled={readOnly} onClick={() => onCommit(String(allBits))}>All</button>
              <button type="button" aria-label={`${label} clear`} disabled={readOnly} onClick={() => onCommit('0')}>None</button>
              <button type="button" aria-label={`${label} invert`} disabled={readOnly} onClick={() => onCommit(String(allBits & ~mask))}>Invert</button>
            </div>
            <div className="inspector-flags-list">
              {visible.map((option) => {
                const checked = (mask & option.bit) === option.bit;
                return (
                  <label key={option.bit} className="inspector-flag-option" title={option.sourceName !== option.name ? option.sourceName : undefined}>
                    <input
                      type="checkbox"
                      aria-label={`${label} ${option.name}`}
                      checked={checked}
                      disabled={readOnly}
                      onChange={() => {
                        const next = checked ? mask & ~option.bit : mask | option.bit;
                        onCommit(String(next));
                      }}
                    />
                    <span>{option.name}</span>
                  </label>
                );
              })}
              {visible.length === 0 && <span className="inspector-flags-empty">No matching bits</span>}
            </div>
          </div>
        )}
      </div>
    </div>
  );
}

function InspectorField({ typeName, field, value, entities, disabled, onCommit, assetKeys, stateChoices, siblingValues, categoryNames }) {
  const current = value || {};
  const label = current.displayName || field.displayName || field.name;
  const rawValue = String(current.value ?? '');
  const readOnly = Boolean(disabled || current.readOnly || field.readOnly || field.layout?.readOnly);
  const hintId = `inspector-hint-${typeName}-${field.name}`;
  const constraints = field.constraints || {};
  const allowedValues = Array.isArray(current.allowedValues)
    ? current.allowedValues
    : Array.isArray(field.allowedValues) ? field.allowedValues : [];
  const vectorLabels = Array.isArray(field.widgetOptions?.vectorLabels)
    ? field.widgetOptions.vectorLabels
    : [];
  const [draft, setDraft] = useState(rawValue);
  const editableItems = Array.isArray(current.items);
  const joinedItems = editableItems ? current.items.join(', ') : null;

  // Vector fields (vector2/vector3) round-trip as a single 'x,y' token but are
  // edited per component. vecEditingRef keeps backend replies from stomping the
  // per-axis drafts while the user is typing in one of the axis inputs.
  const vectorAxes = ['X', 'Y', 'Z', 'W'];
  const vectorArity =
    field.kind === 'vector2' ? 2
      : field.kind === 'vector3' ? 3
        : field.kind === 'vector4' ? 4
          : 0;
  const parseVectorParts = (token) => {
    const parts = String(token ?? '').split(',').map((part) => part.trim());
    const result = [];
    for (let index = 0; index < vectorArity; index += 1) {
      const numeric = Number(parts[index]);
      result.push(parts[index] !== '' && Number.isFinite(numeric) ? String(numeric) : '0');
    }
    return result;
  };
  const [vecDrafts, setVecDrafts] = useState(() => parseVectorParts(rawValue));
  const vecEditingRef = useRef(false);
  // ColorPicker fields are Vector4 'r,g,b,a' tokens in the 0-1 range; the
  // swatch edits RGB in one streamed commit like the slider drag path.
  const toHexByte = (token) => {
    const numeric = Number(token);
    if (!Number.isFinite(numeric)) return 0;
    return Math.min(255, Math.max(0, Math.round(numeric * 255)));
  };
  const hexFromDrafts = (drafts) => `#${drafts
    .slice(0, 3)
    .map((token) => toHexByte(token).toString(16).padStart(2, '0'))
    .join('')}`;
  const commitColorDrafts = (nextDrafts) => {
    setVecDrafts(nextDrafts);
    const joined = nextDrafts.join(',');
    if (joined === parseVectorParts(rawValue).join(',')) return;
    commit(joined);
  };
  useEffect(() => {
    if (!vecEditingRef.current) setVecDrafts(parseVectorParts(rawValue));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rawValue, vectorArity]);

  // Slider drags must not be interrupted by the saving flag or by the rawValue
  // echo of an in-flight property.set: sliderEditingRef marks an active drag so
  // the draft keeps following the pointer until pointerup commits once.
  const sliderEditingRef = useRef(false);
  const dialRef = useRef(null);
  const dialDraggingRef = useRef(false);

  const angleInRadians = field.widget === 'angle' && field.widgetOptions?.radians === true;
  const displayAngle = (token) => {
    const numeric = Number(token);
    if (token === '' || !Number.isFinite(numeric)) return String(token ?? '');
    if (!angleInRadians) return String(token);
    return String(Number((numeric * 180 / Math.PI).toFixed(4)));
  };
  const [angleDraft, setAngleDraft] = useState(displayAngle(rawValue));

  useEffect(() => {
    if (sliderEditingRef.current) return;
    setDraft(rawValue);
  }, [rawValue]);

  useEffect(() => {
    setAngleDraft(displayAngle(rawValue));
  }, [rawValue, angleInRadians]);

  // Collection fields edit a joined token; the list itself is the change signal.
  useEffect(() => {
    if (joinedItems !== null) setDraft(joinedItems);
  }, [joinedItems]);

  // [AnimTreeComponent] DefaultTrigger: trigger names parsed from the
  // transitions of the tree selected in the sibling AnimTreePath field
  // (animtree.open re-parses the file per path, so the suggestions cascade on
  // path change). With no path, an unparseable file, or zero parsed triggers
  // the field renders as plain free text — free text always commits.
  const triggerListId = `inspector-animtree-triggers-${typeName}`;
  const animTreePathValue = String(siblingValues?.AnimTreePath?.value ?? '').trim();
  const [triggerChoices, setTriggerChoices] = useState([]);
  useEffect(() => {
    if (field.kind !== 'string' || field.name !== 'DefaultTrigger') return undefined;
    if (!animTreePathValue) {
      setTriggerChoices([]);
      return undefined;
    }

    let active = true;
    sendCommand('animtree.open', { path: animTreePathValue })
      .then((dto) => {
        if (!active) return;
        const transitions = dto?.tree?.transitions;
        setTriggerChoices([...new Set(
          (Array.isArray(transitions) ? transitions : [])
            .map((transition) => String(transition?.trigger ?? '').trim())
            .filter(Boolean),
        )]);
      })
      .catch(() => {
        if (active) setTriggerChoices([]);
      });
    return () => { active = false; };
  }, [field.kind, field.name, animTreePathValue]);

  const commit = (nextValue) => {
    if (!readOnly) onCommit(typeName, field, nextValue);
  };

  const commitDraft = () => {
    if (draft === rawValue) return;
    commit(draft);
  };

  const commitAngle = () => {
    const degrees = Number(angleDraft);
    if (!Number.isFinite(degrees)) return;
    const radians = angleInRadians ? degrees * Math.PI / 180 : degrees;
    commit(String(Number(radians.toFixed(6))));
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

  if (field.kind === 'boolean' && field.widget === 'toggleButton') {
    const checked = rawValue.toLowerCase() === 'true';
    return (
      <div className="inspector-field inspector-toggle-field">
        <span className="inspector-label">{label}</span>
        <button
          type="button"
          className={`inspector-toggle-button${checked ? ' is-on' : ''}`}
          aria-label={label}
          aria-pressed={checked}
          disabled={readOnly}
          onClick={() => commit(String(!checked))}
        >
          {checked ? 'ON' : 'OFF'}
        </button>
      </div>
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

  if (field.kind === 'enum' && field.widget === 'enumButtons' && allowedValues.length > 0) {
    return (
      <div className="inspector-field inspector-enumbuttons" role="group" aria-label={label}>
        <span className="inspector-label">{label}</span>
        <div className="inspector-enumbuttons-row">
          {allowedValues.map((name) => (
            <button
              type="button"
              key={name}
              className={rawValue === name ? 'is-active' : ''}
              aria-label={`${label} ${name}`}
              aria-pressed={rawValue === name}
              disabled={readOnly}
              onClick={() => commit(name)}
            >
              {name}
            </button>
          ))}
        </div>
      </div>
    );
  }

  if (field.kind === 'enum' && field.widget === 'flagsMask' && allowedValues.length > 0) {
    const flagBits = Array.isArray(field.allowedValueFlags) ? field.allowedValueFlags : null;
    const mask = Number.parseInt(rawValue, 10) || 0;
    const names = Array.isArray(categoryNames) ? categoryNames : [];
    const options = allowedValues
      .map((name, index) => ({
        sourceName: name,
        bit: flagBits && flagBits.length > index ? Number(flagBits[index]) : (index === 0 ? 0 : (1 << (index - 1))),
      }))
      // Composite named combinations (for example "All") are not individual bits.
      .filter((option) => option.bit === 0 || (option.bit & (option.bit - 1)) === 0)
      .filter((option) => option.bit !== 0)
      .map((option) => {
        // Project-manifest display names apply to the CatN bits; anything else
        // (custom enum members) keeps its declared name.
        const match = /^Cat(\d+)$/.exec(option.sourceName);
        const named = match ? names[Number(match[1]) - 1] : '';
        return {
          ...option,
          name: typeof named === 'string' && named.trim() ? named.trim() : option.sourceName,
        };
      });

    return (
      <FlagsMaskPicker
        label={label}
        mask={mask}
        options={options}
        readOnly={readOnly}
        onCommit={commit}
      />
    );
  }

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

  if (field.kind === 'gameObject' || field.widget === 'entityRef') {
    const requiredComponentType = field.references?.entityComponentType;
    const options = entities.filter((entity) => entityMatchesReference(entity, requiredComponentType));
    return (
      <label className="inspector-field inspector-entityref">
        <span className="inspector-label">{label}</span>
        <select
          aria-label={label}
          value={rawValue}
          disabled={readOnly}
          onChange={(event) => commit(event.target.value)}
        >
          <option value="">None</option>
          {options.map((entity) => (
            <option key={entity.id} value={entity.id}>{entityLabel(entity)}</option>
          ))}
        </select>
      </label>
    );
  }

  if (field.kind === 'number' && field.widget === 'angle') {
    return (
      <label className="inspector-field inspector-angle">
        <span className="inspector-label">{label}</span>
        <input
          type="number"
          aria-label={label}
          value={angleDraft}
          readOnly={readOnly}
          disabled={readOnly}
          onChange={(event) => setAngleDraft(event.target.value)}
          onKeyDown={(event) => {
            if (event.key !== 'Enter') return;
            event.preventDefault();
            commitAngle();
          }}
          onBlur={commitAngle}
        />
        <span className="inspector-hint">Degrees{angleInRadians ? ' (stored as radians)' : ''}</span>
      </label>
    );
  }

  // Radial ([Radial(min, max, step)]): a draggable 270° dial mirroring the
  // committed value; commits stream like the slider drag path.
  if (field.kind === 'number' && field.widget === 'radial') {
    const hasRadialRange = constraints.min !== undefined && constraints.min !== null &&
      constraints.max !== undefined && constraints.max !== null;
    const radialMin = hasRadialRange ? Number(constraints.min) : 0;
    const radialMax = hasRadialRange ? Number(constraints.max) : 1;
    const radialSpan = radialMax - radialMin || 1;
    const radialStep = Number(constraints.step) > 0 ? Number(constraints.step) : 0;
    const radialDecimals = constraints.precision !== undefined && constraints.precision !== null
      ? Number(constraints.precision)
      : (String(constraints.step ?? '').split('.')[1] || '').length;
    const radialLocked = Boolean(current.readOnly || field.readOnly || field.layout?.readOnly);

    const clampRadial = (input) => {
      const numeric = Number(input);
      if (!Number.isFinite(numeric)) return null;
      return Math.min(Math.max(numeric, radialMin), radialMax);
    };
    const commitRadialValue = (value) => {
      if (radialLocked) return;
      onCommit(typeName, field, radialDecimals > 0 ? Number(value.toFixed(radialDecimals)).toString() : String(value));
    };
    const commitRadial = () => {
      const clamped = clampRadial(draft);
      if (clamped === null) return;
      commitRadialValue(clamped);
    };

    const DIAL_CENTER = 40;
    const DIAL_RADIUS = 30;
    const DIAL_START = 135; // degrees, SVG y-down; the 90° gap sits at the bottom
    const DIAL_SWEEP = 270;
    const polar = (radius, degrees) => {
      const radians = (degrees * Math.PI) / 180;
      return [
        DIAL_CENTER + radius * Math.cos(radians),
        DIAL_CENTER + radius * Math.sin(radians),
      ];
    };
    const [trackStartX, trackStartY] = polar(DIAL_RADIUS, DIAL_START);
    const [trackEndX, trackEndY] = polar(DIAL_RADIUS, DIAL_START + DIAL_SWEEP);
    const fraction = Math.min(1, Math.max(0, ((clampRadial(draft) ?? radialMin) - radialMin) / radialSpan));
    const valueAngle = DIAL_START + fraction * DIAL_SWEEP;
    const [valueEndX, valueEndY] = polar(DIAL_RADIUS, valueAngle);
    const [knobX, knobY] = polar(DIAL_RADIUS - 8, valueAngle);
    const trackPath = `M ${trackStartX} ${trackStartY} A ${DIAL_RADIUS} ${DIAL_RADIUS} 0 1 1 ${trackEndX} ${trackEndY}`;
    const valuePath = fraction > 0
      ? `M ${trackStartX} ${trackStartY} A ${DIAL_RADIUS} ${DIAL_RADIUS} 0 ${valueAngle - DIAL_START > 180 ? 1 : 0} 1 ${valueEndX} ${valueEndY}`
      : '';
    const setRadialFromPointer = (event) => {
      const rect = dialRef.current?.getBoundingClientRect();
      if (!rect || radialLocked) return;
      const dx = event.clientX - (rect.left + rect.width / 2);
      const dy = event.clientY - (rect.top + rect.height / 2);
      let degrees = (Math.atan2(dy, dx) * 180) / Math.PI;
      degrees = (degrees + 360) % 360;
      // Dead zone (46°..134°): snap to the nearer sweep end.
      let dialFraction;
      if (degrees > 45 && degrees < 135) {
        dialFraction = degrees < 90 ? 1 : 0;
      } else {
        dialFraction = ((degrees - DIAL_START) + 360) % 360 / DIAL_SWEEP;
      }
      let value = radialMin + dialFraction * radialSpan;
      if (radialStep > 0) value = Math.round(value / radialStep) * radialStep;
      value = Math.min(Math.max(value, radialMin), radialMax);
      // Snap to the display precision before showing or committing: the step
      // arithmetic runs in doubles (step arrives as 0.009999... for a C#
      // float 0.01f) and leaves artifacts like 0.15999999642372132.
      if (radialDecimals > 0) value = Number(value.toFixed(radialDecimals));
      setDraft(String(value));
      commitRadialValue(value);
    };

    // The dial text and the input must not surface double artifacts either:
    // render the draft through the same precision the commit uses.
    const formatRadial = (token) => {
      const numeric = Number(token);
      if (!Number.isFinite(numeric)) return String(token ?? '');
      return radialDecimals > 0 ? numeric.toFixed(radialDecimals) : String(numeric);
    };

    return (
      <label className="inspector-field inspector-radial">
        <span className="inspector-label">{label}</span>
        <div className="inspector-radial-row">
          <svg
            ref={dialRef}
            viewBox="0 0 80 80"
            width={64}
            height={64}
            aria-label={`${label} radial dial`}
            style={{ touchAction: 'none', cursor: radialLocked ? 'default' : 'pointer' }}
            onPointerDown={(event) => {
              event.preventDefault();
              dialDraggingRef.current = true;
              setRadialFromPointer(event);
            }}
            onPointerMove={(event) => {
              if (dialDraggingRef.current) setRadialFromPointer(event);
            }}
            onPointerUp={() => {
              dialDraggingRef.current = false;
            }}
            onPointerCancel={() => {
              dialDraggingRef.current = false;
            }}
            onPointerLeave={() => {
              dialDraggingRef.current = false;
            }}
          >
            <path d={trackPath} fill="none" strokeWidth={6} strokeLinecap="round" style={{ stroke: 'var(--border-subtle)' }} />
            {valuePath && <path d={valuePath} fill="none" strokeWidth={6} strokeLinecap="round" style={{ stroke: 'var(--neon-cyan)' }} />}
            <circle
              cx={knobX}
              cy={knobY}
              r={5}
              style={{ fill: radialLocked ? 'var(--t2d-text-muted)' : 'var(--neon-cyan)', stroke: 'var(--bg-input)' }}
            />
            <text
              x={DIAL_CENTER}
              y={DIAL_CENTER + 4}
              textAnchor="middle"
              fontSize={11}
              style={{ fill: 'var(--t2d-text-primary)' }}
            >
              {formatRadial(clampRadial(draft) ?? radialMin)}
            </text>
          </svg>
          <input
            type="number"
            aria-label={label}
            min={hasRadialRange ? constraints.min : undefined}
            max={hasRadialRange ? constraints.max : undefined}
            step={constraints.step ?? 'any'}
            value={draft}
            readOnly={readOnly}
            disabled={readOnly}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key !== 'Enter') return;
              event.preventDefault();
              commitRadial();
            }}
            onBlur={commitRadial}
          />
          {constraints.unit ? <span className="inspector-unit">{constraints.unit}</span> : null}
        </div>
      </label>
    );
  }

  const hasSliderRange = constraints.min !== undefined && constraints.min !== null &&
    constraints.max !== undefined && constraints.max !== null;
  if (field.kind === 'number' && (field.widget === 'slider' || hasSliderRange)) {
    const clampValue = (input) => {
      const numeric = Number(input);
      if (!Number.isFinite(numeric)) return null;
      let clamped = numeric;
      if (hasSliderRange) clamped = Math.min(Math.max(clamped, Number(constraints.min)), Number(constraints.max));
      return clamped;
    };
    const sliderValue = clampValue(draft) ?? (hasSliderRange ? Number(constraints.min) : 0);
    // `saving` must not lock the thumb: applyValue's round-trip would disable
    // the input mid-drag and kill the native drag gesture after one step.
    const sliderLocked = Boolean(current.readOnly || field.readOnly || field.layout?.readOnly);
    // Same guard as commit(), minus the saving flag: a commit fired from the
    // thumb must not be swallowed by an in-flight property.set round-trip.
    const commitSliderValue = (value) => {
      if (sliderLocked) return;
      onCommit(typeName, field, value);
    };
    const commitSlider = () => {
      const clamped = clampValue(draft);
      if (clamped === null) return;
      const normalized = constraints.precision !== undefined && constraints.precision !== null
        ? Number(clamped).toFixed(Number(constraints.precision))
        : String(clamped);
      commitSliderValue(normalized);
    };

    return (
      <label className="inspector-field inspector-slider">
        <span className="inspector-label">{label}</span>
        <div className="inspector-slider-row">
          <input
            type="range"
            aria-label={`${label} slider`}
            min={hasSliderRange ? constraints.min : undefined}
            max={hasSliderRange ? constraints.max : undefined}
            step={constraints.step ?? 'any'}
            value={sliderValue}
            disabled={sliderLocked}
            onChange={(event) => {
              setDraft(event.target.value);
              // Keyboard steps commit immediately; pointer drags only update
              // the draft (sliderEditingRef is set between pointerdown/up).
              if (!sliderEditingRef.current) commitSlider();
            }}
            onPointerDown={() => {
              sliderEditingRef.current = true;
            }}
            onPointerUp={(event) => {
              sliderEditingRef.current = false;
              setDraft(event.target.value);
              commitSlider();
            }}
            onPointerCancel={() => {
              sliderEditingRef.current = false;
            }}
          />
          <input
            type="number"
            aria-label={label}
            min={hasSliderRange ? constraints.min : undefined}
            max={hasSliderRange ? constraints.max : undefined}
            step={constraints.step ?? 'any'}
            value={draft}
            readOnly={readOnly}
            disabled={readOnly}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key !== 'Enter') return;
              event.preventDefault();
              commitSlider();
            }}
            onBlur={commitSlider}
          />
          {constraints.unit ? <span className="inspector-unit">{constraints.unit}</span> : null}
        </div>
      </label>
    );
  }

  // String-element collections (List<string>, e.g. StateComponent.States)
  // render as a tag-chip editor; numeric collections keep the joined-token
  // editor below.
  if (field.kind === 'collection' && editableItems &&
      String(current.elementType ?? '') === 'System.String' &&
      !String(current.typeName ?? '').endsWith('[]')) {
    const defaultField = defaultSiblingFor(field.name, siblingValues);
    return (
      <TagChipEditor
        label={label}
        hintId={hintId}
        items={current.items}
        readOnly={readOnly}
        onCommitList={(nextItems) => commit(nextItems.join(','))}
        defaultFieldName={defaultField}
        defaultValue={defaultField
          ? String(siblingValues[defaultField]?.value ?? '')
          : null}
        onCommitSibling={defaultField
          ? (nextDefault) => onCommit(typeName, { name: defaultField, kind: 'string' }, nextDefault)
          : null}
      />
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

  // [Curve] fields: a string asset key plus an inline preview link into the
  // CurveEditor tool; the picker datalist comes from the generic string branch
  // below via assetListIdForField.
  if (field.widget === 'curve' && field.kind === 'string') {
    const openCurveEditor = () => {
      sendCommand('tools.open', { id: 'curve-editor' }).catch(() => {});
    };
    return (
      <label className="inspector-field inspector-curve">
        <span className="inspector-label">{label}</span>
        <span className="inspector-curve-row" style={{ display: 'flex', gap: 6 }}>
          <input
            type="text"
            aria-label={label}
            list="inspector-curve-keys"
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
          <button
            type="button"
            aria-label={`Open ${label} in CurveEditor`}
            onClick={openCurveEditor}
          >
            Edit
          </button>
        </span>
        <datalist id="inspector-curve-keys">
          {(Array.isArray(assetKeys?.curves) ? assetKeys.curves : []).map((key) => (
            <option key={key} value={key} />
          ))}
        </datalist>
        <CurvePreview path={draft} />
        <span className="inspector-hint" id={hintId}>
          .curve asset key; Edit opens the curve in the CurveEditor tool.
        </span>
      </label>
    );
  }

  // [Timeline] fields: a string asset key plus an Edit link into the
  // TimelineEditor tool; the picker datalist comes from the generic string
  // branch below via assetListIdForField.
  if (field.widget === 'timeline' && field.kind === 'string') {
    const openTimelineEditor = () => {
      sendCommand('tools.open', { id: 'timeline-editor' }).catch(() => {});
    };
    return (
      <label className="inspector-field inspector-timeline">
        <span className="inspector-label">{label}</span>
        <span className="inspector-timeline-row" style={{ display: 'flex', gap: 6 }}>
          <input
            type="text"
            aria-label={label}
            list="inspector-timeline-keys"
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
          <button
            type="button"
            aria-label={`Open ${label} in TimelineEditor`}
            onClick={openTimelineEditor}
          >
            Edit
          </button>
        </span>
        <datalist id="inspector-timeline-keys">
          {(Array.isArray(assetKeys?.timelines) ? assetKeys.timelines : []).map((key) => (
            <option key={key} value={key} />
          ))}
        </datalist>
        <span className="inspector-hint" id={hintId}>
          .timeline asset key; Edit opens the timeline in the TimelineEditor tool.
        </span>
      </label>
    );
  }

  // [NoiseGraph]/[Graph] fields: a string asset key; noise keys get an Edit
  // link into the NoiseEditor tool, generic graph keys are plain text fields
  // (the standalone GraphEditor tool was removed). The picker datalist comes
  // from the generic string branch below via assetListIdForField.
  if (field.widget === 'graph' && field.kind === 'string') {
    const assetListId = assetListIdForField(field);
    const isNoise = assetListId === 'inspector-noise-keys';
    const openNoiseEditor = () => {
      sendCommand('tools.open', { id: 'noise-editor' }).catch(() => {});
    };
    return (
      <label className="inspector-field inspector-graph">
        <span className="inspector-label">{label}</span>
        <span className="inspector-graph-row" style={{ display: 'flex', gap: 6 }}>
          <input
            type="text"
            aria-label={label}
            list={isNoise ? 'inspector-noise-keys' : 'inspector-graph-keys'}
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
          {isNoise && (
            <button
              type="button"
              aria-label={`Open ${label} in NoiseEditor`}
              onClick={openNoiseEditor}
            >
              Edit
            </button>
          )}
        </span>
        <datalist id="inspector-graph-keys">
          {(Array.isArray(assetKeys?.graphs) ? assetKeys.graphs : []).map((key) => (
            <option key={key} value={key} />
          ))}
        </datalist>
        <datalist id="inspector-noise-keys">
          {(Array.isArray(assetKeys?.noises) ? assetKeys.noises : []).map((key) => (
            <option key={key} value={key} />
          ))}
        </datalist>
        <span className="inspector-hint" id={hintId}>
          {isNoise
            ? '.noise asset key; Edit opens the graph in the NoiseEditor tool.'
            : '.graph asset key.'}
        </span>
      </label>
    );
  }

  // [AnimTreeComponent] DefaultTrigger: a combobox over the trigger names
  // parsed from the tree selected in the sibling AnimTreePath field. The
  // input always shows the raw token, so a trigger the file doesn't declare
  // (or free text) still commits; with no path or no parsed triggers there is
  // no datalist at all and the field is a plain text input.
  if (field.kind === 'string' && field.name === 'DefaultTrigger') {
    const showTriggerList = animTreePathValue.length > 0 && triggerChoices.length > 0;
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="text"
          aria-label={label}
          aria-describedby={hintId}
          list={showTriggerList ? triggerListId : undefined}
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
        {showTriggerList && (
          <datalist id={triggerListId}>
            {triggerChoices.map((name) => (
              <option key={name} value={name} />
            ))}
          </datalist>
        )}
        <span className="inspector-hint" id={hintId}>
          Trigger name from the selected tree's transitions; pick one or type any name. Empty does nothing.
        </span>
      </label>
    );
  }

  // [PlayerControllerComponent] Action and state-binding fields: comboboxes
  // over the names declared in the project's single input action map
  // (PLAYER_ACTION_FIELDS, cached per scene refresh in assetKeys.inputActions)
  // and over the same object's registered StateComponent states
  // (PLAYER_STATE_FIELDS, fed by the already-loaded cards). The input always
  // shows the raw token — a name the source doesn't declare (or free text)
  // still commits; with no choices there is no datalist at all and the field
  // is a plain text input.
  const nameChoices = field.kind !== 'string'
    ? null
    : PLAYER_ACTION_FIELDS.has(field.name)
      ? (Array.isArray(assetKeys?.inputActions) ? assetKeys.inputActions : [])
      : PLAYER_STATE_FIELDS.has(field.name)
        ? (Array.isArray(stateChoices) ? stateChoices : [])
        : null;
  if (nameChoices) {
    const nameListId = `inspector-name-choices-${field.name}`;
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="text"
          aria-label={label}
          aria-describedby={hintId}
          list={nameChoices.length > 0 ? nameListId : undefined}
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
        {nameChoices.length > 0 && (
          <datalist id={nameListId}>
            {nameChoices.map((choice) => (
              <option key={choice} value={choice} />
            ))}
          </datalist>
        )}
        <span className="inspector-hint" id={hintId}>
          {PLAYER_ACTION_FIELDS.has(field.name)
            ? 'Action name from the project\'s input action map; pick one or type any name. Empty does nothing.'
            : 'State name from this object\'s StateComponent; pick one or type any name. Empty disables the binding.'}
        </span>
      </label>
    );
  }

  // 'Default<State>' fields (StateComponent.DefaultState): a combobox over the
  // sibling string-collection's live items, so the choices follow chip adds,
  // removals, and renames without a reload. The input always shows the raw
  // token — a stale default (not currently in the list) still displays, and
  // free text works when the collection is empty.
  const defaultSourceName = defaultChoiceSourceFor(field.name, siblingValues);
  if (field.kind === 'string' && defaultSourceName) {
    const choices = siblingValues[defaultSourceName].items;
    const choiceListId = `inspector-${typeName}-${field.name}-choices`;
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        <input
          type="text"
          aria-label={label}
          aria-describedby={hintId}
          list={choices.length > 0 ? choiceListId : undefined}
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
        {choices.length > 0 && (
          <datalist id={choiceListId}>
            {choices.map((choice) => (
              <option key={choice} value={choice} />
            ))}
          </datalist>
        )}
        <span className="inspector-hint" id={hintId}>
          {`Pick from ${defaultSourceName} or type a name; empty does nothing.`}
        </span>
      </label>
    );
  }

  const assetListId = assetListIdForField(field);
  if (field.kind === 'string' && assetListId) {
    const keys = assetListId === 'inspector-audio-keys'
      ? assetKeys?.audio
      : assetListId === 'inspector-bus-keys'
        ? assetKeys?.buses
        : assetListId === 'inspector-texture-keys'
          ? assetKeys?.texture
          : assetListId === 'inspector-curve-keys'
            ? assetKeys?.curves
            : assetListId === 'inspector-timeline-keys'
              ? assetKeys?.timelines
              : assetListId === 'inspector-noise-keys'
                ? assetKeys?.noises
                : assetListId === 'inspector-graph-keys'
                  ? assetKeys?.graphs
                  : assetListId === 'inspector-animtree-keys'
                    ? assetKeys?.animtrees
                    : assetListId === 'inspector-effect-keys'
                      ? assetKeys?.effects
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
          {assetListId === 'inspector-bus-keys'
            ? 'Mixer bus name; pick from the project mixer or type one (unknown/empty = Master).'
            : 'Asset key without extension; pick from discovered assets or type one.'}
        </span>
      </label>
    );
  }

  if (vectorArity > 0) {
    const commitVector = () => {
      const joined = vecDrafts.join(',');
      if (joined === parseVectorParts(rawValue).join(',')) return;
      commit(joined);
    };
    return (
      <label className="inspector-field">
        <span className="inspector-label">{label}</span>
        {field.widget === 'colorPicker' && (
          <input
            type="color"
            aria-label={`${label} color`}
            value={hexFromDrafts(vecDrafts)}
            disabled={readOnly}
            onChange={(event) => {
              const text = event.target.value.slice(1);
              commitColorDrafts([
                String(Number((Number.parseInt(text.slice(0, 2), 16) / 255).toFixed(4))),
                String(Number((Number.parseInt(text.slice(2, 4), 16) / 255).toFixed(4))),
                String(Number((Number.parseInt(text.slice(4, 6), 16) / 255).toFixed(4))),
                vecDrafts[3],
              ]);
            }}
          />
        )}
        <span className="inspector-vector-row">
          {vecDrafts.map((part, index) => (
            <span key={`${field.name}-${vectorAxes[index]}`} className="inspector-vector-part">
              <span className="inspector-vector-axis" aria-hidden="true">{vectorAxes[index]}</span>
              <input
                type="number"
                aria-label={`${label} ${vectorAxes[index]}`}
                step="any"
                value={part}
                readOnly={readOnly}
                disabled={readOnly}
                onFocus={() => {
                  vecEditingRef.current = true;
                }}
                onChange={(event) => {
                  const next = event.target.value;
                  setVecDrafts((prev) => prev.map((value, partIndex) => (partIndex === index ? next : value)));
                }}
                onKeyDown={(event) => {
                  if (event.key !== 'Enter') return;
                  event.preventDefault();
                  commitVector();
                }}
                onBlur={() => {
                  vecEditingRef.current = false;
                  commitVector();
                }}
              />
            </span>
          ))}
        </span>
        {vectorLabels.length > 0 && (
          <span className="inspector-vector-labels" aria-hidden="true">
            {vectorLabels.map((text, index) => <span key={`${text}-${index}`}>{text}</span>)}
          </span>
        )}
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
      {field.kind === 'number' && constraints.unit
        ? <span className="inspector-unit">{constraints.unit}</span>
        : null}
    </label>
  );
}

export default function InspectorTool() {
  const [hierarchy, setHierarchy] = useState(null);
  const [cards, setCards] = useState([]);
  const [entityCard, setEntityCard] = useState(null);
  const [componentTypes, setComponentTypes] = useState([]);
  const [pendingComponentType, setPendingComponentType] = useState('');
  const [nameDraft, setNameDraft] = useState('');
  const [expanded, setExpanded] = useState({});
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [saving, setSaving] = useState(false);
  const [assetKeys, setAssetKeys] = useState(null);
  // Bumped by ProjectFilesChanged so a mixer-tool save (mixer.save emits it)
  // re-fetches audio.buses and the AudioComponent.Bus suggestions pick up new
  // buses without a scene reload; the main asset-keys effect only re-runs per
  // scene (see below).
  const [busRevision, setBusRevision] = useState(0);
  // Optional collision category display names from the project manifest
  // (physics.categoryNames): bit index 0 names Cat1 ... 30 names Cat31.
  const [categoryNames, setCategoryNames] = useState(null);
  // Bumped when ProjectSettingsChanged lands so the next render re-reads the
  // manifest instead of showing stale names after a settings save.
  const [categoryNamesReload, setCategoryNamesReload] = useState(0);
  const mountedRef = useRef(true);
  const transformRefreshTimerRef = useRef(null);
  const lastTransformPatchAtRef = useRef(0);
  const transformPatchSeqRef = useRef(0);
  const requestRef = useRef(0);
  const cardsRef = useRef([]);
  const hierarchyRef = useRef(null);
  // Shader Parameters (P3): stored parameter names shadowing the legacy
  // Color/Strength fields, comma-joined ('' = none). The section reports the
  // names; the generic ShaderComponent fields hide when shadowed (legacy
  // fields stay serialized — only the display hides).
  const [shaderParamShadow, setShaderParamShadow] = useState('');
  // Component card sort mode; module-backed so the choice survives remounts.
  const [cardSortMode, setCardSortModeState] = useState(sessionCardSortMode);
  const setCardSortMode = useCallback((mode) => {
    sessionCardSortMode = mode;
    setCardSortModeState(mode);
  }, []);
  // Attach order for the selected entity's components (backend-tracked order
  // the components were added; absent for entities the session never mutated —
  // the DTO then mirrors componentTypeNames' source order).
  const [attachOrder, setAttachOrder] = useState([]);
  const handleShaderParamShadowNames = useCallback((names) => {
    const joined = (names || []).join(',');
    setShaderParamShadow((current) => (current === joined ? current : joined));
  }, []);

  useEffect(() => {
    cardsRef.current = cards;
  }, [cards]);

  useEffect(() => {
    hierarchyRef.current = hierarchy;
  }, [hierarchy]);

  // Discovered asset keys for the asset pickers (audio, mixer buses, texture,
  // curve, timeline, graph, noise, effect, animtree), plus the project input
  // action map's names for the PlayerController action comboboxes. Reloaded per
  // scene so a different project's assets never leak in; failures leave the
  // previous lists (the fields stay free-text).
  useEffect(() => {
    let active = true;
    Promise.all([
      sendCommand('assets.keys', { assetType: 'audio' }).catch(() => null),
      // Project mixer bus names for the AudioComponent.Bus suggestions; Master
      // is always valid even when the project has no mixer asset.
      sendCommand('audio.buses', {}).catch(() => null),
      sendCommand('assets.keys', { assetType: 'texture' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'curve' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'timeline' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'graph' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'noise' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'effect' }).catch(() => null),
      sendCommand('assets.keys', { assetType: 'animtree' }).catch(() => null),
      sendCommand('spritesheet.keys').catch(() => null),
      // Project input action names for the PlayerController action comboboxes;
      // one fetch per scene refresh, never per keystroke or per field.
      sendCommand('input.actions.list').catch(() => null),
    ]).then(([audio, buses, texture, curves, timelines, graphs, noises, effects, animtrees, sheets, inputActions]) => {
      if (!active) return;
      setAssetKeys({
        audio: Array.isArray(audio?.keys) ? audio.keys : [],
        buses: Array.isArray(buses?.buses) ? buses.buses : [],
        texture: Array.isArray(texture?.keys) ? texture.keys : [],
        curves: Array.isArray(curves?.keys) ? curves.keys : [],
        timelines: Array.isArray(timelines?.keys) ? timelines.keys : [],
        graphs: Array.isArray(graphs?.keys) ? graphs.keys : [],
        noises: Array.isArray(noises?.keys) ? noises.keys : [],
        effects: Array.isArray(effects?.keys) ? effects.keys : [],
        animtrees: Array.isArray(animtrees?.keys) ? animtrees.keys : [],
        sheets: Array.isArray(sheets?.keys) ? sheets.keys : [],
        inputActions: Array.isArray(inputActions?.actions)
          ? inputActions.actions
            .map((action) => String(action?.name ?? '').trim())
            .filter(Boolean)
          : [],
      });
    });
    return () => { active = false; };
  }, [hierarchy?.scenePath]);

  // Mixer bus names stay fresh across saves: ProjectFilesChanged (emitted by
  // mixer.save, and by tools that write audio files) bumps busRevision, which
  // re-runs only the cheap audio.buses fetch — not the full asset-keys batch,
  // which is reserved for scene refreshes. Merges into the existing assetKeys
  // so the other pickers never reset; failures leave the previous list (the
  // Bus field stays free-text). Revision 0 skips: the scene effect above
  // already fetched on mount.
  useEffect(() => subscribe((envelope) => {
    if (envelope?.name !== 'ProjectFilesChanged') return;
    setBusRevision((revision) => revision + 1);
  }), []);

  useEffect(() => {
    if (busRevision === 0) return undefined;
    let active = true;
    sendCommand('audio.buses', {}).then((buses) => {
      if (!active) return;
      if (!Array.isArray(buses?.buses)) return;
      setAssetKeys((current) => (current ? { ...current, buses: buses.buses } : current));
    }).catch(() => {});
    return () => { active = false; };
  }, [busRevision]);

  // Optional collision category display names (physics.categoryNames in the
  // project manifest): one fetch per scene refresh, null when the manifest
  // carries no names so every bit falls back to its CatN enum name.
  useEffect(() => {
    let active = true;
    sendCommand('project.manifest.get').then((payload) => {
      if (!active) return;
      const names = payload?.physics?.categoryNames;
      setCategoryNames(Array.isArray(names) ? names : null);
    }).catch(() => {
      if (active) setCategoryNames(null);
    });
    return () => { active = false; };
  }, [hierarchy?.scenePath, categoryNamesReload]);

  // The entity card is schema-driven from GameObject itself; property commands
  // resolve the entity as the target when componentTypeName is GameObject.
  const loadEntityCard = useCallback(async (selectedId) => {
    try {
      const schema = await sendCommand('property.describe', { typeName: GAMEOBJECT_TYPE_NAME });
      const fields = Array.isArray(schema?.fields) ? schema.fields : [];
      const values = {};
      for (const field of fields) {
        try {
          values[field.name] = await sendCommand('property.get', {
            entityId: selectedId,
            componentTypeName: GAMEOBJECT_TYPE_NAME,
            propertyName: field.name,
          });
        } catch {
          // Optional entity members stay absent; the card renders the rest.
        }
      }
      return {
        typeName: GAMEOBJECT_TYPE_NAME,
        schema: schema || { displayName: 'GameObject' },
        values,
      };
    } catch {
      return null;
    }
  }, []);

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
    const attachOrderNames = Array.isArray(selected?.componentAttachOrder)
      ? selected.componentAttachOrder.map((name) => String(name))
      : [];

    if (!selectedId || typeNames.length === 0) {
      const entityCardData = selectedId ? await loadEntityCard(selectedId) : null;
      if (mountedRef.current && request === requestRef.current) {
        setEntityCard(entityCardData);
        setCards([]);
        setAttachOrder([]);
      }
      return;
    }

    const [entityCardData, loaded] = await Promise.all([
      loadEntityCard(selectedId),
      Promise.all(typeNames.map(async (typeName) => {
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
      })),
    ]);

    if (mountedRef.current && request === requestRef.current) {
      setEntityCard(entityCardData);
      setCards(loaded);
      setAttachOrder(attachOrderNames);
    }
  }, [loadEntityCard]);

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

      if (envelope?.name === 'ProjectSettingsChanged') {
        // Category display names live in the project manifest; bump the
        // reload counter so the physics.categoryNames fetch re-runs.
        setCategoryNamesReload((value) => value + 1);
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
      setEntityCard((current) => current && current.typeName === typeName
        ? { ...current, values: { ...current.values, [field.name]: updated } }
        : current);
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
  // Component cards in the chosen order (A→Z default, or attach order).
  const sortedCards = sortCards(cards, cardSortMode, attachOrder);
  const selectedTypeAttached = Boolean(pendingComponentType) &&
    attachedTypeNames.some((name) =>
      name === pendingComponentType ||
      (name === shortTypeName(pendingComponentType) && pendingComponentType !== 'TransformComponent'));
  const canAddComponent = Boolean(selectedId && pendingComponentType && !selectedTypeAttached && !busy);
  const entityCardHeader = entityCard?.schema?.fields?.find?.((field) => field.name === 'Name')?.layout?.header || null;
  // Registered state names from the selected entity's StateComponent card,
  // feeding the PlayerControllerComponent state-binding comboboxes. Read from
  // the already-loaded cards — no extra command round-trip; an empty list
  // leaves the binding fields plain free text.
  const stateComponentCard = cards.find((card) => shortTypeName(card.typeName) === 'StateComponent');
  const stateChoices = Array.isArray(stateComponentCard?.values?.States?.items)
    ? stateComponentCard.values.States.items
    : [];

  const renderFieldBlock = (typeName, field, values) => (
    <div className="inspector-field-block" key={`${typeName}|${field.name}`}>
      {field.layout?.header && <div className="inspector-divider">{field.layout.header}</div>}
      {(field.layout?.helpBoxes || []).map((box, index) => (
        <div
          key={`${field.name}-help-${index}`}
          className={`inspector-helpbox inspector-helpbox-${box.severity || 'info'}`}
          role="note"
        >
          {box.message}
        </div>
      ))}
      <InspectorField
        typeName={typeName}
        field={field}
        value={values?.[field.name]}
        entities={entities}
        disabled={saving}
        onCommit={applyValue}
        assetKeys={assetKeys}
        stateChoices={stateChoices}
        siblingValues={values}
        categoryNames={categoryNames}
      />
    </div>
  );

  const renderFieldBlocks = (typeName, fields, values) => buildFieldBlocks(fields, values).map((block) => {
    if (block.kind === 'field') {
      return renderFieldBlock(typeName, block.field, values);
    }

    const groupKey = `${selectedId}|${typeName}|${block.group}`;
    const groupExpanded = expanded[groupKey] ?? (block.groupExpanded !== false);
    return (
      <section className="inspector-foldout" key={`${typeName}|group|${block.group}`}>
        <button
          type="button"
          className="inspector-foldout-header"
          aria-expanded={groupExpanded}
          onClick={() => setExpanded((current) => ({ ...current, [groupKey]: !groupExpanded }))}
        >
          <span className="inspector-card-glyph" aria-hidden="true">{groupExpanded ? '▼' : '►'}</span>
          <span>{block.group}</span>
        </button>
        {groupExpanded && (
          <div className="inspector-foldout-body">
            {block.fields.map((field) => renderFieldBlock(typeName, field, values))}
          </div>
        )}
      </section>
    );
  });

  useEffect(() => {
    setNameDraft(selectedEntity?.name ?? '');
  }, [selectedEntity?.id, selectedEntity?.name]);

  // Parameter names shadowing legacy fields are per-selection state.
  useEffect(() => {
    setShaderParamShadow('');
  }, [selectedEntity?.id]);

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

      {cards.length > 1 && (
        <div className="inspector-sort" role="group" aria-label="Component card order">
          {CARD_SORT_MODES.map((mode) => (
            <button
              key={mode.id}
              type="button"
              className={`inspector-sort-option${cardSortMode === mode.id ? ' active' : ''}`}
              aria-pressed={cardSortMode === mode.id}
              title={mode.title}
              onClick={() => setCardSortMode(mode.id)}
            >
              {mode.label}
            </button>
          ))}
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
              {entityCardHeader && <div className="inspector-divider">{entityCardHeader}</div>}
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
              {entityCard ? (
                renderFieldBlocks(
                  entityCard.typeName,
                  (Array.isArray(entityCard.schema?.fields) ? entityCard.schema.fields : [])
                    .filter((field) => field.name !== 'Name'),
                  entityCard.values,
                )
              ) : (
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
              )}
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
        {sortedCards.map((card) => {
          const key = `${selectedId}|${card.typeName}`;
          const isExpanded = expanded[key] !== false;
          const fields = Array.isArray(card.schema?.fields) ? card.schema.fields : [];
          const isAudioCard = String(card.typeName || '').endsWith('AudioComponent');
          const audioSoundPath = isAudioCard
            ? String(card.values?.SoundPath?.value ?? '').trim()
            : '';
          // ShaderComponent (P3): the dedicated Shader Parameters section owns
          // the typed Parameters list; the generic card renders the rest, with
          // legacy Color/Strength hidden while a same-named parameter exists.
          const isShaderCard = /(^|\.)ShaderComponent$/.test(String(card.typeName || ''));
          const shadowedLegacyFields = isShaderCard && shaderParamShadow
            ? shaderParamShadow.split(',')
            : [];
          const visibleFields = shadowedLegacyFields.length > 0
            ? fields.filter((field) => !shadowedLegacyFields.includes(field.name))
            : fields;
          // NetworkComponent (Networking plan Phase 1): the dedicated network
          // section owns the picklist/ownership/interval fields; the generic
          // reflection-backed field blocks would only partially cover them.
          const isNetworkCard = /(^|\.)NetworkComponent$/.test(String(card.typeName || ''));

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
                  {isNetworkCard && selectedId != null ? (
                    <NetworkComponentSection
                      entityId={String(selectedId)}
                      componentTypes={componentTypes}
                      disabled={saving || busy}
                    />
                  ) : (
                    <>
                      {isShaderCard && selectedId != null && (
                        <ShaderParametersSection
                          entityId={String(selectedId)}
                          typeName={card.typeName}
                          effectKeyHint={String(card.values?.EffectPath?.value ?? '').trim()}
                          textureKeys={Array.isArray(assetKeys?.texture) ? assetKeys.texture : []}
                          disabled={saving || busy}
                          onLegacyShadowNames={handleShaderParamShadowNames}
                        />
                      )}
                      {visibleFields.length === 0 && !card.error ? (
                        <p className="inspector-empty">No editable properties.</p>
                      ) : renderFieldBlocks(card.typeName, visibleFields, card.values)}
                    </>
                  )}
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
