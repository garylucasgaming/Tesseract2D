import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

// ---------------------------------------------------------------------------
// Scene Graph tool (Phase 3): a node canvas projected from the live scene.
// Canvas primitives (view state, pan, wheel zoom, pointer capture) are forked
// from GraphEditorTool.jsx; node cards are scene-shaped instead of graph-asset
// shaped. Phase 1 added the read-only projection + selection sync; Phase 2 added
// field editing through the existing `property.set` write path — expanded rows
// render inspector-style inputs inside a foreignObject, commits patch the row
// from the command response (echo suppression), and play-mode gating stays
// backend-owned exactly like the inspector (CommandDispatcher rejects mutating
// commands while playing; the row surfaces that error inline).
// Phase 3 adds structure mutations, still through the existing scene commands
// only (SceneGraphToolService stays read-only): right-click canvas/node menus
// (entity.add, component.add, lifecycle.addSystem/addManager), drag-to-rehook
// component membership (component.add on the target, then component.remove on
// the source — add first so a failed rehook never deletes the component),
// entity.delete with a confirm when component data is lost, and inline header
// rename (entity.rename). The Phase-1 echo marker is extended: mutations arm
// it so the tool's own SceneHierarchyChanged reloads exactly once without a
// values-only refresh on top.
// Phase 5 adds polish: a `.scenegraph` sidecar (next to the scene file) stores
// node positions, disclosure modes, and comment boxes — keyed by node id, which
// already carries the entity GUID — loaded once per scene identity and written
// ONLY by the toolbar's Save Layout action (scenegraph.layout.set; never during
// drags, never into the .scene file). Group/comment boxes render behind the
// cards as pure canvas metadata, the minimap jump-navigates, wheel zoom snaps
// to fixed steps, near-coincident edges fan apart deterministically, and
// clearing an event wire surfaces a toast with an in-session Undo that re-sets
// the previous triple through the same property.set cascade.
// ---------------------------------------------------------------------------

// Scene refresh signals. Their payloads are never used as scene state — the
// tool re-queries `scenegraph.list` so a burst of events cannot desync it.
const REFRESH_EVENTS = new Set([
  'ActiveSceneChanged',
  'SceneHierarchyChanged',
  'SceneLifecycleChanged',
]);

const GAMEOBJECT_TYPE_NAME = 'Engine.Core.ECS.GameObject';

// Echo suppression (InspectorTool pattern): commands this tool issues publish
// their own results as events. Scene activation and selection round-trips are
// matched against an in-flight expectation instead of a static source list so
// the *same* command id issued by the hierarchy tool still refreshes us.
const SUMMARY_FIELDS = 4;

// Expanded rows are editable, so they get the inspector's comfortable row
// height instead of the summary text row's; a failed commit appends one error
// line under that row (cleared on the next edit/reload).
const EDIT_ROW_HEIGHT = 20;
const ERROR_LINE_HEIGHT = 11;
// Field loads fetch every expanded field's value; bounded chunks keep one node
// from flooding the command pipe while still beating the old sequential loop.
const FIELD_LOAD_CHUNK = 8;
// Values-only refresh coalescing: one burst of PropertyChanged events costs a
// single property.get sweep, ~250ms after the burst starts.
const VALUES_REFRESH_DEBOUNCE_MS = 250;
// GameEvent rows ride that values sweep, but edges/pins are structure — an
// inspector-authored wire schedules one trailing structural reload per burst.
const EVENT_STRUCTURE_REFRESH_DEBOUNCE_MS = 400;
// How long a window click is ignored after a wire drop opens the method
// picker, so the drop's trailing synthetic click cannot dismiss it.
const PICKER_CLICK_SUPPRESS_MS = 250;
// How long a mutation's echo marker stays valid. Refresh events arriving after
// this window are treated as sibling refreshes (marker consumed, values sweep
// still runs) so a dropped event cannot permanently silence the sweep.
const MUTATION_ECHO_WINDOW_MS = 5000;

const GO_WIDTH = 200;
const COMP_WIDTH = 176;
const SYS_WIDTH = 200;
const HEADER_HEIGHT = 26;
const TYPE_LINE_HEIGHT = 14;
const FIELD_ROW_HEIGHT = 17;
const CARD_PAD = 8;
const BAND_ROW_HEIGHT = 54;
const BAND_PER_ROW = 4;
const COL_GAP = 56;
const PAD_X = 32;
const PAD_Y = 28;
// Sticky zoom (Phase 5): each wheel notch moves exactly one step instead of
// drifting continuously, so the zoom always lands on a defined level. The
// step list spans the tool's full zoom range (25%–250%).
const ZOOM_STEPS = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 2.5];
// Group/comment boxes (Phase 5): Unity-style comment boxes rendered BEHIND the
// node cards — pure canvas metadata, persisted in the sidecar only.
const GROUP_DEFAULT_WIDTH = 320;
const GROUP_DEFAULT_HEIGHT = 180;
const GROUP_MIN_WIDTH = 60;
const GROUP_MIN_HEIGHT = 40;
const GROUP_TITLE_HEIGHT = 22;
// Minimap (Phase 5): semi-transparent corner overview — node dots, group
// outlines, and the viewport rectangle. Click/drag recenters the canvas.
const MINIMAP_WIDTH = 176;
const MINIMAP_HEIGHT = 118;
const MINIMAP_PAD = 8;
// Toast (Phase 5): destructive-action feedback with an in-session Undo.
const TOAST_DURATION_MS = 8000;

const KIND_COLOR = {
  gameObject: 'var(--t2d-cyan)',
  component: 'var(--t2d-violet)',
  system: 'var(--t2d-green)',
  manager: 'var(--t2d-amber)',
};

// Edge-style architecture keyed by edge kind. Only membership edges exist in
// Phase 1; the gameEvent entry is already reserved here (colored, dashed,
// labeled) so Phase 4 wiring adds edges without touching the renderer.
const EDGE_STYLES = {
  membership: { stroke: 'var(--t2d-text-muted)', dash: undefined, width: 1.5 },
  gameEvent: { stroke: 'var(--t2d-pink)', dash: '5 3', width: 2 },
};

// Phase 4 GameEvent wiring geometry. Pin/wire hit radii mirror
// GraphEditorTool's pending-link constants (screen px, divided by zoom): a
// drop connects anywhere within EDGE_MAGNET of a component card's input
// band, so aiming at the card connects without pixel-hunting the port dot.
const PIN_RADIUS = 4;
const PIN_HIT_RADIUS = 9;
const PORT_HIT_RADIUS = 24;
const EDGE_MAGNET = 48;
const PIN_LANE_HEIGHT = 18;
const PIN_STEP = 18;
// Pin lane overflow (many GameEvents on one 176px card): pins walk leftwards
// from the right edge, but never past the lane caption's right side
// ("N events · M wired" occupies ~72px from x+10).
const PIN_LANE_LEFT_MARGIN = 84;
const EVENT_COLOR = 'var(--t2d-pink)';
const WARNING_COLOR = 'var(--t2d-amber)';
const DANGER_COLOR = 'var(--danger-text)';

// Component cards expose one input port on the left header edge (they are
// GameEvent targets) and one output pin per GameEvent property in a lane
// along the card's bottom edge. Both the card renderer and the edge anchors
// go through these helpers so edges always touch the drawn dots.
function pinCenter(node, position, propertyName) {
  const pins = node?.eventPins || [];
  const index = Math.max(0, pins.findIndex((pin) => pin.propertyName === propertyName));
  return {
    x: Math.max(
      position.x + PIN_LANE_LEFT_MARGIN,
      position.x + position.width - 10 - index * PIN_STEP),
    y: position.y + position.height - PIN_LANE_HEIGHT / 2,
  };
}

function inputPortCenter(position) {
  return { x: position.x, y: position.y + 14 };
}

function eventEdgeKey(edge) {
  return `${edge.from}->${edge.to}#${edge.sourceProperty || ''}`;
}

function pinIssueKey(nodeId, propertyName) {
  return `${nodeId}:${propertyName}`;
}

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

function shortTypeName(typeName) {
  const name = String(typeName || '');
  const dot = name.lastIndexOf('.');
  return dot >= 0 ? name.slice(dot + 1) : name || '(unknown)';
}

function clampText(text, maxChars) {
  const value = String(text ?? '');
  return value.length <= maxChars ? value : `${value.slice(0, Math.max(0, maxChars - 1))}…`;
}

// Sticky zoom step selection: zooming out takes the largest step strictly below
// the current zoom, zooming in the smallest strictly above. The world point
// under the cursor stays anchored (the onWheel math is unchanged), only the
// target zoom snaps — so a wheel notch can never land between levels.
function zoomStepBelow(zoom) {
  let result = ZOOM_STEPS[0];
  for (const step of ZOOM_STEPS) {
    if (step < zoom - 1e-6) result = step;
    else break;
  }
  return result;
}

function zoomStepAbove(zoom) {
  let result = ZOOM_STEPS[ZOOM_STEPS.length - 1];
  for (let index = ZOOM_STEPS.length - 1; index >= 0; index -= 1) {
    const step = ZOOM_STEPS[index];
    if (step > zoom + 1e-6) result = step;
    else break;
  }
  return result;
}

// Edge fan-out (Phase 5): near-coincident edges bend apart by a deterministic
// per-edge offset so overlapping wires stay readable. The offset is signed and
// centered on the cluster, and applied to the bezier control points, so
// endpoints (pins, ports) stay exactly where they are drawn.
function fanOffset(fan) {
  if (!fan || fan.total < 2) return 0;
  return (fan.index - (fan.total - 1) / 2) * 10;
}

// Fixed-position popups (context menu, type picker) open at the cursor and can
// overflow the viewport edge they are nearest to; measure after open and shift
// back inside. Re-clamping a shifted popup is a no-op (position never changes
// size), so the layout effect cannot loop.
function clampPopupPosition(position, rect) {
  const maxLeft = Math.max(4, window.innerWidth - rect.width - 4);
  const maxTop = Math.max(4, window.innerHeight - rect.height - 4);
  return {
    x: Math.max(4, Math.min(position.x, maxLeft)),
    y: Math.max(4, Math.min(position.y, maxTop)),
  };
}

// GameEvent values are "target|component|method" tokens; render the chain
// readably. Everything else is shown as the backend serialized it.
function formatFieldValue(kind, value) {
  if (kind === 'gameEvent') {
    const parts = String(value ?? '').split('|').filter(Boolean);
    return parts.length ? parts.join(' › ') : '(not wired)';
  }
  return String(value ?? '');
}

function isTruthyToken(token) {
  const text = String(token ?? '').trim().toLowerCase();
  if (!text) return false;
  return text !== 'false' && text !== '0' && text !== 'none';
}

// ShowIf/HideIf parity with the inspector (InspectorTool isFieldVisible): a
// field the inspector hides must not appear on the card either. Only expanded
// mode evaluates conditions — summary loads the first fields only, so the
// sibling values a condition reads may not exist there.
function isFieldVisible(field, rows) {
  const conditions = Array.isArray(field?.showIf) ? field.showIf : [];
  if (conditions.length === 0) return true;
  const values = new Map((rows || []).map((row) => [row.name, row]));
  return conditions.every((condition) => {
    const actual = String(values.get(condition.memberName)?.value ?? '').trim();
    const expected = condition.expectedValue;
    if (expected === null || expected === undefined || expected === '') {
      return isTruthyToken(actual);
    }
    return actual.toLowerCase() === String(expected).trim().toLowerCase();
  });
}

function hasSliderRange(field) {
  const constraints = field?.constraints || {};
  return constraints.min !== undefined && constraints.min !== null &&
    constraints.max !== undefined && constraints.max !== null;
}

// Which inline editor a row gets in expanded mode, mirroring the inspector's
// widget selection (InspectorField): direct inputs for scalar kinds, per-axis
// number inputs for vectors. Complex widgets the card cannot host — GameEvent
// cascades (Phase 4), color pickers, asset/entity pickers (they need the
// asset-keys datalists), collections — stay read-only text rows. Enum widgets
// that are not a plain name list (flagsMask commits a computed numeric mask,
// enumButtons a button row) stay read-only too: a <select> of option names
// would silently corrupt a mask value. angle/radial commit radians in the
// inspector's degree display — unit-conversion widgets stay read-only here.
function editableWidgetFor(row) {
  if (!row || row.error || row.readOnly) return null;
  const field = row.field || {};
  if (field.references) return null;
  if (field.widget === 'colorPicker'
    || field.widget === 'graph'
    || field.widget === 'angle'
    || field.widget === 'radial'
    || field.widget === 'flagsMask'
    || field.widget === 'enumButtons') return null;
  switch (field.kind) {
    case 'string': return 'text';
    case 'number': return field.widget === 'slider' || hasSliderRange(field) ? 'slider' : 'number';
    case 'boolean': return 'boolean';
    case 'enum': return Array.isArray(row.allowedValues) && row.allowedValues.length > 0 ? 'select' : null;
    case 'vector2': return 'vector';
    case 'vector3': return 'vector';
    case 'vector4': return 'vector';
    default: return null;
  }
}

// Bounded-concurrency map: property.get per field used to run sequentially;
// chunks of FIELD_LOAD_CHUNK keep the dispatcher happy while expanded loads
// finish in a fraction of the time.
async function mapBounded(items, fn) {
  const results = [];
  for (let index = 0; index < items.length; index += FIELD_LOAD_CHUNK) {
    const chunk = items.slice(index, index + FIELD_LOAD_CHUNK);
    results.push(...(await Promise.all(chunk.map(fn))));
  }
  return results;
}

function modeFor(node, modes) {
  return modes[node.id] || 'collapsed';
}

// Component node ids look like `comp:<guid>:<TypeName>` with an optional
// `#<n>` suffix when one GameObject carries two components whose short type
// names collide. scenegraph.get strips the suffix (SceneGraphToolService
// ParseComponentNodeId) and backend resolution is by type name only, so every
// `#n>0` card binds to the FIRST instance — editing it would silently write
// the wrong component. Those cards stay readable but read-only (index-aware
// resolution would be a new write surface, out of scope this phase).
function duplicateComponentIndex(node) {
  if (node?.kind !== 'component') return null;
  const rest = String(node.id || '').slice('comp:'.length);
  const separator = rest.indexOf(':');
  if (separator <= 0) return null;
  const typeName = rest.slice(separator + 1);
  const hash = typeName.indexOf('#');
  if (hash < 0) return null;
  const suffix = typeName.slice(hash + 1);
  return /^\d+$/.test(suffix) ? Number(suffix) : null;
}

// Hook/unhook (Phase 3) resolves through component.add/component.remove, which
// address a component by (entityId, type name) — the commands cannot distinguish
// two attached instances of the same type (the same Phase 2 limitation that
// forces `#n>0` cards read-only). Membership drags are therefore restricted to
// components whose type appears exactly once on their owner; duplicate-typed
// cards keep their Phase 2 behavior (read-only fields, no membership writes).
function isUniquelyTypedComponent(node, nodes) {
  if (node?.kind !== 'component' || duplicateComponentIndex(node) !== null) return false;
  const rest = String(node.id || '').slice('comp:'.length);
  const separator = rest.indexOf(':');
  if (separator <= 0) return false;
  const typeName = rest.slice(separator + 1);
  return !(nodes || []).some((other) => other !== node
    && other.kind === 'component'
    && other.ownerId === node.ownerId
    && String(other.typeName || '') === typeName);
}

// Which GameObjects a dragged component card may re-hook onto. Targets that
// already carry the same type are excluded — component.add rejects duplicates
// — and the current owner is not a target at all (dropping on it just
// repositions the card).
function hookPlan(node, nodes) {
  if (!node || node.kind !== 'component' || !node.ownerId) return null;
  if (!isUniquelyTypedComponent(node, nodes)) {
    return { typeName: node.typeName, ownerGuid: node.entityGuid, active: false,
      canHook: false, validTargets: new Set(), blockedTargets: new Set() };
  }
  const typeName = String(node.typeName || '');
  const validTargets = new Set();
  const blockedTargets = new Set();
  for (const candidate of nodes || []) {
    if (candidate.kind !== 'gameObject') continue;
    if (candidate.entityGuid === node.entityGuid) {
      blockedTargets.add(candidate.id); // the owner — drop means "just move"
      continue;
    }
    const attached = (candidate.componentTypeNames || [])
      .some((name) => String(name).toLowerCase() === typeName.toLowerCase());
    (attached ? blockedTargets : validTargets).add(candidate.id);
  }
  return { typeName, ownerGuid: node.entityGuid, active: true,
    canHook: validTargets.size > 0, validTargets, blockedTargets };
}

// Positions are keyed by node id and survive reloads: dragged positions live in
// `overrides` and layer over the deterministic auto-layout, so a mutation's
// SceneHierarchyChanged rebuild never moves a card the user placed. When a
// mutation changes a component's node id — re-hooking rebuilds
// `comp:<ownerGuid>:<Type>` under the new owner, and removing the first instance
// of a duplicated type re-numbers the `#n` suffixes — the override is re-homed
// by (ownerId + typeName). The typeName-alone fallback additionally requires
// the type to have existed exactly once scene-wide (rehookComponent carries the
// dropped position explicitly, so the fallback only serves the duplicate
// re-numbering case, where the same-owner match always applies); unconstrained,
// it could re-home a position onto an unrelated card of the same type. Overrides
// for nodes that no longer exist are dropped so stale ids can never leak into a
// new scene's projection.
function reconcileOverrides(previousNodes, nextNodes, overrides) {
  const migrated = { ...overrides };
  const nextById = new Map((nextNodes || []).map((node) => [node.id, node]));
  for (const id of Object.keys(migrated)) {
    if (!nextById.has(id)) delete migrated[id];
  }
  const previousById = new Map((previousNodes || []).map((node) => [node.id, node]));
  // How many component cards carried each type before the rebuild: the
  // typeName-alone fallback is only safe when the answer is exactly one.
  const typeCounts = new Map();
  for (const node of previousNodes || []) {
    if (node.kind !== 'component') continue;
    const key = String(node.typeName || '');
    typeCounts.set(key, (typeCounts.get(key) || 0) + 1);
  }
  const claimed = new Set(Object.keys(migrated));
  for (const [oldId, position] of Object.entries(overrides)) {
    if (nextById.has(oldId)) continue;
    const oldNode = previousById.get(oldId);
    if (!oldNode || oldNode.kind !== 'component') continue;
    const typeNameKey = String(oldNode.typeName || '');
    const sameOwner = (nextNodes || []).find((node) => node.kind === 'component'
      && node.ownerId === oldNode.ownerId
      && String(node.typeName || '') === typeNameKey
      && !claimed.has(node.id));
    const anyType = sameOwner || ((typeCounts.get(typeNameKey) || 0) === 1
      ? (nextNodes || []).find((node) => node.kind === 'component'
        && String(node.typeName || '') === typeNameKey
        && !claimed.has(node.id))
      : null);
    const match = sameOwner || anyType;
    if (match) {
      migrated[match.id] = position;
      claimed.add(match.id);
    }
  }
  return migrated;
}

// Rows a card shows in summary/expanded disclosure. Systems and managers have
// no property pipeline: they show their lifecycle detail line only. Expanded
// mode drops fields the inspector's ShowIf/HideIf conditions hide (summary
// cannot evaluate conditions — it loads the first fields only).
function visibleRows(node, mode, entry) {
  if (mode === 'collapsed') return [];
  if (node.kind === 'system' || node.kind === 'manager') return [];
  if (!entry) return [null]; // placeholder row while fields load
  if (entry.error) return [{ key: '__error' }];
  if (entry.loading) return [null];
  let shown = mode === 'summary'
    ? entry.rows.slice(0, Math.min(SUMMARY_FIELDS, entry.rows.length))
    : entry.rows.filter((row) => isFieldVisible(row.field, entry.rows));
  return shown.length ? shown : [{ key: '__empty' }];
}

// Inline commit errors render as one extra line under the failing row in
// expanded mode; both the layout and cardHeight must agree on the count.
function errorLineCount(entry, shownRows) {
  if (!entry?.errors) return 0;
  let count = 0;
  for (const row of shownRows) {
    if (row?.name && entry.errors[row.name]) count += 1;
  }
  return count;
}

// One-line footnote inside the card: the summary "+N more" hint and the
// duplicate-instance notice both reserve this height.
const HINT_LINE_HEIGHT = 11;

// Validation badge (Phase 4): a small ! dot anchoring one or more
// scenegraph.validate findings; the tooltip lists the messages. Errors read
// red, warnings amber — the same severity language the graph editor uses.
function IssueBadge({ x, y, issues }) {
  const hasError = issues.some((issue) => issue.severity === 'error');
  return (
    <g>
      <title>
        {issues.map((issue) => `${issue.severity}: ${issue.message}`).join('\n')}
      </title>
      <circle
        cx={x}
        cy={y}
        r={6}
        style={{ fill: hasError ? DANGER_COLOR : WARNING_COLOR, pointerEvents: 'all', cursor: 'help' }}
      />
      <text
        x={x}
        y={y + 2.8}
        textAnchor="middle"
        fontSize={8.5}
        fontWeight={700}
        style={{ fill: 'var(--bg-panel)', pointerEvents: 'none' }}
      >
        !
      </text>
    </g>
  );
}

function cardHeight(node, mode, entry) {
  let height = HEADER_HEIGHT + TYPE_LINE_HEIGHT + CARD_PAD;
  if (mode !== 'collapsed' && node.kind !== 'system' && node.kind !== 'manager') {
    const shown = visibleRows(node, mode, entry);
    const rowHeight = mode === 'expanded' ? EDIT_ROW_HEIGHT : FIELD_ROW_HEIGHT;
    height += shown.length * rowHeight;
    if (mode === 'expanded' && !entry?.loading && !entry?.error) {
      height += errorLineCount(entry, shown) * ERROR_LINE_HEIGHT;
    }
    if (mode === 'summary' && entry?.complete && (entry.rows?.length || 0) > SUMMARY_FIELDS) {
      height += HINT_LINE_HEIGHT; // "+N more — expand for all" stays inside the card
    }
  }
  if (node.kind === 'gameObject' && mode === 'collapsed' && (node.componentTypeNames?.length || 0) > 0) {
    height += FIELD_ROW_HEIGHT; // component-count chip line
  }
  if (node.kind === 'component' && (node.eventPins?.length || 0) > 0) {
    height += PIN_LANE_HEIGHT; // event-pin lane (Phase 4), all disclosure modes
  }
  if (duplicateComponentIndex(node) !== null) {
    height += HINT_LINE_HEIGHT; // duplicate-instance notice, all disclosure modes
  }
  return height;
}

function cardWidth(node) {
  if (node.kind === 'gameObject') return GO_WIDTH;
  if (node.kind === 'component') return COMP_WIDTH;
  return SYS_WIDTH;
}

/**
 * Deterministic auto-layout: systems/managers wrap in a top band, GameObject
 * nodes form columns per hierarchy depth, and component cards stack directly
 * under their owner so membership edges stay short and vertical. Returns a
 * Map<nodeId, { x, y, width, height }>; user drags overlay these positions.
 */
function autoLayout(nodes, modes, fields) {
  const positions = new Map();
  const componentsByOwner = new Map();
  const gameObjects = [];
  const lifecycle = [];

  for (const node of nodes) {
    if (node.kind === 'component') {
      const list = componentsByOwner.get(node.ownerId) || [];
      list.push(node);
      componentsByOwner.set(node.ownerId, list);
    } else if (node.kind === 'gameObject') {
      gameObjects.push(node);
    } else {
      lifecycle.push(node);
    }
  }

  let bandRows = 0;
  lifecycle.forEach((node, index) => {
    const row = Math.floor(index / BAND_PER_ROW);
    bandRows = Math.max(bandRows, row + 1);
    positions.set(node.id, {
      x: PAD_X + (index % BAND_PER_ROW) * (SYS_WIDTH + COL_GAP),
      y: PAD_Y + row * BAND_ROW_HEIGHT,
      width: SYS_WIDTH,
      height: cardHeight(node, modeFor(node, modes), fields[node.id]),
    });
  });

  const sceneTop = PAD_Y + bandRows * BAND_ROW_HEIGHT + (bandRows > 0 ? 22 : 0);
  const byDepth = new Map();
  for (const node of gameObjects) {
    const depth = Math.max(0, node.depth | 0);
    if (!byDepth.has(depth)) byDepth.set(depth, []);
    byDepth.get(depth).push(node);
  }

  const depths = [...byDepth.keys()].sort((left, right) => left - right);
  depths.forEach((depth, columnIndex) => {
    const x = PAD_X + columnIndex * (GO_WIDTH + COL_GAP);
    let y = sceneTop;
    for (const node of byDepth.get(depth)) {
      const mode = modeFor(node, modes);
      const entry = fields[node.id];
      const height = cardHeight(node, mode, entry);
      positions.set(node.id, { x, y, width: GO_WIDTH, height });

      let componentY = y + height + 6;
      for (const component of componentsByOwner.get(node.id) || []) {
        const componentMode = modeFor(component, modes);
        const componentEntry = fields[component.id];
        const componentHeight = cardHeight(component, componentMode, componentEntry);
        positions.set(component.id, {
          x: x + 26,
          y: componentY,
          width: COMP_WIDTH,
          height: componentHeight,
        });
        componentY += componentHeight + 5;
      }

      y = componentY + 26;
    }
  });

  return positions;
}

// Small vector glyphs so each node kind reads at a glance, matching the
// hierarchy tool's icon language (outlined shapes, one kind accent color).
function KindIcon({ kind, x, y }) {
  const color = KIND_COLOR[kind] || 'var(--t2d-text-muted)';
  const common = { fill: 'none', stroke: color, strokeWidth: 1.4, pointerEvents: 'none' };
  if (kind === 'gameObject') {
    // Cube-ish outline, echoing the hierarchy entity shape.
    return (
      <g {...common}>
        <rect x={x} y={y} width={10} height={10} rx={2} />
        <path d={`M ${x} ${y + 5} h 10 M ${x + 5} ${y} v 10`} strokeWidth={1} />
      </g>
    );
  }
  if (kind === 'component') {
    // Slider rows.
    return (
      <g {...common}>
        <path d={`M ${x} ${y + 2} h 10 M ${x} ${y + 6} h 10 M ${x} ${y + 10} h 10`} />
        <circle cx={x + 6.5} cy={y + 2} r={1.8} fill={color} stroke="none" />
        <circle cx={x + 3.5} cy={y + 6} r={1.8} fill={color} stroke="none" />
        <circle cx={x + 8} cy={y + 10} r={1.8} fill={color} stroke="none" />
      </g>
    );
  }
  if (kind === 'system') {
    // Cog: circle with ticks.
    return (
      <g {...common}>
        <circle cx={x + 5} cy={y + 5} r={3.4} />
        <path
          d={`M ${x + 5} ${y} v 2 M ${x + 5} ${y + 8} v 2 M ${x} ${y + 5} h 2 M ${x + 8} ${y + 5} h 2`}
        />
      </g>
    );
  }
  // Manager: stacked layers.
  return (
    <g {...common}>
      <rect x={x} y={y} width={10} height={3} rx={1} fill={color} stroke="none" />
      <rect x={x} y={y + 4.5} width={10} height={3} rx={1} fill={color} stroke="none" opacity={0.7} />
      <rect x={x} y={y + 9} width={10} height={3} rx={1} fill={color} stroke="none" opacity={0.45} />
    </g>
  );
}

function DisclosureChevron({ mode, x, y, onToggle }) {
  const open = mode !== 'collapsed';
  const fully = mode === 'expanded';
  return (
    <g
      style={{ cursor: 'pointer' }}
      onPointerDown={(event) => {
        event.preventDefault();
        event.stopPropagation();
        onToggle();
      }}
    >
      <title>
        {mode === 'collapsed' ? 'Show key fields' : mode === 'summary' ? 'Expand all fields' : 'Collapse node'}
      </title>
      <circle cx={x} cy={y} r={7} fill="var(--bg-input)" stroke="var(--border-subtle)" strokeWidth={1} />
      <path
        d={open ? `M ${x - 3} ${y - (fully ? 0.5 : 1.5)} L ${x} ${y + (fully ? 1.5 : 2.5)} L ${x + 3} ${y - (fully ? 0.5 : 1.5)}` : `M ${x - 1.5} ${y - 3} L ${x + 2.5} ${y} L ${x - 1.5} ${y + 3}`}
        fill="none"
        stroke="var(--t2d-text-primary)"
        strokeWidth={1.4}
        strokeLinecap="round"
        strokeLinejoin="round"
        style={{ pointerEvents: 'none' }}
      />
    </g>
  );
}

function FieldRow({ x, y, width, row }) {
  const nameWidth = 62;
  return (
    <g style={{ pointerEvents: 'none' }}>
      <text x={x} y={y} fontSize={10} style={{ fill: 'var(--t2d-text-muted)' }}>
        {clampText(row.displayName || row.name, 11)}
      </text>
      <text
        x={x + width}
        y={y}
        textAnchor="end"
        fontSize={10}
        style={{
          fill: row.error ? 'var(--danger-text)' : 'var(--t2d-text-primary)',
        }}
      >
        {row.error
          ? 'unavailable'
          : clampText(formatFieldValue(row.kind, row.value), Math.max(6, Math.round((width - nameWidth) / 5.6)))}
      </text>
    </g>
  );
}

// Vector fields round-trip as a single 'x,y[,z,w]' token but are edited per
// component, exactly like the inspector (InspectorField vector branch).
function vectorArityFor(kind) {
  return kind === 'vector2' ? 2 : kind === 'vector3' ? 3 : kind === 'vector4' ? 4 : 0;
}

function parseVectorParts(token, arity) {
  const parts = String(token ?? '').split(',').map((part) => part.trim());
  const result = [];
  for (let index = 0; index < arity; index += 1) {
    const numeric = Number(parts[index]);
    result.push(parts[index] !== '' && Number.isFinite(numeric) ? String(numeric) : '0');
  }
  return result;
}

const VECTOR_AXES = ['X', 'Y', 'Z', 'W'];

/**
 * One expanded row: an HTML inspector-style field inside a foreignObject so it
 * pans/zooms with the card. Widget branches mirror InspectorField (checkbox,
 * select, slider, per-axis vector, text/number with Enter/blur commit). The
 * pending flag is the row's own in-flight property.set; `error` is the last
 * commit failure for this field (rendered as a line under the row by the card).
 * Read-only and unhostable widgets fall back to inspector-styled static text.
 */
function EditableFieldRow({ x, y, width, height, row, pending, error, onCommit }) {
  const field = row.field || {};
  const label = row.displayName || field.displayName || field.name;
  const rawValue = String(row.value ?? '');
  const widget = editableWidgetFor(row);
  const inputClass = `sg-field-input${error ? ' is-invalid' : ''}`;

  const [draft, setDraft] = useState(rawValue);
  const editingRef = useRef(false);
  // Echo suppression (InspectorTool pattern, InspectorTool.jsx:309/744): while
  // the input is focused, the property.set response patch and any sibling
  // refresh must not clobber the in-progress draft. On blur the draft commits
  // and the guard lifts, so the next value patch lands normally.
  useEffect(() => {
    if (!editingRef.current) setDraft(rawValue);
  }, [rawValue]);

  const commitDraft = () => {
    if (draft === rawValue) return;
    onCommit(field, draft);
  };

  // Per-axis vector drafts with their own focus guard, mirroring vecEditingRef.
  const arity = vectorArityFor(field.kind);
  const [vecDrafts, setVecDrafts] = useState(() => parseVectorParts(rawValue, arity));
  const vecEditingRef = useRef(false);
  useEffect(() => {
    if (!vecEditingRef.current) setVecDrafts(parseVectorParts(rawValue, arity));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rawValue, arity]);
  const commitVector = () => {
    const joined = vecDrafts.join(',');
    if (joined === parseVectorParts(rawValue, arity).join(',')) return;
    onCommit(field, joined);
  };

  // Slider drags keep following the pointer across the property.set round-trip
  // (sliderEditingRef), same as the inspector: the thumb must not lock mid-drag.
  const sliderEditingRef = useRef(false);
  const clampSlider = (input) => {
    const numeric = Number(input);
    if (!Number.isFinite(numeric)) return null;
    if (!hasSliderRange(field)) return numeric;
    return Math.min(Math.max(numeric, Number(field.constraints.min)), Number(field.constraints.max));
  };
  const commitSlider = () => {
    const clamped = clampSlider(draft);
    if (clamped === null) return;
    const precision = field.constraints?.precision;
    const normalized = precision !== undefined && precision !== null
      ? Number(clamped).toFixed(Number(precision))
      : String(clamped);
    if (normalized === rawValue) return;
    onCommit(field, normalized);
  };

  const labelSpan = (
    <span className="inspector-label sg-field-label" title={`${label} = ${rawValue || '(empty)'}`}>
      {clampText(label, 12)}
    </span>
  );

  let control;
  if (widget === 'boolean') {
    control = (
      <input
        type="checkbox"
        className="sg-field-check"
        aria-label={label}
        checked={rawValue.toLowerCase() === 'true'}
        disabled={pending}
        onChange={(event) => onCommit(field, String(event.target.checked))}
      />
    );
  } else if (widget === 'select') {
    control = (
      <select
        className={inputClass}
        aria-label={label}
        value={rawValue}
        disabled={pending}
        onChange={(event) => onCommit(field, event.target.value)}
      >
        {row.allowedValues.map((name) => (
          <option key={name} value={name}>{name}</option>
        ))}
      </select>
    );
  } else if (widget === 'vector') {
    control = (
      <span className="sg-vector-row">
        {vecDrafts.map((part, index) => (
          <span key={VECTOR_AXES[index]} className="sg-vector-part">
            <span className="sg-vector-axis" aria-hidden="true">{VECTOR_AXES[index]}</span>
            <input
              type="number"
              className={inputClass}
              aria-label={`${label} ${VECTOR_AXES[index]}`}
              step="any"
              value={part}
              disabled={pending}
              onFocus={() => { vecEditingRef.current = true; }}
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
    );
  } else if (widget === 'slider') {
    const sliderValue = clampSlider(draft) ?? Number(field.constraints?.min ?? 0);
    control = (
      <span className="sg-slider-row">
        <input
          type="range"
          className="sg-field-range"
          aria-label={`${label} slider`}
          min={field.constraints?.min}
          max={field.constraints?.max}
          step={field.constraints?.step ?? 'any'}
          value={sliderValue}
          onChange={(event) => {
            setDraft(event.target.value);
            // Keyboard steps commit immediately; pointer drags commit once on
            // pointerup (sliderEditingRef spans the drag), like the inspector.
            if (!sliderEditingRef.current) commitSlider();
          }}
          onPointerDown={() => { sliderEditingRef.current = true; }}
          onPointerUp={(event) => {
            sliderEditingRef.current = false;
            setDraft(event.target.value);
            commitSlider();
          }}
          onPointerCancel={() => { sliderEditingRef.current = false; }}
        />
        <input
          type="number"
          className={inputClass}
          aria-label={label}
          min={field.constraints?.min}
          max={field.constraints?.max}
          step={field.constraints?.step ?? 'any'}
          value={draft}
          disabled={pending}
          onChange={(event) => setDraft(event.target.value)}
          onKeyDown={(event) => {
            if (event.key !== 'Enter') return;
            event.preventDefault();
            commitSlider();
          }}
          onBlur={commitSlider}
        />
      </span>
    );
  } else if (widget === 'number' || widget === 'text') {
    control = (
      <input
        type={widget === 'number' ? 'number' : 'text'}
        className={inputClass}
        aria-label={label}
        value={draft}
        disabled={pending}
        onFocus={() => { editingRef.current = true; }}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          commitDraft();
        }}
        onBlur={() => {
          editingRef.current = false;
          commitDraft();
        }}
      />
    );
  } else {
    // Read-only rows keep the inspector's static look: muted label + value.
    control = (
      <span className="sg-field-value" title={rawValue}>
        {clampText(formatFieldValue(field.kind, rawValue), Math.max(4, Math.round((width - 64) / 5.4)))}
      </span>
    );
  }

  return (
    <foreignObject
      x={x}
      y={y}
      width={width}
      height={height}
      style={{ pointerEvents: 'auto' }}
      onPointerDown={(event) => event.stopPropagation()}
    >
      <div
        xmlns="http://www.w3.org/1999/xhtml"
        className={`sg-field${pending ? ' is-pending' : ''}${error ? ' is-error' : ''}`}
        style={{ height }}
        title={error || undefined}
      >
        {labelSpan}
        {control}
      </div>
    </foreignObject>
  );
}

export default function SceneGraphTool() {
  const [scenes, setScenes] = useState([]);
  const [activeScenePath, setActiveScenePath] = useState('');
  const [graph, setGraph] = useState(null);
  const [modes, setModes] = useState({});
  const [fields, setFields] = useState({});
  const [overrides, setOverrides] = useState({});
  const [activeNodeId, setActiveNodeId] = useState('');
  const [selectedEntityId, setSelectedEntityId] = useState('');
  const [search, setSearch] = useState('');
  const [searchIndex, setSearchIndex] = useState(0);
  const [view, setView] = useState({ x: 0, y: 0, zoom: 1 });
  const [pan, setPan] = useState(null);
  const [dragNode, setDragNode] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [canvasSize, setCanvasSize] = useState({ width: 900, height: 520 });
  // Phase 3 mutation surface: the context menu (canvas or node), the add-type
  // picker it opens (component/system/manager lists fetched at open so they are
  // always current), inline header rename, and the drop target under a dragged
  // component card.
  const [contextMenu, setContextMenu] = useState(null); // { x, y, nodeId, edge? }
  const [typePicker, setTypePicker] = useState(null); // { kind, title, x, y, targetNodeId, types, filter }
  const [renaming, setRenaming] = useState(null); // { nodeId, value }
  const [dropTargetId, setDropTargetId] = useState(null); // GO node under a dragged component
  // Phase 4 wiring: a drag from an event pin (source node + property + live
  // cursor), the component card the wire currently snaps to, and the
  // gameEvent edge selected for the Delete key.
  const [pendingWire, setPendingWire] = useState(null); // { sourceNodeId, propertyName, cursorPoint }
  const [pendingWireTargetId, setPendingWireTargetId] = useState(null);
  const [selectedEdgeId, setSelectedEdgeId] = useState('');
  const [hoveredEdgeId, setHoveredEdgeId] = useState('');
  // scenegraph.validate findings, refreshed alongside every graph rebuild.
  const [issues, setIssues] = useState([]);
  // Phase 5: group/comment boxes (canvas metadata — persisted in the sidecar,
  // never in the scene), their selection/interaction state, the layout-save
  // status chip, and the destructive-action toast with its in-session Undo.
  const [groups, setGroups] = useState([]);
  const [selectedGroupId, setSelectedGroupId] = useState('');
  const [dragGroup, setDragGroup] = useState(null); // { id, offsetX, offsetY } (svg-screen px)
  const [resizeGroup, setResizeGroup] = useState(null); // { id, originX, originY } (world px)
  const [editingGroupTitle, setEditingGroupTitle] = useState(null); // { id, value }
  const [layoutStatus, setLayoutStatus] = useState('');
  const [layoutSaving, setLayoutSaving] = useState(false);
  const [toast, setToast] = useState(null); // { id, message, undo? }
  // Popup affordances: measured clamping (M3), keyboard navigation for the
  // type picker's filter + list (L4).
  const contextMenuRef = useRef(null);
  const typePickerRef = useRef(null);
  const typeFilterRef = useRef(null);
  const typeListRef = useRef(null);
  const [pickerHighlight, setPickerHighlight] = useState(-1); // -1 = auto: first enabled row

  const mountedRef = useRef(true);
  const svgRef = useRef(null);
  const graphRef = useRef(null);
  const fieldsRef = useRef({});
  const overridesRef = useRef({});
  // Sequence stamp per `${nodeId}:${fieldName}` send: a late response from an
  // older overlapping property.set must not clobber a newer write's result.
  const editSeqRef = useRef({});
  const canvasSizeRef = useRef(canvasSize);
  const selfSelectionRef = useRef(null);
  const selfActivateRef = useRef(null);
  const sceneRequestRef = useRef(0);
  const graphRequestRef = useRef(0);
  const loadingFieldsRef = useRef(new Set());
  const renameInputRef = useRef(null);
  const renameCancelledRef = useRef(false);
  // Phase-3 echo marker (extends the Phase-1 selfActivateRef pattern): armed by
  // every mutating command this tool issues, consumed by the refresh event the
  // backend publishes for it. While armed, the structural reload still happens
  // (it is the point of the marker) but the values-only sweep is skipped — the
  // rebuild resets the affected cards anyway. Cleared on failure so a rejected
  // send (play mode) can never wedge the marker.
  const mutationEchoRef = useRef(null);
  // Phase 5 mirrors: group boxes and modes for non-render consumers (the
  // layout-save payload reads refs so the callback stays stable), plus the
  // scene identity the sidecar was last loaded for, the box-id counters, and
  // the toast sequence.
  const groupsRef = useRef([]);
  const modesRef = useRef({});
  const layoutSceneRef = useRef(''); // scene identity the sidecar was last (tried to be) loaded for
  const layoutStatusTimerRef = useRef(null);
  const toastSeqRef = useRef(0);
  const groupBoxSeqRef = useRef(0);
  const groupTitleCancelledRef = useRef(false);

  useEffect(() => {
    groupsRef.current = groups;
  }, [groups]);

  useEffect(() => {
    modesRef.current = modes;
  }, [modes]);

  const layout = useMemo(
    () => autoLayout(graph?.nodes || [], modes, fields),
    [graph, modes, fields]);

  useEffect(() => {
    graphRef.current = graph;
    fieldsRef.current = fields;
  }, [graph, fields]);

  useEffect(() => {
    overridesRef.current = overrides;
  }, [overrides]);

  // Rendered positions = auto-layout ∪ dragged overrides. Rendering and every
  // coordinate consumer (drop-target hit-testing, centerOnNode) must agree on
  // this merged map — the bare auto-layout would send a dragged card's glow,
  // its drop zone, and search-jump targeting back to the pre-drag spot. The
  // sync effect lives next to the `positions` memo (declared below).
  const mergedPositionsRef = useRef(new Map());

  // Node ids collide across scenes (system:/manager: ids exist in nearly every
  // scene), so per-node state — dragged positions, disclosure modes, cached
  // field entries — must reset whenever the loaded scene's identity changes.
  // handleSceneChange covers the switcher's own round-trip; this effect covers
  // switches driven by any other tool (Hierarchy, launcher).
  const loadedSceneRef = useRef('');
  useEffect(() => {
    const scenePath = graph?.isLoaded ? String(graph.scenePath || '') : '';
    if (loadedSceneRef.current === scenePath) return;
    loadedSceneRef.current = scenePath;
    setOverrides({});
    setModes({});
    setFields({});
    setActiveNodeId('');
    // The identity effect is the ONE authoritative scene switch signal: it
    // fires for the switcher's own round-trip and for switches driven by any
    // other tool (both reach it through loadGraph → setGraph). Everything
    // session-scoped dies with the scene — including a destructive-action
    // toast whose armed Undo carries the OLD scene's entity GUIDs.
    setToast(null);
  }, [graph?.isLoaded, graph?.scenePath]);

  useEffect(() => {
    canvasSizeRef.current = canvasSize;
  }, [canvasSize]);

  const loadScenes = useCallback(() => {
    const token = ++sceneRequestRef.current;
    return sendCommand('scene.list')
      .then((dto) => {
        if (!mountedRef.current || token !== sceneRequestRef.current || !dto) return;
        setScenes(Array.isArray(dto.scenes) ? dto.scenes : []);
        setActiveScenePath(dto.activeScenePath ?? '');
      })
      .catch((failure) => {
        if (mountedRef.current && token === sceneRequestRef.current) {
          setError(failureMessage(failure, 'Failed to list scenes.'));
        }
      });
  }, []);

  // scenegraph.validate (Phase 4): cheap single-pass fact check, refreshed
  // with every graph rebuild. Failure clears the badges rather than raising
  // the tool error line — validation is advisory, not a load.
  const runValidate = useCallback(() => sendCommand('scenegraph.validate', {}).then((dto) => {
    if (mountedRef.current) setIssues(Array.isArray(dto?.issues) ? dto.issues : []);
  }).catch(() => {
    if (mountedRef.current) setIssues([]);
  }), []);

  // --- layout sidecar (Phase 5) ------------------------------------------------
  //
  // One load per scene identity, gated by loadGraph (see the layoutSceneRef
  // hook there). The sidecar is optional metadata: a missing or unreadable
  // file is tolerated silently and the canvas starts from auto-layout. A
  // response that raced a scene switch is dropped — only a scenePath matching
  // the currently loaded scene is applied.

  // Applies one scenegraph.layout.get response: positions become overrides,
  // disclosure modes merge in (only non-default ones are persisted), boxes
  // restore verbatim. The backend already dropped stale ids and malformed
  // values; unknown ids would render nowhere anyway.
  const applyLayout = useCallback((dto) => {
    const overrides = {};
    for (const [id, position] of Object.entries(dto?.nodes || {})) {
      if (position && Number.isFinite(position.x) && Number.isFinite(position.y)) {
        overrides[id] = { x: position.x, y: position.y };
      }
    }
    const nextModes = {};
    for (const [id, mode] of Object.entries(dto?.modes || {})) {
      if (mode === 'summary' || mode === 'expanded') nextModes[id] = mode;
    }
    setOverrides(overrides);
    setModes(nextModes);
    setGroups(Array.isArray(dto?.groups)
      ? dto.groups.filter((box) => box && typeof box.id === 'string' && box.id)
      : []);
  }, []);

  const loadLayout = useCallback(() => sendCommand('scenegraph.layout.get', {}).then((dto) => {
    if (!mountedRef.current) return;
    if (String(dto?.scenePath || '') !== loadedSceneRef.current) return;
    applyLayout(dto);
  }).catch(() => {
    // No sidecar / backend failure — auto-layout is the correct fallback.
  }), [applyLayout]);

  // The sidecar is written ONLY by this explicit action — dragging, disclosure
  // cycling, and box edits never touch the disk (and never the .scene file:
  // layout.set declares MutatesScene false, so the scene dirty state is
  // untouched too). A ref guard rejects re-entry (double-click on the button)
  // so overlapping layout.set dispatches cannot race each other's writes.
  const layoutSavingRef = useRef(false);
  const saveLayout = useCallback(() => {
    const current = graphRef.current;
    if (!current?.isLoaded || !current.scenePath || layoutSavingRef.current) return;
    const modes = {};
    for (const [id, mode] of Object.entries(modesRef.current)) {
      if (mode === 'summary' || mode === 'expanded') modes[id] = mode;
    }
    layoutSavingRef.current = true;
    setLayoutSaving(true);
    setLayoutStatus('SAVING');
    return sendCommand('scenegraph.layout.set', {
      scenePath: current.scenePath,
      nodes: overridesRef.current,
      modes,
      groups: groupsRef.current,
    }).then(() => {
      if (!mountedRef.current) return;
      setLayoutStatus('SAVED');
      if (layoutStatusTimerRef.current) clearTimeout(layoutStatusTimerRef.current);
      layoutStatusTimerRef.current = setTimeout(() => {
        layoutStatusTimerRef.current = null;
        if (mountedRef.current) setLayoutStatus('');
      }, 2000);
    }).catch((failure) => {
      if (mountedRef.current) {
        setLayoutStatus('');
        setError(failureMessage(failure, 'Failed to save the layout.'));
      }
    }).finally(() => {
      layoutSavingRef.current = false;
      if (mountedRef.current) setLayoutSaving(false);
    });
  }, []);

  const loadGraph = useCallback(() => {
    const token = ++graphRequestRef.current;
    return sendCommand('scenegraph.list', {})
      .then((dto) => {
        if (!mountedRef.current || token !== graphRequestRef.current) return;
        // Dragged positions survive the projection rebuild; component ids that
        // changed under a mutation (re-hook, duplicate re-numbering) get their
        // override re-homed by owner+type (reconcileOverrides).
        const nextNodes = Array.isArray(dto?.nodes) ? dto.nodes : [];
        if (graphRef.current) {
          const migrated = reconcileOverrides(graphRef.current.nodes, nextNodes, overridesRef.current);
          setOverrides(migrated);
        }
        setGraph(dto ?? null);
        setSelectedEntityId(dto?.selectedId ? String(dto.selectedId) : '');
        setError('');
        void runValidate();
        // Phase 5: the layout sidecar loads once per scene identity — later
        // graph refreshes keep the in-session layout (dragged positions,
        // disclosure modes, boxes) untouched.
        const scenePath = dto?.isLoaded ? String(dto.scenePath || '') : '';
        if (layoutSceneRef.current !== scenePath) {
          layoutSceneRef.current = scenePath;
          setGroups([]);
          setSelectedGroupId('');
          setEditingGroupTitle(null);
          if (scenePath) void loadLayout();
        }
      })
      .catch((failure) => {
        if (mountedRef.current && token === graphRequestRef.current) {
          setGraph(null);
          setError(failureMessage(failure, 'Failed to build the scene graph.'));
        }
      });
  }, []);

  const refreshAll = useCallback(() => {
    setBusy(true);
    return Promise.all([loadScenes(), loadGraph()]).finally(() => {
      if (mountedRef.current) setBusy(false);
    });
  }, [loadScenes, loadGraph]);

  // Center a node in the canvas without changing zoom (search jump + selection sync).
  const centerOnNode = useCallback((nodeId) => {
    const position = mergedPositionsRef.current.get(nodeId);
    if (!position) return;
    const size = canvasSizeRef.current;
    setView((current) => ({
      zoom: current.zoom,
      x: position.x + position.width / 2 - size.width / 2 / current.zoom,
      y: position.y + position.height / 2 - size.height / 2 / current.zoom,
    }));
  }, []);

  // --- lazy field loading ----------------------------------------------------

  const loadFields = useCallback(async (node, full) => {
    const key = `${node.id}:${full ? 'full' : 'summary'}`;
    if (loadingFieldsRef.current.has(key)) return;
    loadingFieldsRef.current.add(key);
    setFields((current) => ({
      ...current,
      [node.id]: { ...(current[node.id] || { rows: [] }), loading: true, full, error: null },
    }));
    try {
      // scenegraph.get resolves the node into ids the existing property
      // commands already understand — no new property pipeline here.
      const detail = await sendCommand('scenegraph.get', { id: node.id });
      // `#n>0` duplicate component instances bind to the first component of
      // that type server-side; their rows stay read-only (see the helper).
      const duplicateIndex = duplicateComponentIndex(node);
      if (!detail?.entityId || !detail?.componentTypeName) {
        // System/manager nodes carry no property pipeline yet; their card shows
        // the lifecycle detail line instead.
        setFields((current) => ({
          ...current,
          [node.id]: { rows: [], complete: true, full, loading: false, error: null },
        }));
        return;
      }

      const schema = await sendCommand('property.describe', { typeName: detail.componentTypeName });
      const browsable = (schema?.fields || []).filter((field) => field.browsable);
      const limit = full ? browsable.length : Math.min(SUMMARY_FIELDS, browsable.length);
      const targets = browsable.slice(0, limit);
      const makeRow = (field, value, failed) => ({
        name: field.name,
        displayName: field.displayName || field.name,
        // The full schema rides along so expanded rows can render inspector
        // widgets without a second describe round-trip per edit.
        field,
        kind: field.kind,
        // Merged edit lock: schema-level plus the live value DTO's own flag.
        readOnly: Boolean(duplicateIndex > 0
          || value?.readOnly
          || field.readOnly
          || field.layout?.readOnly),
        allowedValues: Array.isArray(value?.allowedValues)
          ? value.allowedValues
          : Array.isArray(field.allowedValues) ? field.allowedValues : null,
        value: failed || !value ? '' : (value?.value ?? ''),
        error: Boolean(failed),
      });

      // Bounded-parallel value fetch (review-defer item from Phase 1): one
      // chunk of property.get at a time instead of a strict sequential chain.
      const loaded = await mapBounded(targets, (field) => sendCommand('property.get', {
        entityId: detail.entityId,
        componentTypeName: detail.componentTypeName,
        propertyName: field.name,
      }).then(
        (value) => makeRow(field, value, false),
        () => makeRow(field, null, true),
      ));

      if (!mountedRef.current) return;
      setFields((current) => ({
        ...current,
        [node.id]: {
          rows: loaded,
          complete: full || browsable.length <= limit,
          full,
          loading: false,
          error: null,
          // Edits resolve through the same scenegraph.get ids; caching them
          // here keeps property.set from re-resolving the node per commit.
          entityId: detail.entityId,
          componentTypeName: detail.componentTypeName,
          pending: {},
          errors: {},
        },
      }));
    } catch (failure) {
      if (!mountedRef.current) return;
      setFields((current) => ({
        ...current,
        [node.id]: {
          rows: [],
          complete: false,
          full,
          loading: false,
          error: failureMessage(failure, 'Failed to load fields.'),
        },
      }));
    } finally {
      loadingFieldsRef.current.delete(key);
    }
  }, []);

  // Load on demand: any card sitting in summary/expanded without complete data
  // triggers one fetch. Errors stop the loop (the row shows "unavailable").
  useEffect(() => {
    for (const node of graph?.nodes || []) {
      const mode = modeFor(node, modes);
      if (mode === 'collapsed') continue;
      const entry = fields[node.id];
      const needsFull = mode === 'expanded';
      if (entry?.error) continue;
      if (entry?.loading) {
        if (!needsFull || entry.full) continue;
      } else if (entry?.complete || (mode === 'summary' && entry)) continue;
      void loadFields(node, needsFull);
    }
  }, [graph, modes, fields, loadFields]);

  // --- field editing ---------------------------------------------------------

  const applyFieldValue = useCallback(async (node, field, rawValue) => {
    const entry = fieldsRef.current?.[node.id];
    const entityId = entry?.entityId;
    const componentTypeName = entry?.componentTypeName;
    if (!entityId || !componentTypeName) {
      // scenegraph.get owns node-id resolution (it handles the '#<n>' duplicate
      // suffixes); edits never parse node ids locally. A scene switch clears
      // `fields`; never resurrect a stale entry under that old node id.
      if (!fieldsRef.current?.[node.id]) return;
      setFields((current) => ({
        ...current,
        [node.id]: { ...(current[node.id] || { rows: [] }), errors: { [field.name]: 'Node fields are not loaded yet.' } },
      }));
      return;
    }
    // Overlapping sends per field, like the inspector (applyValue always
    // fires): a trailing slider/arrow burst commits every step instead of
    // dropping the final value. `pending` is a plain visual counter, and each
    // send is sequence-stamped so a late response from an older write can
    // never overwrite the result of a newer one.
    const editKey = `${node.id}:${field.name}`;
    const seq = (editSeqRef.current[editKey] || 0) + 1;
    editSeqRef.current[editKey] = seq;

    setFields((current) => ({
      ...current,
      [node.id]: {
        ...(current[node.id] || { rows: [] }),
        pending: {
          ...(current[node.id]?.pending || {}),
          [field.name]: (current[node.id]?.pending?.[field.name] || 0) + 1,
        },
        // The next attempt starts clean; a still-failing commit re-raises it.
        errors: { ...(current[node.id]?.errors || {}), [field.name]: undefined },
      },
    }));
    try {
      // The existing inspector write path — no new write surface. The response
      // carries the re-read value DTO, which patches the row directly (the
      // inspector does the same with its cards), so no echo event is needed to
      // confirm the edit.
      const updated = await sendCommand('property.set', {
        entityId,
        componentTypeName,
        propertyName: field.name,
        rawValue,
      });
      if (!mountedRef.current) return;
      if (editSeqRef.current[editKey] !== seq) return; // superseded by a newer send
      setFields((current) => {
        const nodeEntry = current[node.id];
        if (!nodeEntry) return current;
        return {
          ...current,
          [node.id]: {
            ...nodeEntry,
            rows: nodeEntry.rows.map((row) => (row.name === field.name
              ? {
                ...row,
                value: updated?.value ?? rawValue,
                readOnly: Boolean(updated?.readOnly || row.readOnly),
                allowedValues: Array.isArray(updated?.allowedValues)
                  ? updated.allowedValues
                  : row.allowedValues,
              }
              : row)),
            pending: {
              ...nodeEntry.pending,
              [field.name]: Math.max(0, (nodeEntry.pending?.[field.name] || 0) - 1),
            },
            errors: { ...nodeEntry.errors, [field.name]: undefined },
          },
        };
      });
    } catch (failure) {
      if (!mountedRef.current) return;
      // A scene switch clears `fields`; never resurrect a stale entry for a
      // node id that may belong to the new scene's projection.
      if (!fieldsRef.current?.[node.id]) return;
      if (editSeqRef.current[editKey] !== seq) return; // superseded by a newer send
      // Inline, never silent: the failing row renders the message under itself.
      setFields((current) => {
        const nodeEntry = current[node.id] || { rows: [] };
        return {
          ...current,
          [node.id]: {
            ...nodeEntry,
            pending: {
              ...(nodeEntry.pending || {}),
              [field.name]: Math.max(0, (nodeEntry.pending?.[field.name] || 0) - 1),
            },
            errors: {
              ...(nodeEntry.errors || {}),
              [field.name]: failureMessage(failure, `Failed to set '${field.displayName || field.name}'.`),
            },
          },
        };
      });
    }
  }, []);

  // --- live value refresh -----------------------------------------------------

  // Inspector-authored GameEvent writes only emit PropertyChanged, which this
  // tool treats as values-only — so when a values sweep touches a card that
  // SHOWS a gameEvent row, the edges/pins that sweep cannot rebuild get one
  // throttled structural reload per burst (declared before refreshFieldValues,
  // which lists it in its deps).
  const eventStructureTimerRef = useRef(null);
  const scheduleEventStructureReload = useCallback(() => {
    if (eventStructureTimerRef.current) return; // a reload is already armed
    eventStructureTimerRef.current = setTimeout(() => {
      eventStructureTimerRef.current = null;
      void loadGraph();
    }, EVENT_STRUCTURE_REFRESH_DEBOUNCE_MS);
  }, [loadGraph]);

  // Values-only refresh: re-reads property.get for the rows a card ALREADY
  // shows, so inspector/hierarchy edits stay visible without a scene switch.
  // Structure (nodes/edges) is untouched, collapsed nodes are never
  // auto-expanded, and pending/error bookkeeping survives the patch — the
  // row focus-guard keeps in-progress drafts intact across incoming values.
  const refreshFieldValues = useCallback(async () => {
    const entries = Object.entries(fieldsRef.current).filter(([, entry]) =>
      Array.isArray(entry?.rows)
      && entry.rows.length > 0
      && !entry.error
      && !entry.loading
      && Boolean(entry.entityId)
      && Boolean(entry.componentTypeName));
    if (entries.length === 0) return;

    for (const [nodeId, entry] of entries) {
      if (!mountedRef.current) return;
      // A GameEvent row's wiring can be authored by the inspector/hierarchy —
      // PropertyChanged never rebuilds edges, so arm one structural reload.
      if (entry.rows.some((row) => row?.field?.kind === 'gameEvent')) {
        scheduleEventStructureReload();
      }
      // Same bounded loader the card uses; rows keep their identity so React
      // keys stay stable. A failed read keeps the current row as-is.
      const refreshed = await mapBounded(entry.rows, (row) => sendCommand('property.get', {
        entityId: entry.entityId,
        componentTypeName: entry.componentTypeName,
        propertyName: row.name,
      }).then(
        (value) => ({
          name: row.name,
          value: value?.value ?? '',
          readOnly: Boolean(value?.readOnly || row.readOnly),
          allowedValues: Array.isArray(value?.allowedValues)
            ? value.allowedValues
            : row.allowedValues,
        }),
        () => null,
      ));
      if (!mountedRef.current) return;
      setFields((current) => {
        const nodeEntry = current[nodeId];
        if (!nodeEntry || nodeEntry.error || nodeEntry.loading) return current;
        return {
          ...current,
          [nodeId]: {
            ...nodeEntry,
            rows: nodeEntry.rows.map((row) => {
              const patch = refreshed.find((candidate) => candidate?.name === row.name);
              return patch
                ? {
                  ...row,
                  value: patch.value,
                  readOnly: patch.readOnly,
                  allowedValues: patch.allowedValues,
                }
                : row;
            }),
          },
        };
      });
    }
  }, [scheduleEventStructureReload]);

  // Burst-coalesced scheduling (trailing ~250ms): a single inspector drag can
  // emit PropertyChanged many times per second — one values refresh per burst.
  const valuesRefreshTimerRef = useRef(null);
  const scheduleValuesRefresh = useCallback(() => {
    if (valuesRefreshTimerRef.current) return; // a refresh is already armed
    valuesRefreshTimerRef.current = setTimeout(() => {
      valuesRefreshTimerRef.current = null;
      void refreshFieldValues();
    }, VALUES_REFRESH_DEBOUNCE_MS);
  }, [refreshFieldValues]);

  // --- event subscription ----------------------------------------------------

  useEffect(() => {
    mountedRef.current = true;

    const stop = subscribe((envelope) => {
      if (!mountedRef.current) return;
      const name = envelope?.name;

      // scene.activate emits SelectionChanged with an activation payload (no
      // id member); only real SelectionDto envelopes drive selection sync.
      if (name === 'SelectionChanged') {
        if (!envelope.payload || envelope.payload.id === undefined) return;
        const id = envelope.payload.id ? String(envelope.payload.id) : '';
        if (selfSelectionRef.current !== null && selfSelectionRef.current === id) {
          // Our own selection.set echo: highlight only, never scroll.
          selfSelectionRef.current = null;
          setSelectedEntityId(id);
          return;
        }
        setSelectedEntityId(id);
        setActiveNodeId('');
        const node = (graphRef.current?.nodes || [])
          .find((candidate) => candidate.entityGuid === id);
        if (node) centerOnNode(node.id);
        return;
      }

      if (name === 'ActiveSceneChanged') {
        if (selfActivateRef.current !== null) {
          // Our own activation round-trip: we already reloaded from the command
          // result. Any ActiveSceneChanged closes the window, so a dropped or
          // raced activation can never wedge the suppression marker.
          const selfPath = selfActivateRef.current;
          selfActivateRef.current = null;
          if (String(envelope.payload?.scenePath || '') === selfPath) return;
          void refreshAll(); // a different scene won the race — follow it
          return;
        }
        void refreshAll();
        return;
      }

      if (name === 'PropertyChanged') {
        // Values-only refresh — a hierarchy/inspector edit must be visible on
        // the cards. PropertyChanged is deliberately NOT a structure refresh:
        // field values are all it changes (loadGraph rebuild is for the
        // REFRESH_EVENTS below).
        if (selfActivateRef.current !== null) return; // activation reloads everything
        scheduleValuesRefresh();
        return;
      }

      if (REFRESH_EVENTS.has(name)) {
        // While our own activation round-trip is pending it reloads everything;
        // sibling hierarchy/lifecycle events from that same activation are noise.
        if (selfActivateRef.current !== null) return;
        // A mutation this tool issued just published its refresh: consume the
        // marker, reload once, and skip the values-only sweep (the structural
        // rebuild resets the affected cards). Stale markers older than the echo
        // window cannot wedge the sweep — a lost event degrades to a normal
        // sibling refresh.
        let selfMutation = false;
        if (mutationEchoRef.current) {
          // Benign cost of a lost echo: the single values-only sweep is skipped
          // alongside the structural reload, which already reset the affected
          // cards; the window expiry demotes any stale leftover marker back to
          // a normal sibling refresh, so the sweep cannot be silenced forever.
          if (Date.now() - mutationEchoRef.current < MUTATION_ECHO_WINDOW_MS) {
            selfMutation = true;
          }
          mutationEchoRef.current = null;
        }
        void loadGraph();
        // Hierarchy edits (component add/remove, rename) also change field
        // values on already-loaded cards — refresh them alongside the structure.
        if (!selfMutation && name === 'SceneHierarchyChanged') scheduleValuesRefresh();
      }
    });

    void refreshAll();

    return () => {
      mountedRef.current = false;
      stop();
      if (valuesRefreshTimerRef.current) {
        clearTimeout(valuesRefreshTimerRef.current);
        valuesRefreshTimerRef.current = null;
      }
      if (eventStructureTimerRef.current) {
        clearTimeout(eventStructureTimerRef.current);
        eventStructureTimerRef.current = null;
      }
      if (layoutStatusTimerRef.current) {
        clearTimeout(layoutStatusTimerRef.current);
        layoutStatusTimerRef.current = null;
      }
    };
    // refreshAll/loadGraph/scheduleValuesRefresh/centerOnNode are stable; the
    // subscription arms once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // --- viewport primitives (forked from GraphEditorTool) ----------------------

  const attachSvg = useCallback((element) => {
    svgRef.current = element;
    if (!element) return undefined;
    const observer = new ResizeObserver((entries) => {
      const rect = entries[0]?.contentRect;
      if (rect && rect.width > 0) setCanvasSize({ width: rect.width, height: rect.height });
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
      svgRef.current = null;
    };
  }, []);

  const screenToWorld = useCallback((screen, currentView) => ({
    x: currentView.x + screen.x / currentView.zoom,
    y: currentView.y + screen.y / currentView.zoom,
  }), []);

  const svgScreenPoint = useCallback((event) => {
    const rect = svgRef.current?.getBoundingClientRect();
    if (!rect) return null;
    return { x: event.clientX - rect.left, y: event.clientY - rect.top };
  }, []);

  const svgWorldPoint = useCallback((event) => {
    const screen = svgScreenPoint(event);
    return screen ? screenToWorld(screen, view) : null;
  }, [view, screenToWorld, svgScreenPoint]);

  // --- group/comment boxes (Phase 5) -------------------------------------------
  //
  // Unity-style comment boxes rendered behind the node cards. Pure canvas
  // metadata: nodes only VISUALLY associate by overlap, the sidecar is their
  // only persistence, and no scene command is ever issued for them.
  // Hit-testing order falls out of paint order — pins/edges/nodes paint after
  // boxes, so a box can never fight a node drag or an edge click; the canvas
  // pan only starts when the pointer misses every card and box.

  const updateGroupBox = useCallback((id, patch) => {
    setGroups((current) => current.map((box) => (box.id === id ? { ...box, ...patch } : box)));
  }, []);

  const createGroupBox = useCallback((point) => {
    const box = {
      id: `box:${Date.now().toString(36)}-${(groupBoxSeqRef.current += 1)}`,
      title: 'Comment',
      x: Math.round(point.x),
      y: Math.round(point.y),
      width: GROUP_DEFAULT_WIDTH,
      height: GROUP_DEFAULT_HEIGHT,
    };
    setGroups((current) => [...current, box]);
    setSelectedGroupId(box.id);
    setActiveNodeId('');
    setSelectedEdgeId('');
    // A fresh box opens straight into its title edit — the Unity affordance.
    groupTitleCancelledRef.current = false;
    setEditingGroupTitle({ id: box.id, value: box.title });
  }, []);

  const deleteGroupBox = useCallback((id) => {
    setContextMenu(null);
    setGroups((current) => current.filter((box) => box.id !== id));
    setSelectedGroupId((current) => (current === id ? '' : current));
    setEditingGroupTitle((current) => (current?.id === id ? null : current));
  }, []);

  const startGroupBoxDrag = useCallback((box, event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    const point = svgWorldPoint(event);
    if (!point) return;
    setSelectedGroupId(box.id);
    setSelectedEdgeId('');
    setActiveNodeId('');
    event.currentTarget.setPointerCapture(event.pointerId);
    // Grab offset stored in svg-screen px (same scheme as node drags) so a
    // mid-drag zoom keeps the box anchored under the cursor.
    setDragGroup({
      id: box.id,
      offsetX: (point.x - box.x) * view.zoom,
      offsetY: (point.y - box.y) * view.zoom,
    });
  }, [svgWorldPoint, view.zoom]);

  const startGroupResize = useCallback((box, event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    setSelectedGroupId(box.id);
    event.currentTarget.setPointerCapture(event.pointerId);
    // The box's left/top edge is the resize anchor and never moves, so the
    // growing width/height is recomputed from the fixed origin each move.
    setResizeGroup({ id: box.id, originX: box.x, originY: box.y });
  }, []);

  const startGroupTitleEdit = useCallback((box) => {
    groupTitleCancelledRef.current = false;
    setEditingGroupTitle({ id: box.id, value: box.title || '' });
  }, []);

  const commitGroupTitle = useCallback((box) => {
    const cancelled = groupTitleCancelledRef.current;
    groupTitleCancelledRef.current = false;
    setEditingGroupTitle(null);
    if (cancelled) return;
    const title = String(editingGroupTitle?.value ?? '').trim();
    if (!title || title === box.title) return; // empty reverts; no scene writes here ever
    updateGroupBox(box.id, { title: title.slice(0, 120) });
  }, [editingGroupTitle, updateGroupBox]);

  const cancelGroupTitleEdit = useCallback(() => {
    groupTitleCancelledRef.current = true;
    setEditingGroupTitle(null);
  }, []);

  // Double-click on EMPTY canvas creates a comment box (Phase 5). The hit test
  // keeps the gesture away from cards (their own double-clicks cycle
  // disclosure or start renames — those events would otherwise bubble here),
  // away from existing boxes, and away from edges — both edge kinds render a
  // transparent hit band (a path), so the SVGPathElement check covers the gap
  // over membership edges as well as the labeled gameEvent wires.
  const onCanvasDoubleClick = useCallback((event) => {
    // Edge interaction bands (paths) swallow the point between cards — they
    // are not "empty canvas" either.
    if (event.target instanceof SVGPathElement) return;
    const point = svgWorldPoint(event);
    if (!point) return;
    for (const position of mergedPositionsRef.current.values()) {
      if (position && point.x >= position.x && point.x <= position.x + position.width
        && point.y >= position.y && point.y <= position.y + position.height) return;
    }
    for (const box of groupsRef.current) {
      if (point.x >= box.x && point.x <= box.x + box.width
        && point.y >= box.y && point.y <= box.y + box.height) return;
    }
    createGroupBox(point);
  }, [svgWorldPoint, createGroupBox]);

  const onWheel = useCallback((event) => {
    event.preventDefault();
    const point = svgWorldPoint(event);
    if (!point) return;
    // Sticky zoom (Phase 5): one wheel notch = one defined step, keeping the
    // world point under the cursor anchored.
    setView((current) => {
      const zoom = event.deltaY > 0 ? zoomStepBelow(current.zoom) : zoomStepAbove(current.zoom);
      if (zoom === current.zoom) return current;
      const scale = zoom / current.zoom;
      return {
        zoom,
        x: point.x - (point.x - current.x) * scale,
        y: point.y - (point.y - current.y) * scale,
      };
    });
  }, [svgWorldPoint]);

  const onBackgroundPointerDown = useCallback((event) => {
    if (event.button !== 0 && event.button !== 1) return;
    setActiveNodeId('');
    setContextMenu(null);
    setTypePicker(null);
    setPendingWire(null);
    setPendingWireTargetId(null);
    setSelectedEdgeId('');
    setSelectedGroupId('');
    setPan({ clientX: event.clientX, clientY: event.clientY, view: { ...view } });
    event.currentTarget.setPointerCapture(event.pointerId);
  }, [view]);

  const onPointerMove = useCallback((event) => {
    if (pan) {
      const rect = svgRef.current?.getBoundingClientRect();
      if (!rect) return;
      setView({
        zoom: pan.view.zoom,
        x: pan.view.x - (event.clientX - pan.clientX) / pan.view.zoom,
        y: pan.view.y - (event.clientY - pan.clientY) / pan.view.zoom,
      });
      return;
    }
    // Wire drag (Phase 4): the pending edge follows the cursor, and the
    // component card under it glows as the drop target. Hit-testing runs
    // against the RENDERED positions (membership drag does the same) — a
    // moved card must accept drops where it is painted.
    if (pendingWire) {
      const point = svgWorldPoint(event);
      if (!point) return;
      setPendingWire((current) => (current
        ? { ...current, cursorPoint: point }
        : current));
      let nextTarget = null;
      const zoomAdjusted = {
        radius: PORT_HIT_RADIUS / view.zoom,
        magnet: EDGE_MAGNET / view.zoom,
      };
      for (const [nodeId, position] of mergedPositionsRef.current) {
        if (!position || nodeId === pendingWire.sourceNodeId) continue;
        const candidate = (graphRef.current?.nodes || []).find((node) => node.id === nodeId);
        if (candidate?.kind !== 'component') continue;
        const port = inputPortCenter(position);
        const dx = Math.abs(port.x - point.x);
        const dy = Math.abs(port.y - point.y);
        const near = dx * dx + dy * dy <= zoomAdjusted.radius * zoomAdjusted.radius;
        const inMagnet = dx <= zoomAdjusted.magnet
          && point.y >= position.y && point.y <= position.y + position.height;
        if (near || inMagnet) nextTarget = nodeId; // last match wins (topmost painted card)
      }
      setPendingWireTargetId((current) => (current === nextTarget ? current : nextTarget));
      return;
    }
    // Group box drag/resize (Phase 5): the box follows the pointer the same way
    // node cards do. These branches never overlap the pan/wire/node branches —
    // each pointer press enters exactly one mode.
    if (dragGroup) {
      const point = svgWorldPoint(event);
      if (!point) return;
      updateGroupBox(dragGroup.id, {
        x: Math.round((point.x - dragGroup.offsetX / view.zoom) * 10) / 10,
        y: Math.round((point.y - dragGroup.offsetY / view.zoom) * 10) / 10,
      });
      return;
    }
    if (resizeGroup) {
      const point = svgWorldPoint(event);
      if (!point) return;
      updateGroupBox(resizeGroup.id, {
        width: Math.max(GROUP_MIN_WIDTH, Math.round(point.x - resizeGroup.originX)),
        height: Math.max(GROUP_MIN_HEIGHT, Math.round(point.y - resizeGroup.originY)),
      });
      return;
    }
    if (dragNode) {
      const point = svgWorldPoint(event);
      if (!point) return;
      setOverrides((current) => ({
        ...current,
        [dragNode.id]: {
          // Grab offset is stored in svg-screen px (see startNodeDrag) and
          // divided by the live zoom so mid-drag zooms keep the card anchored.
          x: Math.round((point.x - dragNode.offsetX / view.zoom) * 10) / 10,
          y: Math.round((point.y - dragNode.offsetY / view.zoom) * 10) / 10,
        },
      }));
      // Membership drag (Phase 3): while a re-hookable component card moves,
      // track which GameObject card is under the cursor so it can glow as the
      // drop target. Only uniquely-typed components take part — the backend
      // component commands address instances by type name only.
      const nodes = graphRef.current?.nodes || [];
      const draggedNode = nodes.find((candidate) => candidate.id === dragNode.id);
      const plan = hookPlan(draggedNode, nodes);
      let nextTarget = null;
      if (plan?.active && point) {
        // Hit-test against the RENDERED positions (layout ∪ overrides), not the
        // bare auto-layout — a dragged or previously moved GameObject card must
        // accept drops where it is painted, not where it was laid out.
        for (const [nodeId, position] of mergedPositionsRef.current) {
          if (!position || !plan.validTargets.has(nodeId)) continue;
          if (point.x >= position.x && point.x <= position.x + position.width
            && point.y >= position.y && point.y <= position.y + position.height) {
            nextTarget = nodeId; // last match wins (topmost painted card)
          }
        }
      }
      setDropTargetId((current) => (current === nextTarget ? current : nextTarget));
    }
  }, [pan, pendingWire, dragGroup, resizeGroup, dragNode, view, svgWorldPoint, updateGroupBox]);

  const endPointer = useCallback(() => {
    setPan(null);
    setDragNode(null);
    setDropTargetId(null);
    setPendingWire(null);
    setPendingWireTargetId(null);
    setDragGroup(null);
    setResizeGroup(null);
  }, []);

  // Wire drag start (Phase 4): from an event pin's circle. Duplicate-typed
  // components never get here — their pins render disabled (writes bind the
  // first instance; the card already steers those edits to the inspector).
  const startWire = useCallback((node, pin, origin, event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    setActiveNodeId(node.id);
    setSelectedEdgeId('');
    event.currentTarget.setPointerCapture(event.pointerId);
    setPendingWire({
      sourceNodeId: node.id,
      propertyName: pin.propertyName,
      origin,
      cursorPoint: origin,
    });
  }, []);

  const startNodeDrag = useCallback((node, position, event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    const point = svgWorldPoint(event);
    if (!point) return;
    setActiveNodeId(node.id);
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragNode({
      id: node.id,
      offsetX: (point.x - position.x) * view.zoom,
      offsetY: (point.y - position.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  // --- tool actions -----------------------------------------------------------

  const handleSceneChange = useCallback((event) => {
    const scenePath = event.target.value;
    if (!scenePath || scenePath === activeScenePath) return;
    setError('');
    selfActivateRef.current = scenePath;
    // A scene switch invalidates every dragged position and disclosure.
    setOverrides({});
    setModes({});
    setFields({});
    setActiveNodeId('');
    sendCommand('scene.activate', { scenePath })
      .then((dto) => {
        if (!mountedRef.current || !dto) return;
        setActiveScenePath(dto.scenePath ?? scenePath);
        // Keep the in-flight marker set: the ActiveSceneChanged echo consumed
        // below completes the suppression window (see the subscription).
        return loadGraph();
      })
      .catch((failure) => {
        if (!mountedRef.current) return;
        selfActivateRef.current = null;
        setError(failureMessage(failure, `Failed to activate scene '${scenePath}'.`));
      });
  }, [activeScenePath, loadGraph]);

  const handleRefresh = useCallback(() => {
    setError('');
    void refreshAll();
  }, [refreshAll]);

  const cycleMode = useCallback((node) => {
    setModes((current) => {
      const mode = current[node.id] || 'collapsed';
      const next = mode === 'collapsed' ? 'summary' : mode === 'summary' ? 'expanded' : 'collapsed';
      return { ...current, [node.id]: next };
    });
  }, []);

  const selectNode = useCallback((node) => {
    setActiveNodeId(node.id);
    const entityGuid = node.entityGuid ? String(node.entityGuid) : '';
    if (!entityGuid || entityGuid === selectedEntityId) return;
    selfSelectionRef.current = entityGuid;
    sendCommand('selection.set', { id: entityGuid })
      .then((dto) => {
        if (!mountedRef.current) return;
        setSelectedEntityId(dto?.id ? String(dto.id) : '');
        selfSelectionRef.current = null;
      })
      .catch(() => {
        if (mountedRef.current) selfSelectionRef.current = null;
      });
  }, [selectedEntityId]);

  // --- mutations (Phase 3) ----------------------------------------------------
  //
  // Every structural edit routes through the existing scene commands —
  // entity.*, component.*, lifecycle.* — exactly what the hierarchy/inspector/
  // Managers & Systems tools issue. SceneGraphToolService stays read-only, and
  // the emitted SceneHierarchyChanged/SceneLifecycleChanged events refresh the
  // graph (and hierarchy/inspector) with no extra sync code. Play mode needs no
  // frontend gate: the dispatcher rejects mutating commands and the failure
  // surfaces in the tool's inline error line like any other command failure.

  const runMutation = useCallback((commandId, input, fallback) => {
    setError('');
    mutationEchoRef.current = Date.now();
    return sendCommand(commandId, input).catch((failure) => {
      mutationEchoRef.current = null;
      if (mountedRef.current) {
        setError(failureMessage(failure, fallback));
      }
      throw failure; // callers that chain sends stop after a failed step
    });
  }, []);

  // --- GameEvent wiring (Phase 4) ---------------------------------------------
  //
  // The write path is the inspector's own: property.set on the event property
  // with the 'targetId|componentTypeName|methodName' token. TryConvertGameEvent
  // discards the downstream halves whenever an upstream half changes, so
  // wiring always walks the same cascade the inspector's three dropdowns
  // commit — target, then component, then method. Deleting an edge sends an
  // empty value, which clears the whole triple exactly like the inspector's
  // "None" target option.
  //
  // property.set only emits PropertyChanged, which this tool treats as a
  // VALUES-only refresh — it never reloads edges or eventPins. That is why
  // every wiring write below fires an explicit structural loadGraph (also on
  // partial failure), and why the values-refresh path additionally schedules a
  // throttled structural reload when it re-reads a gameEvent row (an
  // inspector-authored wire must move the edges too, not just the card text).

  // Drop on a target component card → the method dropdown, filled from the
  // schema cascade the inspector's GameEvent row uses (property.get with the
  // gameEventComponentTypeName context returns the target type's zero-arg
  // void methods — no duplicated reflective scan).
  const openMethodPicker = useCallback((wire, targetNodeId, event) => {
    const nodes = graphRef.current?.nodes || [];
    const sourceNode = nodes.find((candidate) => candidate.id === wire.sourceNodeId);
    const targetNode = nodes.find((candidate) => candidate.id === targetNodeId);
    if (!sourceNode?.entityGuid || !targetNode?.entityGuid) return;
    pickerClickSuppressedUntilRef.current = Date.now() + PICKER_CLICK_SUPPRESS_MS;
    setTypePicker({
      kind: 'method',
      title: '',
      x: event.clientX,
      y: event.clientY,
      targetNodeId: null,
      filter: '',
      types: [],
      wire: {
        sourceNodeId: sourceNode.id,
        propertyName: wire.propertyName,
        sourceEntityGuid: sourceNode.entityGuid,
        sourceTypeName: sourceNode.typeName,
        targetNodeId: targetNode.id,
        targetEntityGuid: targetNode.entityGuid,
        targetTypeName: targetNode.typeName,
      },
    });
    sendCommand('property.get', {
      entityId: sourceNode.entityGuid,
      componentTypeName: sourceNode.typeName,
      propertyName: wire.propertyName,
      gameEventComponentTypeName: targetNode.typeName,
    }).then((value) => {
      if (!mountedRef.current) return;
      const choices = Array.isArray(value?.methodChoices) ? value.methodChoices : [];
      const current = String(value?.value ?? '').split('|')[2] || '';
      const methods = choices.includes(current) || !current
        ? choices
        : [current, ...choices]; // the serialized method stays selectable even if undeclared
      setTypePicker((current_) => (current_ && current_.kind === 'method'
        ? {
          ...current_,
          title: methods.length ? `WIRE EVENT → ${shortTypeName(targetNode.typeName)}` : 'NO METHODS AVAILABLE',
          types: methods.map((method) => ({ key: method, label: method, value: method })),
        }
        : current_));
      if (methods.length === 0) {
        setError(`'${shortTypeName(targetNode.typeName)}' exposes no zero-arg void methods to wire.`);
      }
    }).catch((failure) => {
      if (!mountedRef.current) return;
      setTypePicker(null);
      setError(failureMessage(failure, 'Failed to list methods.'));
    });
  }, []);

  const wireEventProperty = useCallback(async (wire, methodName) => {
    const base = {
      entityId: wire.sourceEntityGuid,
      componentTypeName: wire.sourceTypeName,
      propertyName: wire.propertyName,
    };
    try {
      await runMutation('property.set', { ...base, rawValue: `${wire.targetEntityGuid}||` }, 'Failed to wire the event target.');
      await runMutation('property.set', { ...base, rawValue: `${wire.targetEntityGuid}|${wire.targetTypeName}|` }, 'Failed to wire the event component.');
      await runMutation('property.set', { ...base, rawValue: `${wire.targetEntityGuid}|${wire.targetTypeName}|${methodName}` }, 'Failed to wire the event method.');
    } catch {
      // A partial wire (target committed, component/method rejected) changed
      // the serialized triple just the same — reflect it and re-validate, then
      // let the inline error line explain the failed step.
      void loadGraph();
      return;
    }
    void loadGraph();
  }, [runMutation, loadGraph]);

  // --- destructive-action toast (Phase 5) ---------------------------------------
  //
  // No toast system exists elsewhere in the frontend (checked), so this is a
  // minimal inline element styled after the tool's context menu. The undo is
  // in-session only: it re-sets the previous triple through the same 3-step
  // property.set cascade wiring uses — no scene undo integration, because the
  // property.set itself is already undoable by the scene's own undo stack.
  const showToast = useCallback((message, undo) => {
    setToast({ id: (toastSeqRef.current += 1), message, undo: undo || null });
  }, []);

  const dismissToast = useCallback(() => setToast(null), []);

  useEffect(() => {
    if (!toast) return undefined;
    const timer = setTimeout(() => {
      setToast((current) => (current?.id === toast.id ? null : current));
    }, TOAST_DURATION_MS);
    return () => clearTimeout(timer);
  }, [toast]);

  // Deleting an edge = clearing the triple: one empty property.set, matching
  // the inspector's target "None" (TryConvertGameEvent clears the component
  // and method halves whenever the target half resets). Phase 5: the cleared
  // triple is known in-session (it is the edge payload), so a fully wired edge
  // gets an Undo toast that re-sets it through the same cascade wireEventProperty
  // walks — a partially wired triple cannot be restored by the cascade and
  // stays undo-less.
  const clearEventWire = useCallback((edge) => {
    setContextMenu(null);
    setSelectedEdgeId('');
    const sourceNode = (graphRef.current?.nodes || []).find((candidate) => candidate.id === edge.from);
    if (!sourceNode?.entityGuid || !edge.sourceProperty) return;
    const previous = {
      sourceNodeId: sourceNode.id,
      propertyName: edge.sourceProperty,
      sourceEntityGuid: sourceNode.entityGuid,
      sourceTypeName: sourceNode.typeName,
      targetEntityGuid: edge.targetGameObjectId,
      targetTypeName: edge.targetComponentTypeName,
      methodName: edge.methodName,
    };
    const restorable = Boolean(
      previous.targetEntityGuid && previous.targetTypeName && previous.methodName);
    runMutation('property.set', {
      entityId: sourceNode.entityGuid,
      componentTypeName: sourceNode.typeName,
      propertyName: edge.sourceProperty,
      rawValue: '',
    }, 'Failed to clear the event.').then(() => {
      showToast(
        `Event wire cleared (${previous.methodName || 'no method'} on ${shortTypeName(previous.targetTypeName)})`,
        restorable
          ? () => {
            void wireEventProperty(previous, previous.methodName);
            dismissToast();
          }
          : null);
      void loadGraph();
    }).catch(() => {});
  }, [runMutation, loadGraph, showToast, dismissToast, wireEventProperty]);

  // Drag-to-rehook. `component.add` instantiates a FRESH component with
  // constructor defaults (EditorSceneSession.AddComponent) — it does not move
  // the old instance — so between the attach and the detach the old instance's
  // field values are replayed onto the new one through the existing
  // property.get/property.set write path:
  //   1. component.add on the target (attach first so a later failure can
  //      never delete the component; worst case it exists on both GameObjects
  //      and the inline error line says so),
  //   2. sweep the source's fields (scenegraph.get + property.describe +
  //      property.get) and property.set each replayable value on the target,
  //   3. component.remove on the source (failure already surfaced by
  //      runMutation; the duplicated instance is the visible consequence).
  // Replay policy mirrors the card's own edit classification: a field is
  // replayed only when it is visible (ShowIf parity), not read-only (schema or
  // live value DTO), and hosts a widget the card can edit (editableWidgetFor).
  // Everything else — read-only rows, hidden-by-condition rows, complex widgets
  // (GameEvent cascades, color/asset/entity pickers, collections, flagsMask,
  // enumButtons, angle/radial) — keeps the fresh instance's default. Values
  // round-trip as invariant strings (PropertySchemaService's value formatter /
  // TryConvert accept the same token both ways), so the swept value is sent
  // back verbatim. Individual failed writes never abort the rehook (the
  // component is attached by then); failures and policy skips are summarized
  // in the inline error line.
  //
  // Order constraint: this MUST stay declared above onPointerUp — its deps
  // array is evaluated during the render pass, so any useCallback listed there
  // has to be initialized first (a deps TDZ here crashes the tool on mount;
  // the render smoke mounts SceneGraphTool precisely to catch that).
  const rehookComponent = useCallback(async (node, targetNode) => {
    const typeName = String(node.typeName || '');
    if (!typeName || !node.entityGuid || !targetNode?.entityGuid) return;
    if (targetNode.entityGuid === node.entityGuid) return;
    try {
      await runMutation('component.add', {
        entityId: targetNode.entityGuid,
        componentType: typeName,
      }, `Failed to attach '${typeName}' to '${targetNode.name || 'GameObject'}'.`);
    } catch {
      return; // nothing was removed — the card simply stays where it was
    }

    // Sweep the old instance's values in bounded chunks (the same loader the
    // cards use). A failed read means that field cannot be replayed — the new
    // instance keeps its default for it.
    const replayFailures = [];
    const policySkips = [];
    let rows = [];
    try {
      const detail = await sendCommand('scenegraph.get', { id: node.id });
      const schema = await sendCommand('property.describe', {
        typeName: detail.componentTypeName,
      });
      const browsable = (schema?.fields || []).filter((field) => field.browsable);
      const swept = await mapBounded(browsable, (field) => sendCommand('property.get', {
        entityId: detail.entityId,
        componentTypeName: detail.componentTypeName,
        propertyName: field.name,
      }).then(
        (value) => ({ field, value }),
        () => null,
      ));
      rows = swept.filter(Boolean).map(({ field, value }) => ({
        name: field.name,
        field,
        readOnly: Boolean(value?.readOnly || field.readOnly || field.layout?.readOnly),
        allowedValues: Array.isArray(value?.allowedValues)
          ? value.allowedValues
          : Array.isArray(field.allowedValues) ? field.allowedValues : null,
        value: value?.value ?? '',
        error: false,
      }));
    } catch {
      policySkips.push('(field sweep failed)');
    }

    for (const row of rows.filter((candidate) => {
      if (!isFieldVisible(candidate.field, rows)) return false; // hidden: leave default
      if (candidate.readOnly || !editableWidgetFor(candidate)) {
        policySkips.push(candidate.name);
        return false;
      }
      return true;
    })) {
      try {
        await sendCommand('property.set', {
          entityId: targetNode.entityGuid,
          componentTypeName: typeName,
          propertyName: row.name,
          rawValue: String(row.value ?? ''),
        });
      } catch {
        replayFailures.push(row.name);
      }
    }

    // Surface the sweep outcome after the final mutation send (runMutation
    // clears the error line at the start of each send).
    const summarize = (label, names) => (names.length
      ? `Re-hooked '${typeName}' — ${label}: ${names.join(', ')}.`
      : '');
    let detachFailure = null;
    try {
      await runMutation('component.remove', {
        entityId: node.entityGuid,
        componentType: typeName,
      }, `Failed to detach '${typeName}' from its previous GameObject.`);
    } catch (failure) {
      detachFailure = failureMessage(failure, `Failed to detach '${typeName}'.`);
    }

    // Carry the dropped card's position to the rebuilt node id explicitly —
    // `comp:<targetGuid>:<Type>` is exactly the id the projection rebuilds
    // (component.add rejects duplicate types, so no `#n` suffix exists yet).
    const newNodeId = `comp:${targetNode.entityGuid}:${typeName}`;
    setOverrides((current) => {
      const position = current[node.id];
      if (position === undefined) return current;
      const next = { ...current };
      delete next[node.id];
      next[newNodeId] = position;
      return next;
    });

    const summary = replayFailures.length
      ? summarize('failed to copy', replayFailures)
      : summarize('kept defaults (read-only or not editable here)', policySkips);
    if (mountedRef.current) {
      setError(detachFailure
        ? (summary ? `${detachFailure} ${summary}` : detachFailure)
        : summary);
    }
  }, [runMutation]);

  // Pointer release finishes either drag. Sits after rehookComponent (hook
  // drag) and openMethodPicker (wire drop) because those callbacks must be
  // initialized before this deps array evaluates — see the order constraint
  // on rehookComponent above.
  const onPointerUp = useCallback((event) => {
    const hooking = dragNode && dropTargetId;
    const wiring = pendingWire && pendingWireTargetId;
    setPan(null);
    setDragNode(null);
    setDropTargetId(null);
    setPendingWire(null);
    setPendingWireTargetId(null);
    setDragGroup(null);
    setResizeGroup(null);
    if (hooking) {
      const nodes = graphRef.current?.nodes || [];
      const draggedNode = nodes.find((candidate) => candidate.id === dragNode.id);
      const targetNode = nodes.find((candidate) => candidate.id === dropTargetId);
      const plan = hookPlan(draggedNode, nodes);
      if (plan?.active && plan.validTargets.has(dropTargetId) && targetNode?.kind === 'gameObject') {
        void rehookComponent(draggedNode, targetNode);
      }
      return;
    }
    if (wiring) {
      void openMethodPicker(pendingWire, pendingWireTargetId, event);
    }
  }, [dragNode, dropTargetId, pendingWire, pendingWireTargetId, rehookComponent, openMethodPicker]);

  const addGameObject = useCallback(() => {
    void runMutation('entity.add', { name: 'New GameObject' }, 'Failed to add the GameObject.');
  }, [runMutation]);

  // The add-type picker fetches its list at open so it is always current:
  // component types mirror the inspector's add-component dropdown
  // (component.types.list, already-attached entries disabled — component.add
  // rejects a second instance of a type), systems/managers mirror the Managers
  // & Systems tool (lifecycle.list available* lists, already-added entries
  // disabled).
  const openTypePicker = useCallback((kind, x, y, targetNodeId) => {
    setContextMenu(null);
    setTypePicker({ kind, title: '', x, y, targetNodeId, types: [], filter: '' });
    const target = targetNodeId
      ? (graphRef.current?.nodes || []).find((node) => node.id === targetNodeId)
      : null;
    const attached = new Set((target?.componentTypeNames || [])
      .map((name) => String(name).toLowerCase()));
    const isAttached = (typeName) => attached.has(String(typeName || '').toLowerCase())
      || attached.has(shortTypeName(typeName).toLowerCase());
    const fetchTypes = kind === 'component'
      ? sendCommand('component.types.list').then((dto) => ({
        title: 'ADD COMPONENT',
        types: (Array.isArray(dto?.types) ? dto.types : []).map((type) => {
          const value = type.fullName || type.name;
          const alreadyAttached = Boolean(target?.entityGuid)
            && (isAttached(type.name) || isAttached(type.fullName));
          return {
            key: value,
            label: shortTypeName(type.name),
            value,
            disabled: alreadyAttached,
            disabledLabel: 'already attached',
          };
        }),
      }))
      : sendCommand('lifecycle.list').then((dto) => {
        const list = kind === 'system' ? dto?.availableSystems : dto?.availableManagers;
        const command = kind === 'system' ? 'lifecycle.addSystem' : 'lifecycle.addManager';
        return {
          title: kind === 'system' ? 'ADD SYSTEM' : 'ADD MANAGER',
          types: (Array.isArray(list) ? list : []).map((type) => ({
            key: type.fullName,
            label: type.name,
            value: type.fullName,
            disabled: Boolean(type.alreadyAdded),
            disabledLabel: 'already added',
            command,
          })),
        };
      });
    fetchTypes
      .then((result) => {
        if (!mountedRef.current) return;
        setTypePicker((current) => (current && current.kind === kind
          ? { ...current, title: result.title, types: result.types }
          : current));
      })
      .catch((failure) => {
        if (!mountedRef.current) return;
        setTypePicker(null);
        setError(failureMessage(failure, 'Failed to list types.'));
      });
  }, []);

  // Type-picker keyboard support (L4): the filter input owns focus on open,
  // ↑/↓ move the highlight across enabled rows (wrapping), Enter commits the
  // highlighted row. -1 means "auto": the first enabled visible row.
  const movePickerHighlight = useCallback((delta) => {
    if (!typePicker) return;
    const needle = typePicker.filter.trim().toLowerCase();
    const visible = typePicker.types.filter((entry) => !needle
      || entry.label.toLowerCase().includes(needle)
      || String(entry.value).toLowerCase().includes(needle));
    const enabled = visible
      .map((entry, index) => (entry.disabled ? -1 : index))
      .filter((index) => index >= 0);
    if (enabled.length === 0) return;
    const startIndex = pickerHighlight >= 0 && pickerHighlight < visible.length
      ? pickerHighlight
      : enabled[0];
    const position = enabled.indexOf(startIndex);
    const next = position < 0
      ? (delta > 0 ? enabled[0] : enabled[enabled.length - 1])
      : enabled[(position + delta + enabled.length) % enabled.length];
    setPickerHighlight(next);
  }, [typePicker, pickerHighlight]);

  const activePickerEntry = (() => {
    if (!typePicker) return null;
    const needle = typePicker.filter.trim().toLowerCase();
    const visible = typePicker.types.filter((entry) => !needle
      || entry.label.toLowerCase().includes(needle)
      || String(entry.value).toLowerCase().includes(needle));
    if (visible.length === 0) return null;
    const index = pickerHighlight >= 0 && pickerHighlight < visible.length
      ? pickerHighlight
      : visible.findIndex((entry) => !entry.disabled);
    return index >= 0 ? { entry: visible[index], index } : null;
  })();

  const pickType = useCallback((entry) => {
    if (!typePicker || entry.disabled) return;
    const picker = typePicker;
    setTypePicker(null);
    if (picker.kind === 'method') {
      void wireEventProperty(picker.wire, entry.value);
      return;
    }
    if (picker.kind === 'component') {
      const target = (graphRef.current?.nodes || [])
        .find((node) => node.id === picker.targetNodeId);
      if (!target?.entityGuid) return;
      void runMutation('component.add', {
        entityId: target.entityGuid,
        componentType: entry.value,
      }, `Failed to attach '${entry.label}'.`);
      return;
    }
    void runMutation(entry.command, { typeName: entry.value }, `Failed to add '${entry.label}'.`);
  }, [typePicker, runMutation, wireEventProperty]);

  // Removing a component detaches that instance from the scene (components
  // cannot exist unowned, so "disconnect" and "delete" are the same write):
  // component.remove, exactly what the inspector's remove button issues. Game
  // events on OTHER components that point at this type are left as-is — the
  // backend performs no cascade-clear on component.remove and the inspector
  // adds none, so the graph mirrors that behavior instead of inventing extra
  // clearing logic.
  const removeComponent = useCallback((node) => {
    const typeName = String(node.typeName || '');
    const nodes = graphRef.current?.nodes || [];
    const owner = nodes.find((candidate) => candidate.id === node.ownerId);
    if (typeName === 'TransformComponent') {
      setError('TransformComponent cannot be removed.');
      return;
    }
    if (!isUniquelyTypedComponent(node, nodes)) {
      setError(`'${typeName}' appears more than once on this GameObject — duplicate-typed components cannot be targeted by name from any tool (component commands address instances by type only).`);
      return;
    }
    setContextMenu(null);
    if (!window.confirm(
      `Remove '${typeName}' from '${owner?.name || 'GameObject'}'?`)) return;
    void runMutation('component.remove', {
      entityId: node.entityGuid,
      componentType: typeName,
    }, `Failed to remove '${typeName}'.`);
  }, [runMutation]);

  // GameObject delete via entity.delete, matching the hierarchy tool's
  // command; the graph adds a confirm because the delete destroys component
  // state — and any GameEvents those components own — along with the node's
  // membership edges (backend also cascades to child objects).
  const deleteGameObject = useCallback((node) => {
    setContextMenu(null);
    const componentCount = (node.componentTypeNames?.length || 0);
    const confirmed = window.confirm(componentCount > 0
      ? `Delete '${node.name || 'GameObject'}'?\n\nIts ${componentCount} component(s) — and any GameEvents they own — are destroyed with it, along with its child objects.`
      : `Delete '${node.name || 'GameObject'}'?`);
    if (!confirmed) return;
    void runMutation('entity.delete', { id: node.entityGuid }, 'Failed to delete the entity.');
  }, [runMutation]);

  // System/manager removal: same commands the Managers & Systems tool issues.
  // Core systems are rejected server-side ("core systems cannot be added or
  // removed") and surface in the inline error line, so no client-side copy of
  // the removable flag is kept.
  const removeLifecycleNode = useCallback((node) => {
    setContextMenu(null);
    const command = node.kind === 'system' ? 'lifecycle.removeSystem' : 'lifecycle.removeManager';
    void runMutation(command, { typeName: node.typeName }, `Failed to remove '${node.name}'.`);
  }, [runMutation]);

  // --- inline rename ----------------------------------------------------------

  const startRename = useCallback((node) => {
    if (node?.kind !== 'gameObject') return;
    setContextMenu(null);
    renameCancelledRef.current = false;
    setRenaming({ nodeId: node.id, value: node.name || '' });
  }, []);

  const commitRename = useCallback((node) => {
    if (renameCancelledRef.current) {
      renameCancelledRef.current = false;
      setRenaming(null);
      return;
    }
    const name = String(renaming?.value ?? '').trim();
    setRenaming(null);
    if (!node || name === node.name) return;
    if (!name) {
      setError('Entity name cannot be empty.');
      return;
    }
    void runMutation('entity.rename', { id: node.entityGuid, name }, 'Failed to rename the entity.');
  }, [renaming, runMutation]);

  const cancelRename = useCallback(() => {
    renameCancelledRef.current = true;
    setRenaming(null);
  }, []);

  useEffect(() => {
    if (!renaming) return;
    renameInputRef.current?.focus();
    renameInputRef.current?.select();
  }, [renaming?.nodeId]);

  // F2 renames the active GameObject node (double-click on its header does too).
  useEffect(() => {
    const onKeyDown = (event) => {
      if (event.key !== 'F2' || !activeNodeId || renaming) return;
      const node = (graphRef.current?.nodes || [])
        .find((candidate) => candidate.id === activeNodeId);
      if (node?.kind === 'gameObject') {
        event.preventDefault();
        startRename(node);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [activeNodeId, renaming, startRename]);

  // Delete clears the selected GameEvent edge (click the edge, then Delete) —
  // or, with no edge selected, deletes the selected comment box (Phase 5).
  // Editing state guards keep Delete inside a rename/box-title input local.
  useEffect(() => {
    const onKeyDown = (event) => {
      if (event.key !== 'Delete' && event.key !== 'Backspace') return;
      if (renaming || editingGroupTitle) return;
      if (selectedEdgeId) {
        const edge = (graphRef.current?.edges || [])
          .find((candidate) => candidate.kind === 'gameEvent' && eventEdgeKey(candidate) === selectedEdgeId);
        if (!edge) {
          setSelectedEdgeId('');
          return;
        }
        event.preventDefault();
        clearEventWire(edge);
        return;
      }
      if (selectedGroupId) {
        event.preventDefault();
        deleteGroupBox(selectedGroupId);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [selectedEdgeId, selectedGroupId, renaming, editingGroupTitle, clearEventWire, deleteGroupBox]);

  // --- context menu / picker dismissal (HierarchyTool pattern) -----------------

  // Popup dismissal / picker click-suppression: after a wire drop the method
  // picker opens from onPointerUp, and the interaction's trailing synthetic
  // click must not close it the instant it opens (same self-echo idea as the
  // activation marker). Escape always closes.
  const pickerClickSuppressedUntilRef = useRef(0);

  useEffect(() => {
    if (!contextMenu && !typePicker && !editingGroupTitle) return undefined;
    const close = () => {
      setContextMenu(null);
      setTypePicker(null);
      setEditingGroupTitle(null); // Escape cancels a box-title edit too (conventions)
    };
    const onClick = () => {
      if (Date.now() < pickerClickSuppressedUntilRef.current) return;
      close();
    };
    const onKeyDown = (event) => {
      if (event.key === 'Escape') close();
    };
    window.addEventListener('click', onClick);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('click', onClick);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [contextMenu, typePicker, editingGroupTitle]);

  const openContextMenu = useCallback((event, node, group = null) => {
    event.preventDefault();
    event.stopPropagation();
    if (node) {
      selectNode(node);
      setContextMenu({ x: event.clientX, y: event.clientY, nodeId: node.id, edge: null, group: null });
      return;
    }
    if (group) {
      setSelectedGroupId(group.id);
      setContextMenu({ x: event.clientX, y: event.clientY, nodeId: null, edge: null, group });
      return;
    }
    setContextMenu({ x: event.clientX, y: event.clientY, nodeId: null, edge: null, group: null });
  }, [selectNode]);

  const contextTarget = contextMenu?.nodeId
    ? (graph?.nodes || []).find((node) => node.id === contextMenu.nodeId)
    : null;

  // Popup clamping (M3): both fixed-position panels measure themselves after
  // open (and after their content size settles) and shift back inside the
  // viewport when the cursor was near an edge.
  useLayoutEffect(() => {
    const element = contextMenuRef.current;
    if (!element || !contextMenu) return;
    const clamped = clampPopupPosition(contextMenu, element.getBoundingClientRect());
    if (clamped.x !== contextMenu.x || clamped.y !== contextMenu.y) {
      setContextMenu((current) => (current ? { ...current, x: clamped.x, y: clamped.y } : current));
    }
  }, [contextMenu?.x, contextMenu?.y, contextMenu?.nodeId, contextTarget?.kind]);

  useLayoutEffect(() => {
    const element = typePickerRef.current;
    if (!element || !typePicker) return;
    const clamped = clampPopupPosition(typePicker, element.getBoundingClientRect());
    if (clamped.x !== typePicker.x || clamped.y !== typePicker.y) {
      setTypePicker((current) => (current ? { ...current, x: clamped.x, y: clamped.y } : current));
    }
  }, [typePicker?.x, typePicker?.y, typePicker?.kind, typePicker?.title, typePicker?.types.length]);

  // Type-picker focus + keyboard highlight bookkeeping (L4): the filter input
  // takes focus when a picker opens, the highlight resets to "auto" whenever
  // the list or filter changes, and the highlighted row scrolls into view.
  useEffect(() => {
    if (!typePicker) return;
    typeFilterRef.current?.focus();
  }, [typePicker?.kind]);

  useEffect(() => {
    setPickerHighlight(-1); // -1 = auto: first enabled visible row
  }, [typePicker?.kind, typePicker?.filter, typePicker?.types.length]);

  useEffect(() => {
    if (!typePicker) return;
    const row = typeListRef.current?.querySelector('[data-highlight="true"]');
    row?.scrollIntoView({ block: 'nearest' });
    // typePicker is a dep because filter keystrokes swap row identity while the
    // highlighted index can stay constant.
  }, [activePickerEntry?.index, typePicker]);

  // --- search -----------------------------------------------------------------

  const searchMatches = useMemo(() => {
    const needle = search.trim().toLowerCase();
    if (!needle || !graph) return [];
    return graph.nodes
      .filter((node) => `${node.name} ${node.typeName}`.toLowerCase().includes(needle))
      .map((node) => node.id);
  }, [search, graph]);

  const handleSearchKeyDown = useCallback((event) => {
    if (event.key !== 'Enter' || searchMatches.length === 0) return;
    event.preventDefault();
    const index = searchIndex % searchMatches.length;
    const nodeId = searchMatches[index];
    centerOnNode(nodeId);
    setActiveNodeId(nodeId);
    setSearchIndex(searchIndex + 1);
  }, [searchIndex, searchMatches, centerOnNode]);

  // --- render -----------------------------------------------------------------

  const nodes = graph?.nodes || [];
  const positions = useMemo(() => {
    const merged = new Map(layout);
    for (const [id, override] of Object.entries(overrides)) {
      const base = merged.get(id);
      merged.set(id, base ? { ...base, x: override.x, y: override.y } : null);
    }
    return merged;
  }, [layout, overrides]);

  // Keep the ref twin of the rendered positions in sync for coordinate
  // consumers that run outside the render pass (pointer hit-testing,
  // selection-driven centering).
  useEffect(() => {
    mergedPositionsRef.current = positions;
  }, [positions]);

  const nodesById = useMemo(
    () => new Map(nodes.map((node) => [node.id, node])),
    [nodes]);

  // Edge fan-out (Phase 5): edges whose target ports land on the same spot —
  // overlapping dragged cards, or several pins wired to one target — bend apart
  // by a deterministic offset. The cluster is keyed on the target card's
  // quantized position and each member's index is fixed by a stable sort
  // (source property, then source id), so routing is identical across reloads
  // and costs one pass over the edges. Membership edges in the normal stacked
  // layout have distinct targets and never cluster, so the untouched look
  // stays untouched.
  const edgeFan = useMemo(() => {
    const fan = new Map();
    const clusters = new Map(); // quantized target cell -> edges
    for (const edge of graph?.edges || []) {
      const position = positions.get(edge.to);
      if (!position) continue;
      const cell = `${Math.round(position.x / 12)},${Math.round(position.y / 12)}`;
      const list = clusters.get(cell);
      if (list) list.push(edge);
      else clusters.set(cell, [edge]);
    }
    for (const list of clusters.values()) {
      if (list.length < 2) continue;
      list.sort((a, b) => String(a.sourceProperty || '').localeCompare(
        String(b.sourceProperty || ''), undefined, { sensitivity: 'variant' })
        || String(a.from).localeCompare(String(b.from), undefined, { sensitivity: 'variant' }));
      list.forEach((edge, index) => fan.set(eventEdgeKey(edge), { index, total: list.length }));
    }
    return fan;
  }, [graph, positions]);

  // --- minimap (Phase 5) --------------------------------------------------------
  //
  // Bounds fit the node cards plus comment boxes into the corner box with world
  // padding; recomputed only when positions/groups change. The viewport rect is
  // two multiplies — no per-frame work beyond what the tool already renders.
  const minimap = useMemo(() => {
    if (!graph?.isLoaded) return null;
    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    for (const position of positions.values()) {
      if (!position) continue;
      minX = Math.min(minX, position.x);
      minY = Math.min(minY, position.y);
      maxX = Math.max(maxX, position.x + position.width);
      maxY = Math.max(maxY, position.y + position.height);
    }
    for (const box of groups) {
      minX = Math.min(minX, box.x);
      minY = Math.min(minY, box.y);
      maxX = Math.max(maxX, box.x + box.width);
      maxY = Math.max(maxY, box.y + box.height);
    }
    if (!Number.isFinite(minX)) return null;
    const pad = 240; // world px around the graph so edge dots never touch the rim
    const width = Math.max(1, maxX - minX + pad * 2);
    const height = Math.max(1, maxY - minY + pad * 2);
    const scale = Math.min(
      (MINIMAP_WIDTH - MINIMAP_PAD * 2) / width,
      (MINIMAP_HEIGHT - MINIMAP_PAD * 2) / height);
    return { minX, minY, scale };
  }, [graph?.isLoaded, positions, groups]);

  const minimapDots = useMemo(() => {
    if (!minimap) return [];
    const dots = [];
    for (const [nodeId, position] of positions) {
      if (!position) continue;
      const node = nodesById.get(nodeId);
      if (!node) continue;
      dots.push({
        key: nodeId,
        x: MINIMAP_PAD + (position.x + position.width / 2 - minimap.minX) * minimap.scale,
        y: MINIMAP_PAD + (position.y + position.height / 2 - minimap.minY) * minimap.scale,
        color: KIND_COLOR[node.kind] || 'var(--t2d-text-muted)',
      });
    }
    return dots;
  }, [minimap, positions, nodesById]);

  const minimapViewport = minimap
    ? {
      x: MINIMAP_PAD + (view.x - minimap.minX) * minimap.scale,
      y: MINIMAP_PAD + (view.y - minimap.minY) * minimap.scale,
      width: (canvasSize.width / view.zoom) * minimap.scale,
      height: (canvasSize.height / view.zoom) * minimap.scale,
    }
    : null;

  const minimapDragRef = useRef(false);

  const centerViewOn = useCallback((worldX, worldY) => {
    setView((current) => ({
      zoom: current.zoom,
      x: worldX - canvasSizeRef.current.width / 2 / current.zoom,
      y: worldY - canvasSizeRef.current.height / 2 / current.zoom,
    }));
  }, []);

  const minimapWorldPoint = useCallback((event) => {
    if (!minimap) return null;
    const rect = event.currentTarget.getBoundingClientRect();
    if (!minimap.scale) return null;
    return {
      x: minimap.minX + (event.clientX - rect.left - MINIMAP_PAD) / minimap.scale,
      y: minimap.minY + (event.clientY - rect.top - MINIMAP_PAD) / minimap.scale,
    };
  }, [minimap]);

  const onMinimapPointerDown = useCallback((event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    event.currentTarget.setPointerCapture(event.pointerId);
    minimapDragRef.current = true;
    const point = minimapWorldPoint(event);
    if (point) centerViewOn(point.x, point.y);
  }, [minimapWorldPoint, centerViewOn]);

  const onMinimapPointerMove = useCallback((event) => {
    if (!minimapDragRef.current) return;
    const point = minimapWorldPoint(event);
    if (point) centerViewOn(point.x, point.y);
  }, [minimapWorldPoint, centerViewOn]);

  const onMinimapPointerEnd = useCallback(() => {
    minimapDragRef.current = false;
  }, []);

  // Membership-drag visuals: one plan per render while a component card is
  // dragged. Valid GameObject targets glow, the owner and already-typed targets
  // dim, and everything else recedes.
  const dragHook = useMemo(() => {
    if (!dragNode) return null;
    const draggedNode = nodesById.get(dragNode.id);
    if (draggedNode?.kind !== 'component') return null;
    return { plan: hookPlan(draggedNode, nodes), draggedId: draggedNode.id };
  }, [dragNode, nodesById, nodes]);

  // Validation badges (Phase 4): findings keyed to what they anchor — an edge
  // (backend edgeId), a pin (`nodeId:propertyName`), or a node header. Only
  // node/pin-keyed issues with a property-less anchor badge the node itself.
  const issuesByEdge = useMemo(() => {
    const map = new Map();
    for (const issue of issues) {
      if (!issue.edgeId) continue;
      if (!map.has(issue.edgeId)) map.set(issue.edgeId, []);
      map.get(issue.edgeId).push(issue);
    }
    return map;
  }, [issues]);

  const issuesByPin = useMemo(() => {
    const map = new Map();
    for (const issue of issues) {
      if (issue.edgeId || !issue.propertyName || !issue.nodeId) continue;
      const key = pinIssueKey(issue.nodeId, issue.propertyName);
      if (!map.has(key)) map.set(key, []);
      map.get(key).push(issue);
    }
    return map;
  }, [issues]);

  const issuesByNode = useMemo(() => {
    const map = new Map();
    for (const issue of issues) {
      if (issue.edgeId || issue.propertyName || !issue.nodeId) continue;
      if (!map.has(issue.nodeId)) map.set(issue.nodeId, []);
      map.get(issue.nodeId).push(issue);
    }
    return map;
  }, [issues]);

  const issueTally = useMemo(() => issues.reduce(
    (tally, issue) => {
      if (issue.severity === 'error') tally.errors += 1;
      else tally.warnings += 1;
      return tally;
    },
    { errors: 0, warnings: 0 }), [issues]);

  const searchNeedle = search.trim().toLowerCase();
  const isMatch = useCallback((node) => (
    !searchNeedle || `${node.name} ${node.typeName}`.toLowerCase().includes(searchNeedle)
  ), [searchNeedle]);

  // Group/comment box (Phase 5): subtle theme-token fill at low opacity,
  // rounded corners, hover title bar, resize handle — all painted BEFORE the
  // edges and cards so boxes never intercept node/pin/edge interactions.
  const renderGroupBox = (box) => {
    const selected = selectedGroupId === box.id;
    const editing = editingGroupTitle?.id === box.id;
    return (
      <g key={box.id} className={selected ? 'scene-graph-group is-selected' : 'scene-graph-group'}>
        <title>
          {`${box.title || 'Comment'} — drag to move, double-click the title to edit, right-click for actions`}
        </title>
        <rect
          x={box.x}
          y={box.y}
          width={box.width}
          height={box.height}
          rx={10}
          style={{
            fill: 'var(--bg-surface)',
            fillOpacity: 0.14,
            stroke: selected ? 'var(--t2d-amber)' : 'var(--border-subtle)',
            strokeWidth: selected ? 2 : 1,
            cursor: 'move',
            filter: selected ? 'drop-shadow(0 0 5px var(--t2d-amber))' : undefined,
            transition: 'stroke 120ms ease',
          }}
          onPointerDown={(event) => startGroupBoxDrag(box, event)}
          onContextMenu={(event) => openContextMenu(event, null, box)}
          onDoubleClick={(event) => event.stopPropagation()}
        />
        {/* Title bar with a slightly stronger wash; the hit rect on top of it
            carries the drag + title-edit interactions. */}
        <rect
          x={box.x}
          y={box.y}
          width={box.width}
          height={GROUP_TITLE_HEIGHT}
          rx={10}
          style={{ fill: 'var(--bg-input)', fillOpacity: 0.35, pointerEvents: 'none' }}
        />
        {editing ? (
          <foreignObject
            x={box.x + 8}
            y={box.y + 1}
            width={Math.max(60, box.width - 16)}
            height={GROUP_TITLE_HEIGHT - 2}
            style={{ pointerEvents: 'auto' }}
            onPointerDown={(event) => event.stopPropagation()}
            onClick={(event) => event.stopPropagation()}
          >
            <div xmlns="http://www.w3.org/1999/xhtml" style={{ height: '100%' }}>
              <input
                className="sg-rename-input"
                aria-label="Comment box title"
                autoFocus
                value={editingGroupTitle.value}
                onChange={(event) => setEditingGroupTitle((current) => (
                  current && current.id === box.id
                    ? { ...current, value: event.target.value }
                    : current))}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    commitGroupTitle(box);
                  }
                  if (event.key === 'Escape') cancelGroupTitleEdit();
                }}
                onBlur={() => commitGroupTitle(box)}
              />
            </div>
          </foreignObject>
        ) : (
          <>
            <text
              x={box.x + 10}
              y={box.y + 15}
              fontSize={11}
              fontWeight={600}
              style={{ pointerEvents: 'none', fill: 'var(--t2d-amber)' }}
            >
              {clampText(box.title || 'Comment', Math.max(4, Math.floor((box.width - 24) / 6.2)))}
            </text>
            <rect
              x={box.x}
              y={box.y}
              width={box.width}
              height={GROUP_TITLE_HEIGHT}
              rx={10}
              style={{ fill: 'transparent', cursor: 'text' }}
              onPointerDown={(event) => startGroupBoxDrag(box, event)}
              onDoubleClick={(event) => {
                event.stopPropagation();
                startGroupTitleEdit(box);
              }}
            />
          </>
        )}
        {/* Resize handle (bottom-right). */}
        <rect
          x={box.x + box.width - 11}
          y={box.y + box.height - 11}
          width={9}
          height={9}
          rx={2}
          style={{ fill: 'var(--bg-panel)', stroke: 'var(--border-subtle)', cursor: 'nwse-resize' }}
          onPointerDown={(event) => startGroupResize(box, event)}
          onDoubleClick={(event) => event.stopPropagation()}
        />
      </g>
    );
  };

  const renderEdge = (edge) => {
    if (edge.kind === 'gameEvent') return renderGameEventEdge(edge);
    const from = positions.get(edge.from);
    const to = positions.get(edge.to);
    const fromNode = nodesById.get(edge.from);
    if (!from || !to || !fromNode) return null;
    // Membership edges run from the owner's underside to the component's top,
    // aligned on the owner's indent line so stacks read as one column. Edges
    // whose endpoints coincide (overlapping dragged cards) fan apart by their
    // deterministic cluster offset (Phase 5).
    const x1 = from.x + 14;
    const y1 = from.y + from.height;
    const x2 = to.x + 14;
    const y2 = to.y;
    const style = EDGE_STYLES[edge.kind] || EDGE_STYLES.membership;
    const bow = fanOffset(edgeFan.get(eventEdgeKey(edge)));
    const vertical = Math.abs(y2 - y1) >= Math.abs(x2 - x1);
    const path = vertical
      ? `M ${x1} ${y1} C ${x1 + bow} ${y1 + 8}, ${x2 + bow} ${y2 - 8}, ${x2} ${y2}`
      : `M ${x1} ${y1} C ${x1} ${y1 + bow}, ${x2} ${y2 + bow}, ${x2} ${y2}`;
    // Port dots bookend membership edges, reusing GraphEditorTool's port
    // language (colored circle, bg-input ring). They are static markers for
    // now — real wiring interaction arrives with Phase 4 GameEvent pins.
    const fromColor = fromNode.kind === 'gameObject'
      ? KIND_COLOR.gameObject : KIND_COLOR[fromNode.kind] || style.stroke;
    return (
      <g key={`${edge.from}->${edge.to}`}>
        <path
          d={path}
          fill="none"
          strokeWidth={style.width}
          strokeDasharray={style.dash}
          style={{ stroke: style.stroke, pointerEvents: 'none' }}
        />
        {/* Transparent hit band (Phase 5 review): mirrors the gameEvent band's
            pattern so the pointer "hits" the edge instead of falling through
            to the background. With no handlers of its own it behaves exactly
            like the old fall-through (clicks/pan bubble to the svg), but a
            double-click now targets a path element, which the box-creation
            guard rejects — a comment box can no longer be born on top of an
            edge. Painted before the node cards, so it never steals a card's
            drag. */}
        <path
          d={path}
          fill="none"
          strokeWidth={10}
          stroke="transparent"
          style={{ pointerEvents: 'stroke' }}
        />
        <circle cx={x1} cy={y1} r={3} style={{ fill: fromColor, stroke: 'var(--bg-input)', pointerEvents: 'none' }} />
        <circle cx={x2} cy={y2} r={3} style={{ fill: 'var(--t2d-violet)', stroke: 'var(--bg-input)', pointerEvents: 'none' }} />
      </g>
    );
  };

  // GameEvent edge (Phase 4): colored, directional, labeled with the method
  // name; hover highlights it, right-click opens the delete menu, click
  // selects it for the Delete key. Triples pointing off-canvas render dashed
  // with a dangling badge — toward the target GameObject card when it still
  // exists, otherwise a short stub, never silently dropped.
  const renderGameEventEdge = (edge) => {
    const from = positions.get(edge.from);
    const sourceNode = nodesById.get(edge.from);
    if (!from || !sourceNode) return null;
    const key = eventEdgeKey(edge);
    const dangling = edge.status === 'dangling';
    const edgeIssues = issuesByEdge.get(key) || [];
    const highlight = hoveredEdgeId === key || selectedEdgeId === key;
    const p1 = pinCenter(sourceNode, from, edge.sourceProperty);
    let x2; let y2;
    let to = positions.get(edge.to);
    let targetNode = nodesById.get(edge.to);
    if (to && targetNode) {
      const port = inputPortCenter(to);
      x2 = port.x;
      y2 = port.y;
    } else {
      const gameObjectPosition = edge.targetGameObjectId
        ? positions.get(`go:${edge.targetGameObjectId}`)
        : null;
      if (gameObjectPosition) {
        x2 = gameObjectPosition.x;
        y2 = gameObjectPosition.y + 14;
      } else {
        x2 = p1.x + 64;
        y2 = p1.y;
      }
      to = null;
    }
    const goingLeft = x2 < p1.x;
    const midX = (p1.x + x2) / 2;
    const midY = (p1.y + y2) / 2;
    const bend = goingLeft ? -1 : 1;
    // Parallel wires between the same two cards fan apart via their cluster
    // offset (Phase 5); the label pill sits on the unfanned midpoint.
    const bow = fanOffset(edgeFan.get(key));
    const d = `M ${p1.x} ${p1.y} C ${p1.x + 48 * bend} ${p1.y + bow}, ${x2 - 48 * bend} ${y2 + bow}, ${x2} ${y2}`;
    const methodLabel = edge.methodName || '(no method)';
    const pillWidth = Math.max(30, methodLabel.length * 5.4 + 10);
    return (
      <g key={key}>
        <path
          d={d}
          fill="none"
          strokeWidth={highlight ? 3.2 : EDGE_STYLES.gameEvent.width}
          strokeDasharray={dangling ? EDGE_STYLES.gameEvent.dash : undefined}
          style={{
            stroke: EVENT_COLOR,
            pointerEvents: 'none',
            filter: highlight ? `drop-shadow(0 0 5px ${EVENT_COLOR})` : undefined,
          }}
        />
        {/* Directional arrowhead at the target end. */}
        <path
          d={`M ${x2 - 6 * bend} ${y2 - 4} L ${x2} ${y2} L ${x2 - 6 * bend} ${y2 + 4}`}
          fill="none"
          strokeWidth={1.6}
          style={{ stroke: EVENT_COLOR, pointerEvents: 'none', strokeLinecap: 'round', strokeLinejoin: 'round' }}
        />
        <rect
          x={midX - pillWidth / 2}
          y={midY - 7}
          width={pillWidth}
          height={14}
          rx={7}
          style={{ fill: 'var(--bg-panel)', stroke: EVENT_COLOR, strokeWidth: 0.8, pointerEvents: 'none' }}
        />
        <text
          x={midX}
          y={midY + 3.4}
          textAnchor="middle"
          fontSize={9}
          style={{ fill: 'var(--t2d-text-primary)', pointerEvents: 'none' }}
        >
          {clampText(methodLabel, 24)}
        </text>
        {dangling && (
          <text
            x={midX}
            y={midY - 11}
            textAnchor="middle"
            fontSize={9}
            fontWeight={700}
            style={{ fill: WARNING_COLOR, pointerEvents: 'none' }}
          >
            dangling
          </text>
        )}
        {(dangling || edgeIssues.length > 0) && (
          <IssueBadge
            x={midX + pillWidth / 2 + 9}
            y={midY - 8}
            issues={dangling
              ? [{ severity: 'error', message: 'Target GameObject or component is no longer in the scene — the edge cannot be re-anchored until it is re-wired.' }, ...edgeIssues]
              : edgeIssues}
          />
        )}
        {/* Interaction band: hover glow, click-select, right-click menu. */}
        <path
          d={d}
          fill="none"
          strokeWidth={12}
          stroke="transparent"
          style={{ pointerEvents: 'stroke', cursor: 'pointer' }}
          onPointerEnter={() => setHoveredEdgeId(key)}
          onPointerLeave={() => setHoveredEdgeId((current) => (current === key ? '' : current))}
          onPointerDown={(event) => {
            if (event.button !== 0) return;
            event.stopPropagation();
            setSelectedEdgeId((current) => (current === key ? '' : key));
          }}
          onContextMenu={(event) => {
            event.preventDefault();
            event.stopPropagation();
            setHoveredEdgeId(key);
            setSelectedEdgeId(key);
            setContextMenu({ x: event.clientX, y: event.clientY, nodeId: null, edge, group: null });
          }}
        />
      </g>
    );
  };

  const renderNode = (node) => {
    const position = positions.get(node.id);
    if (!position) return null;
    const mode = modeFor(node, modes);
    const entry = fields[node.id];
    const kindColor = KIND_COLOR[node.kind] || 'var(--t2d-text-muted)';
    const entitySelected = node.entityGuid && node.entityGuid === selectedEntityId;
    const isSelected = entitySelected || activeNodeId === node.id;
    const matches = !searchNeedle || isMatch(node);
    const typeLabel = node.kind === 'gameObject'
      ? 'GameObject'
      : shortTypeName(node.typeName);
    const detailLabel = node.detail
      ? `${typeLabel} · ${node.detail}`
      : typeLabel;
    const height = cardHeight(node, mode, entry);
    // `#n>0` duplicate component instances bind to the first server-side
    // component; their rows are forced read-only at load and the card carries
    // a notice pointing edits at the inspector.
    const duplicate = duplicateComponentIndex(node);
    const rows = visibleRows(node, mode, entry);
    // Membership-drag styling (Phase 3): valid GameObject drop targets glow,
    // the owner and already-typed targets dim, unrelated nodes recede.
    let hookState = null; // 'valid' | 'blocked' | 'other'
    if (dragHook) {
      if (node.id === dragHook.draggedId) hookState = null;
      else if (node.kind === 'gameObject') {
        hookState = dragHook.plan.validTargets.has(node.id) ? 'valid' : 'blocked';
      } else {
        hookState = 'other';
      }
    }
    const hookGlow = hookState === 'valid';
    // Wire-drag glow (Phase 4): the component card the pending event wire
    // currently snaps to.
    const wireTargetGlow = pendingWireTargetId === node.id;
    const opacity = !matches ? 0.35
      : (hookState === 'blocked' || hookState === 'other' ? 0.4 : 1);

    let contentY = position.y + HEADER_HEIGHT + TYPE_LINE_HEIGHT + 3;

    return (
      <g
        key={node.id}
        opacity={opacity}
        className={`scene-graph-node${isSelected ? ' is-selected' : ''}`}
      >
        <rect
          x={position.x}
          y={position.y}
          width={position.width}
          height={height}
          rx={8}
          strokeWidth={hookGlow || wireTargetGlow ? 2 : isSelected ? 2 : 1}
          style={{
            cursor: 'grab',
            fill: isSelected ? 'var(--bg-surface)' : 'var(--bg-panel)',
            stroke: hookGlow
              ? 'var(--t2d-green)'
              : wireTargetGlow ? EVENT_COLOR : isSelected ? kindColor : 'var(--border-subtle)',
            filter: hookGlow
              ? `drop-shadow(0 0 ${node.id === dropTargetId ? 9 : 5}px var(--t2d-green))`
              : wireTargetGlow
                ? `drop-shadow(0 0 ${node.id === pendingWireTargetId ? 8 : 5}px ${EVENT_COLOR})`
                : isSelected ? `drop-shadow(0 0 5px ${kindColor})` : undefined,
            transition: 'fill 120ms ease, stroke 120ms ease',
          }}
          onPointerDown={(event) => startNodeDrag(node, position, event)}
          onDoubleClick={(event) => {
            if (mode === 'expanded') return;
            const point = svgWorldPoint(event);
            // Double-click on a GameObject header starts the inline rename;
            // anywhere else it cycles disclosure.
            if (node.kind === 'gameObject' && point && point.y - position.y <= HEADER_HEIGHT) {
              startRename(node);
              return;
            }
            cycleMode(node);
          }}
          onContextMenu={(event) => openContextMenu(event, node)}
        />
        <KindIcon kind={node.kind} x={position.x + 9} y={position.y + 7} />
        {renaming?.nodeId === node.id ? (
          <foreignObject
            x={position.x + 24}
            y={position.y + 2}
            width={position.width - 42}
            height={HEADER_HEIGHT - 4}
            style={{ pointerEvents: 'auto' }}
            onPointerDown={(event) => event.stopPropagation()}
          >
            <div xmlns="http://www.w3.org/1999/xhtml" style={{ height: '100%' }}>
              <input
                ref={renameInputRef}
                className="sg-rename-input"
                aria-label="Rename GameObject"
                value={renaming.value}
                onChange={(event) => setRenaming((current) => (
                  current && current.nodeId === node.id
                    ? { ...current, value: event.target.value }
                    : current))}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    commitRename(node);
                  }
                  if (event.key === 'Escape') cancelRename();
                }}
                onBlur={() => commitRename(node)}
              />
            </div>
          </foreignObject>
        ) : (
          <text
            x={position.x + 26}
            y={position.y + 18}
            fontSize={12}
            fontWeight={600}
            style={{ pointerEvents: 'none', fill: 'var(--t2d-text-primary)' }}
          >
            {clampText(node.name || '(unnamed)', Math.floor((position.width - 58) / 6.4))}
          </text>
        )}
        <DisclosureChevron
          mode={mode}
          x={position.x + position.width - 15}
          y={position.y + 13}
          onToggle={() => cycleMode(node)}
        />
        <text
          x={position.x + 10}
          y={position.y + HEADER_HEIGHT + TYPE_LINE_HEIGHT - 4}
          fontSize={9.5}
          style={{ pointerEvents: 'none', fill: kindColor }}
        >
          {clampText(detailLabel, Math.floor((position.width - 24) / 5.4))}
        </text>

        {node.kind === 'gameObject' && mode === 'collapsed' && (node.componentTypeNames?.length || 0) > 0 && (
          <text
            x={position.x + 10}
            y={contentY + 6}
            fontSize={10}
            style={{ pointerEvents: 'none', fill: 'var(--t2d-violet)' }}
          >
            {`${node.componentTypeNames.length} component${node.componentTypeNames.length === 1 ? '' : 's'}`}
          </text>
        )}

        {duplicate && mode === 'collapsed' && (
          <text
            x={position.x + 10}
            y={contentY + 9}
            fontSize={9}
            style={{ pointerEvents: 'none', fill: 'var(--t2d-amber)' }}
          >
            duplicate — edit in inspector
          </text>
        )}

        {rows.length > 0 && (() => {
          // One layout pass shared by rows and their error lines: expanded rows
          // with failed commits push later rows down by one error line each,
          // mirroring cardHeight.
          const rowHeight = mode === 'expanded' ? EDIT_ROW_HEIGHT : FIELD_ROW_HEIGHT;
          const placed = [];
          let cursor = contentY;
          for (const row of rows) {
            placed.push({ row, top: cursor });
            cursor += rowHeight;
            if (mode === 'expanded' && row?.name && entry?.errors?.[row.name]) {
              cursor += ERROR_LINE_HEIGHT;
            }
          }
          return (
            <>
              {placed.map(({ row, top }) => {
                if (!row || !row.name) {
                  const placeholder = row?.key === '__error'
                    ? 'fields unavailable'
                    : row?.key === '__empty'
                      ? 'no visible fields'
                      : 'loading fields…';
                  return (
                    <text
                      key={row?.key || 'placeholder'}
                      x={position.x + 10}
                      y={top + 9}
                      fontSize={10}
                      fontStyle="italic"
                      style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                    >
                      {placeholder}
                    </text>
                  );
                }
                if (mode === 'expanded') {
                  return (
                    <EditableFieldRow
                      key={row.name}
                      x={position.x + 4}
                      y={top}
                      width={position.width - 8}
                      height={EDIT_ROW_HEIGHT}
                      row={row}
                      pending={Boolean(entry?.pending?.[row.name])}
                      error={entry?.errors?.[row.name]}
                      onCommit={(field, rawValue) => applyFieldValue(node, field, rawValue)}
                    />
                  );
                }
                return (
                  <FieldRow
                    key={row.name || row.key}
                    x={position.x + 10}
                    y={top + 9}
                    width={position.width - 20}
                    row={row}
                  />
                );
              })}
              {mode === 'expanded' && placed.map(({ row, top }) => (
                row?.name && entry?.errors?.[row.name] ? (
                  <text
                    key={`${row.name}-error`}
                    x={position.x + 10}
                    y={top + EDIT_ROW_HEIGHT + 1}
                    fontSize={8.5}
                    style={{ pointerEvents: 'none', fill: 'var(--danger-text)' }}
                  >
                    {clampText(entry.errors[row.name], Math.floor((position.width - 20) / 4.6))}
                  </text>
                ) : null
              ))}
              {mode === 'summary' && entry?.complete && entry.rows.length > SUMMARY_FIELDS && (
                <text
                  x={position.x + 10}
                  y={contentY + Math.min(SUMMARY_FIELDS, entry.rows.length) * FIELD_ROW_HEIGHT + 9}
                  fontSize={9}
                  style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                >
                  {`+${entry.rows.length - SUMMARY_FIELDS} more — expand for all`}
                </text>
              )}
              {duplicate && (
                <text
                  x={position.x + 10}
                  y={cursor
                    + (mode === 'summary' && entry?.complete
                      && (entry.rows?.length || 0) > SUMMARY_FIELDS ? HINT_LINE_HEIGHT : 0)
                    + 9}
                  fontSize={9}
                  style={{ pointerEvents: 'none', fill: 'var(--t2d-amber)' }}
                >
                  duplicate instance — edit in inspector
                </text>
              )}
            </>
          );
        })()}

        {/* Event-pin lane (Phase 4): one output pin per GameEvent property.
            Duplicate-typed cards keep disabled pins — every property command
            binds the first instance, so wiring them would write the wrong
            component (the same policy that keeps their fields read-only). */}
        {node.kind === 'component' && (node.eventPins?.length || 0) > 0 && (() => {
          const wiredCount = node.eventPins.filter((pin) => pin.wired).length;
          return (
            <>
              <line
                x1={position.x + 6}
                y1={position.y + position.height - PIN_LANE_HEIGHT + 3}
                x2={position.x + position.width - 6}
                y2={position.y + position.height - PIN_LANE_HEIGHT + 3}
                strokeDasharray="2 3"
                style={{ stroke: 'var(--border-subtle)', pointerEvents: 'none' }}
              />
              <text
                x={position.x + 10}
                y={position.y + position.height - PIN_LANE_HEIGHT / 2 + 3.5}
                fontSize={9}
                style={{ fill: EVENT_COLOR, pointerEvents: 'none' }}
              >
                {`${node.eventPins.length} event${node.eventPins.length === 1 ? '' : 's'}${wiredCount > 0 ? ` · ${wiredCount} wired` : ''}`}
              </text>
              {node.eventPins.map((pin) => {
                const center = pinCenter(node, position, pin.propertyName);
                const pinIssues = issuesByPin.get(pinIssueKey(node.id, pin.propertyName)) || [];
                const disabled = duplicate !== null;
                const tooltip = [
                  disabled
                    ? 'duplicate instance — writes bind the first component (edit in the inspector)'
                    : pin.wired
                      ? `${pin.displayName || pin.propertyName} → ${shortTypeName(pin.targetComponentTypeName)}.${pin.methodName || '(no method)'} — drag to re-wire`
                      : `${pin.displayName || pin.propertyName} — drag to a component card to wire`,
                  ...pinIssues.map((issue) => `${issue.severity}: ${issue.message}`),
                ].filter(Boolean).join('\n');
                return (
                  <g key={pin.propertyName} style={{ cursor: disabled ? 'not-allowed' : 'crosshair' }}>
                    <title>{tooltip}</title>
                    <circle
                      cx={center.x}
                      cy={center.y}
                      r={PIN_RADIUS}
                      style={{
                        fill: pin.wired ? EVENT_COLOR : 'var(--bg-input)',
                        stroke: EVENT_COLOR,
                        strokeWidth: 1.4,
                        pointerEvents: 'none',
                      }}
                    />
                    {pinIssues.length > 0 && (
                      <IssueBadge x={center.x - 9} y={center.y - 7} issues={pinIssues} />
                    )}
                    {!disabled && (
                      <circle
                        cx={center.x}
                        cy={center.y}
                        r={PIN_HIT_RADIUS}
                        style={{ fill: 'transparent', stroke: 'none' }}
                        onPointerDown={(event) => startWire(node, pin, center, event)}
                        // The drop's trailing click must not reach the window
                        // popup-dismissal listener, or the method picker would
                        // close the moment it opens.
                        onClick={(event) => event.stopPropagation()}
                      />
                    )}
                  </g>
                );
              })}
            </>
          );
        })()}

        {/* Input port (Phase 4): component cards are GameEvent targets. */}
        {node.kind === 'component' && (() => {
          const port = inputPortCenter(position);
          return (
            <circle
              cx={port.x}
              cy={port.y}
              r={wireTargetGlow ? 5.5 : 3}
              style={{
                fill: wireTargetGlow ? EVENT_COLOR : 'var(--t2d-violet)',
                stroke: 'var(--bg-input)',
                strokeWidth: 1,
                pointerEvents: 'none',
              }}
            />
          );
        })()}

        {/* Node-level validation badge (e.g. duplicate GameObject name). */}
        {(issuesByNode.get(node.id) || []).length > 0 && (
          <IssueBadge
            x={position.x + position.width - 32}
            y={position.y + 13}
            issues={issuesByNode.get(node.id)}
          />
        )}
      </g>
    );
  };

  const counts = useMemo(() => {
    const tally = { gameObject: 0, component: 0, system: 0, manager: 0 };
    for (const node of nodes) tally[node.kind] = (tally[node.kind] || 0) + 1;
    return tally;
  }, [nodes]);

  const sceneLabel = graph?.sceneName || activeScenePath || 'No scene open';
  // In-flight field commits across all nodes — drives the EDITING status chip
  // (inspector shows SAVING while its property.set round-trips).
  const editingCount = useMemo(() => Object.values(fields).reduce((sum, entry) => (
    sum + (entry?.pending ? Object.values(entry.pending).filter(Boolean).length : 0)
  ), 0), [fields]);
  const viewBox = `${view.x} ${view.y} ${canvasSize.width / view.zoom} ${canvasSize.height / view.zoom}`;

  return (
    <section className="panel scene-graph-tool" aria-label="Scene Graph tool">
      {error && <p className="inspector-error" role="alert">{error}</p>}

      <div className="hierarchy-toolbar">
        <label className="hierarchy-field">
          <span className="micro-label">SCENE</span>
          <select
            className="hierarchy-scene-select"
            value={activeScenePath || ''}
            onChange={handleSceneChange}
            disabled={scenes.length === 0}
          >
            {!activeScenePath && (
              <option value="">{scenes.length ? 'Select a scene…' : 'No registered scenes'}</option>
            )}
            {scenes.map((scene) => (
              <option key={scene.path || scene.name} value={scene.path || ''}>
                {scene.name || scene.path}
              </option>
            ))}
          </select>
        </label>
        <button type="button" className="hierarchy-button" onClick={handleRefresh} disabled={busy}>
          Refresh
        </button>
        <button
          type="button"
          className="hierarchy-button"
          onClick={saveLayout}
          disabled={!graph?.isLoaded || layoutSaving}
          title="Writes the .scenegraph sidecar next to the scene file — node positions, disclosure modes, comment boxes. Explicit only: drags never write."
        >
          Save Layout
        </button>
        <label className="sg-search">
          <span className="micro-label">FIND NODE</span>
          <input
            aria-label="Search nodes"
            placeholder="name or type… (Enter to jump)"
            value={search}
            onChange={(event) => {
              setSearch(event.target.value);
              setSearchIndex(0);
            }}
            onKeyDown={handleSearchKeyDown}
          />
          {search.trim() && (
            <span className="sg-search-count" role="status">
              {searchMatches.length === 0
                ? 'no matches'
                : `${(searchIndex % searchMatches.length) + 1}/${searchMatches.length}`}
            </span>
          )}
        </label>
        <span className="console-filter">{busy ? 'REFRESHING' : editingCount > 0 ? 'EDITING' : 'LIVE'}</span>
        {layoutStatus && (
          <span className="console-filter" role="status">{`LAYOUT ${layoutStatus}`}</span>
        )}
        {issues.length > 0 && (
          <span
            className="console-filter"
            role="status"
            title="Run by scenegraph.validate after every graph refresh — badges sit on the flagged pins and edges"
            style={{ color: issueTally.errors > 0 ? DANGER_COLOR : WARNING_COLOR }}
          >
            {`${issueTally.errors} ERRORS · ${issueTally.warnings} WARNINGS`}
          </span>
        )}
      </div>

      {graph && !graph.isLoaded ? (
        <div className="sg-empty">
          <p className="sg-empty-title">{graph.status || 'No scene open'}</p>
          <p className="muted">
            Pick a scene above or activate one from the Hierarchy tool — the graph
            populates automatically from the active scene.
          </p>
        </div>
      ) : (
        <>
          {/* Canvas wrapper (Phase 5): hosts the minimap overlay and the
              destructive-action toast on top of the pannable canvas. */}
          <div className="sg-canvas-wrap">
            <svg
              ref={attachSvg}
              viewBox={viewBox}
              className="sg-canvas"
              style={{ width: '100%', flex: 1, background: 'var(--t2d-canvas)', borderRadius: 6, touchAction: 'none' }}
              onWheel={onWheel}
              onPointerDown={onBackgroundPointerDown}
              onPointerMove={onPointerMove}
              onPointerUp={onPointerUp}
              onPointerCancel={endPointer}
              onPointerLeave={endPointer}
              onDoubleClick={onCanvasDoubleClick}
              onContextMenu={(event) => openContextMenu(event, null)}
            >
            <rect
              x={view.x}
              y={view.y}
              width={canvasSize.width / view.zoom}
              height={canvasSize.height / view.zoom}
              style={{ fill: 'var(--bg-input)', stroke: 'var(--border-subtle)' }}
            />

            {nodes.length === 0 && graph?.isLoaded && (
              <text
                x={view.x + canvasSize.width / view.zoom / 2}
                y={view.y + canvasSize.height / view.zoom / 2}
                textAnchor="middle"
                fontSize={13}
                style={{ fill: 'var(--t2d-text-muted)' }}
              >
                This scene has no GameObjects, systems, or managers yet.
              </text>
            )}

            {/* Group/comment boxes (Phase 5): painted BEFORE edges and cards so
                they always sit behind — hit-testing order is pins/edges/nodes
                first, then boxes, then pan. */}
            {groups.map(renderGroupBox)}
            {graph?.edges?.map(renderEdge)}
            {nodes.map(renderNode)}

            {/* Cursor-following pending wire (GraphEditorTool's pending-edge
                feel): drawn on top of everything while a pin drag is live. */}
            {pendingWire && (() => {
              const from = positions.get(pendingWire.sourceNodeId);
              const sourceNode = nodesById.get(pendingWire.sourceNodeId);
              if (!from || !sourceNode) return null;
              const p1 = pinCenter(sourceNode, from, pendingWire.propertyName);
              const p2 = pendingWire.cursorPoint;
              return (
                <path
                  d={`M ${p1.x} ${p1.y} C ${p1.x + 48} ${p1.y}, ${p2.x - 48} ${p2.y}, ${p2.x} ${p2.y}`}
                  fill="none"
                  strokeWidth={2}
                  strokeDasharray="4 3"
                  style={{ stroke: EVENT_COLOR, pointerEvents: 'none' }}
                />
              );
            })()}
            </svg>

            {/* Minimap (Phase 5): semi-transparent corner overview; click/drag
                recenters the canvas without changing zoom. */}
            {minimap && (
              <div
                className="sg-minimap"
                role="img"
                aria-label="Scene graph minimap"
                title="Click or drag to move the canvas view"
                onPointerDown={onMinimapPointerDown}
                onPointerMove={onMinimapPointerMove}
                onPointerUp={onMinimapPointerEnd}
                onPointerCancel={onMinimapPointerEnd}
                onWheel={(event) => {
                  event.preventDefault();
                  event.stopPropagation();
                }}
              >
                <svg width={MINIMAP_WIDTH} height={MINIMAP_HEIGHT} viewBox={`0 0 ${MINIMAP_WIDTH} ${MINIMAP_HEIGHT}`}>
                  {groups.map((box) => (
                    <rect
                      key={box.id}
                      x={MINIMAP_PAD + (box.x - minimap.minX) * minimap.scale}
                      y={MINIMAP_PAD + (box.y - minimap.minY) * minimap.scale}
                      width={Math.max(2, box.width * minimap.scale)}
                      height={Math.max(2, box.height * minimap.scale)}
                      rx={1.5}
                      style={{ fill: 'none', stroke: 'var(--t2d-amber)', strokeWidth: 0.8, opacity: 0.5, pointerEvents: 'none' }}
                    />
                  ))}
                  {minimapDots.map((dot) => (
                    <circle
                      key={dot.key}
                      cx={dot.x}
                      cy={dot.y}
                      r={2}
                      style={{ fill: dot.color, opacity: 0.75, pointerEvents: 'none' }}
                    />
                  ))}
                  {minimapViewport && (
                    <rect
                      x={minimapViewport.x}
                      y={minimapViewport.y}
                      width={minimapViewport.width}
                      height={minimapViewport.height}
                      rx={2}
                      style={{
                        fill: 'var(--t2d-cyan)',
                        fillOpacity: 0.08,
                        stroke: 'var(--t2d-cyan)',
                        strokeWidth: 1,
                        pointerEvents: 'none',
                      }}
                    />
                  )}
                </svg>
              </div>
            )}

            {/* Destructive-action toast (Phase 5): brief feedback with an
                in-session Undo; auto-dismisses, never blocks the canvas. */}
            {toast && (
              <div className="sg-toast" role="status">
                <span>{toast.message}</span>
                {toast.undo && (
                  <button type="button" onClick={toast.undo}>
                    Undo
                  </button>
                )}
                <button type="button" className="sg-toast-close" aria-label="Dismiss toast" onClick={dismissToast}>
                  ✕
                </button>
              </div>
            )}
          </div>

          {contextMenu && (
            <div
              ref={contextMenuRef}
              className="sg-context-menu"
              role="menu"
              aria-label="Scene graph actions"
              style={{ left: `${contextMenu.x}px`, top: `${contextMenu.y}px` }}
              onClick={(event) => event.stopPropagation()}
            >
              {contextMenu.edge ? (
                <>
                  <span className="micro-label">
                    {`EVENT WIRE — ${clampText(contextMenu.edge.methodName || '(no method)', 22)}`}
                  </span>
                  <button
                    type="button"
                    role="menuitem"
                    className="sg-danger"
                    title="Clears the GameEvent triple (target, component, method) — the same write the inspector's target 'None' performs"
                    onClick={() => clearEventWire(contextMenu.edge)}
                  >
                    Delete Event Wire
                  </button>
                </>
              ) : contextMenu.group ? (
                <>
                  <span className="micro-label">
                    {`COMMENT BOX — ${clampText(contextMenu.group.title || 'Comment', 22)}`}
                  </span>
                  <button
                    type="button"
                    role="menuitem"
                    onClick={() => {
                      setContextMenu(null);
                      startGroupTitleEdit(contextMenu.group);
                    }}
                  >
                    Edit Title
                  </button>
                  <button
                    type="button"
                    role="menuitem"
                    className="sg-danger"
                    title="Removes the comment box — canvas metadata only; the scene is never touched"
                    onClick={() => deleteGroupBox(contextMenu.group.id)}
                  >
                    Delete Comment Box
                  </button>
                </>
              ) : contextTarget ? (
                <>
                  {contextTarget.kind === 'gameObject' && (
                    <>
                      <button
                        type="button"
                        role="menuitem"
                        onClick={() => openTypePicker('component', contextMenu.x, contextMenu.y, contextTarget.id)}
                      >
                        Add Component…
                      </button>
                      <button
                        type="button"
                        role="menuitem"
                        onClick={() => {
                          setContextMenu(null);
                          startRename(contextTarget);
                        }}
                      >
                        Rename
                      </button>
                      <button
                        type="button"
                        role="menuitem"
                        className="sg-danger"
                        onClick={() => deleteGameObject(contextTarget)}
                      >
                        Delete
                      </button>
                    </>
                  )}
                  {contextTarget.kind === 'component' && (
                    <button
                      type="button"
                      role="menuitem"
                      className="sg-danger"
                      disabled={contextTarget.typeName === 'TransformComponent'
                        || !isUniquelyTypedComponent(contextTarget, nodes)}
                      title={contextTarget.typeName === 'TransformComponent'
                        ? 'TransformComponent cannot be removed'
                        : 'Removes this component from its GameObject'}
                      onClick={() => removeComponent(contextTarget)}
                    >
                      Remove Component
                    </button>
                  )}
                  {contextTarget.kind === 'system' && (
                    <button
                      type="button"
                      role="menuitem"
                      className="sg-danger"
                      onClick={() => removeLifecycleNode(contextTarget)}
                    >
                      Remove System
                    </button>
                  )}
                  {contextTarget.kind === 'manager' && (
                    <button
                      type="button"
                      role="menuitem"
                      className="sg-danger"
                      onClick={() => removeLifecycleNode(contextTarget)}
                    >
                      Remove Manager
                    </button>
                  )}
                </>
              ) : (
                <>
                  <button
                    type="button"
                    role="menuitem"
                    onClick={() => {
                      setContextMenu(null);
                      addGameObject();
                    }}
                  >
                    Add GameObject
                  </button>
                  <button
                    type="button"
                    role="menuitem"
                    onClick={() => openTypePicker('system', contextMenu.x, contextMenu.y, null)}
                  >
                    Add System…
                  </button>
                  <button
                    type="button"
                    role="menuitem"
                    onClick={() => openTypePicker('manager', contextMenu.x, contextMenu.y, null)}
                  >
                    Add Manager…
                  </button>
                  <button
                    type="button"
                    role="menuitem"
                    onClick={() => {
                      setContextMenu(null);
                      handleRefresh();
                    }}
                  >
                    Refresh
                  </button>
                </>
              )}
            </div>
          )}

          {typePicker && (
            <div
              ref={typePickerRef}
              className="sg-context-menu sg-type-picker"
              role="dialog"
              aria-label={typePicker.title || 'Add type'}
              style={{ left: `${typePicker.x}px`, top: `${typePicker.y}px` }}
              onClick={(event) => event.stopPropagation()}
            >
              <span className="micro-label">{typePicker.title || 'LOADING…'}</span>
              <input
                ref={typeFilterRef}
                className="sg-type-filter"
                aria-label="Filter types"
                placeholder="filter types…"
                value={typePicker.filter}
                onChange={(event) => setTypePicker((current) => (current
                  ? { ...current, filter: event.target.value }
                  : current))}
                onKeyDown={(event) => {
                  if (event.key === 'ArrowDown') {
                    event.preventDefault();
                    movePickerHighlight(1);
                    return;
                  }
                  if (event.key === 'ArrowUp') {
                    event.preventDefault();
                    movePickerHighlight(-1);
                    return;
                  }
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    if (activePickerEntry && !activePickerEntry.entry.disabled) {
                      pickType(activePickerEntry.entry);
                    }
                  }
                }}
              />
              <div ref={typeListRef} className="sg-type-list" role="listbox">
                {typePicker.types.length === 0 && !typePicker.title ? (
                  <span className="muted">Loading types…</span>
                ) : typePicker.types.length === 0 ? (
                  <span className="muted">No types available.</span>
                ) : (() => {
                  const needle = typePicker.filter.trim().toLowerCase();
                  const visible = typePicker.types.filter((entry) => !needle
                    || entry.label.toLowerCase().includes(needle)
                    || String(entry.value).toLowerCase().includes(needle));
                  if (visible.length === 0) return <span className="muted">No matches.</span>;
                  return visible.map((entry, index) => {
                    const highlighted = activePickerEntry?.index === index;
                    return (
                      <button
                        key={entry.key}
                        type="button"
                        role="option"
                        aria-selected={highlighted}
                        data-highlight={highlighted || undefined}
                        disabled={entry.disabled}
                        title={entry.disabled ? entry.disabledLabel : undefined}
                        onClick={() => pickType(entry)}
                      >
                        {entry.label}{entry.disabled ? ` (${entry.disabledLabel})` : ''}
                      </button>
                    );
                  });
                })()}
              </div>
            </div>
          )}

          <div className="sg-status">
            <span>{sceneLabel}</span>
            <span className="muted">
              {counts.gameObject} OBJECTS · {counts.component} COMPONENTS · {counts.system} SYSTEMS · {counts.manager} MANAGERS
            </span>
            <span className="muted">Drag background to pan · wheel to zoom · chevron cycles disclosure · double-click a GameObject header or press F2 to rename · right-click for add/remove actions · drag a component card onto another GameObject to re-hook it · double-click empty canvas for a comment box · Save Layout stores positions, disclosure, and boxes next to the scene</span>
          </div>
        </>
      )}
    </section>
  );
}
