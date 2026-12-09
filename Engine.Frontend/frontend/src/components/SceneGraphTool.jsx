import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

// ---------------------------------------------------------------------------
// Scene Graph tool (Phase 1): a read-only node canvas projected from the live
// scene. Canvas primitives (view state, pan, wheel zoom, pointer capture) are
// forked from GraphEditorTool.jsx; node cards are scene-shaped instead of
// graph-asset shaped. All writes stay out: clicks only navigate selection.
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
const ZOOM_MIN = 0.25;
const ZOOM_MAX = 2.5;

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

// GameEvent values are "target|component|method" tokens; render the chain
// readably. Everything else is shown as the backend serialized it.
function formatFieldValue(kind, value) {
  if (kind === 'gameEvent') {
    const parts = String(value ?? '').split('|').filter(Boolean);
    return parts.length ? parts.join(' › ') : '(not wired)';
  }
  return String(value ?? '');
}

function modeFor(node, modes) {
  return modes[node.id] || 'collapsed';
}

// Read-only field rows a node shows in summary/expanded disclosure. Systems and
// managers have no property pipeline: they show their lifecycle detail line only.
function visibleRowCount(node, mode, entry) {
  if (mode === 'collapsed') return 0;
  if (node.kind === 'system' || node.kind === 'manager') return 0;
  if (!entry) return 1; // placeholder row while fields load
  if (entry.error) return 1;
  if (mode === 'summary') return Math.max(1, Math.min(SUMMARY_FIELDS, entry.rows.length));
  return Math.max(1, entry.rows.length);
}

function cardHeight(node, mode, entry) {
  let height = HEADER_HEIGHT + TYPE_LINE_HEIGHT + CARD_PAD;
  height += visibleRowCount(node, mode, entry) * FIELD_ROW_HEIGHT;
  if (node.kind === 'gameObject' && mode === 'collapsed' && (node.componentTypeNames?.length || 0) > 0) {
    height += FIELD_ROW_HEIGHT; // component-count chip line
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

  const mountedRef = useRef(true);
  const svgRef = useRef(null);
  const graphRef = useRef(null);
  const layoutRef = useRef(new Map());
  const canvasSizeRef = useRef(canvasSize);
  const selfSelectionRef = useRef(null);
  const selfActivateRef = useRef(null);
  const sceneRequestRef = useRef(0);
  const graphRequestRef = useRef(0);
  const loadingFieldsRef = useRef(new Set());

  const layout = useMemo(
    () => autoLayout(graph?.nodes || [], modes, fields),
    [graph, modes, fields]);

  useEffect(() => {
    graphRef.current = graph;
    layoutRef.current = layout;
  }, [graph, layout]);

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

  const loadGraph = useCallback(() => {
    const token = ++graphRequestRef.current;
    return sendCommand('scenegraph.list', {})
      .then((dto) => {
        if (!mountedRef.current || token !== graphRequestRef.current) return;
        setGraph(dto ?? null);
        setSelectedEntityId(dto?.selectedId ? String(dto.selectedId) : '');
        setError('');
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
    const position = layoutRef.current.get(nodeId);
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
      const rows = [];
      for (let index = 0; index < limit; index += 1) {
        const field = browsable[index];
        try {
          const value = await sendCommand('property.get', {
            entityId: detail.entityId,
            componentTypeName: detail.componentTypeName,
            propertyName: field.name,
          });
          rows.push({
            name: field.name,
            displayName: field.displayName || field.name,
            kind: field.kind,
            value: value?.value ?? '',
          });
        } catch {
          rows.push({
            name: field.name,
            displayName: field.displayName || field.name,
            kind: field.kind,
            value: '',
            error: true,
          });
        }
      }

      if (!mountedRef.current) return;
      setFields((current) => ({
        ...current,
        [node.id]: {
          rows,
          complete: full || browsable.length <= limit,
          full,
          loading: false,
          error: null,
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

      if (REFRESH_EVENTS.has(name)) {
        // While our own activation round-trip is pending it reloads everything;
        // sibling hierarchy/lifecycle events from that same activation are noise.
        if (selfActivateRef.current !== null) return;
        void loadGraph();
      }
    });

    void refreshAll();

    return () => {
      mountedRef.current = false;
      stop();
    };
    // refreshAll/loadGraph/centerOnNode are stable; the subscription arms once.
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

  const onWheel = useCallback((event) => {
    event.preventDefault();
    const point = svgWorldPoint(event);
    if (!point) return;
    const factor = event.deltaY > 0 ? 1.1 : 1 / 1.1;
    setView((current) => {
      const zoom = Math.max(ZOOM_MIN, Math.min(ZOOM_MAX, current.zoom * factor));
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
    }
  }, [pan, dragNode, view, svgWorldPoint]);

  const endPointer = useCallback(() => {
    setPan(null);
    setDragNode(null);
  }, []);

  const onPointerUp = useCallback(() => {
    setPan(null);
    setDragNode(null);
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

  const nodesById = useMemo(
    () => new Map(nodes.map((node) => [node.id, node])),
    [nodes]);

  const searchNeedle = search.trim().toLowerCase();
  const isMatch = useCallback((node) => (
    !searchNeedle || `${node.name} ${node.typeName}`.toLowerCase().includes(searchNeedle)
  ), [searchNeedle]);

  const renderEdge = (edge) => {
    const from = positions.get(edge.from);
    const to = positions.get(edge.to);
    const fromNode = nodesById.get(edge.from);
    if (!from || !to || !fromNode) return null;
    // Membership edges run from the owner's underside to the component's top,
    // aligned on the owner's indent line so stacks read as one column.
    const x1 = from.x + 14;
    const y1 = from.y + from.height;
    const x2 = to.x + 14;
    const y2 = to.y;
    const style = EDGE_STYLES[edge.kind] || EDGE_STYLES.membership;
    return (
      <path
        key={`${edge.from}->${edge.to}`}
        d={`M ${x1} ${y1} C ${x1} ${y1 + 8}, ${x2} ${y2 - 8}, ${x2} ${y2}`}
        fill="none"
        strokeWidth={style.width}
        strokeDasharray={style.dash}
        style={{ stroke: style.stroke, pointerEvents: 'none' }}
      />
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

    let contentY = position.y + HEADER_HEIGHT + TYPE_LINE_HEIGHT + 3;
    const rows = [];
    if (mode !== 'collapsed' && node.kind !== 'system' && node.kind !== 'manager') {
      if (entry?.error) {
        rows.push({ error: true, key: '__error' });
      } else if (!entry || entry.loading) {
        rows.push({ loading: true, key: '__loading' });
      } else {
        const shown = mode === 'summary'
          ? entry.rows.slice(0, SUMMARY_FIELDS)
          : entry.rows;
        rows.push(...shown);
      }
    }

    return (
      <g
        key={node.id}
        opacity={matches ? 1 : 0.35}
        className={`scene-graph-node${isSelected ? ' is-selected' : ''}`}
      >
        <rect
          x={position.x}
          y={position.y}
          width={position.width}
          height={height}
          rx={8}
          strokeWidth={isSelected ? 2 : 1}
          style={{
            cursor: 'grab',
            fill: isSelected ? 'var(--bg-surface)' : 'var(--bg-panel)',
            stroke: isSelected ? kindColor : 'var(--border-subtle)',
            filter: isSelected ? `drop-shadow(0 0 5px ${kindColor})` : undefined,
            transition: 'fill 120ms ease, stroke 120ms ease',
          }}
          onPointerDown={(event) => startNodeDrag(node, position, event)}
          onDoubleClick={() => {
            if (mode !== 'expanded') cycleMode(node);
          }}
        />
        <KindIcon kind={node.kind} x={position.x + 9} y={position.y + 7} />
        <text
          x={position.x + 26}
          y={position.y + 18}
          fontSize={12}
          fontWeight={600}
          style={{ pointerEvents: 'none', fill: 'var(--t2d-text-primary)' }}
        >
          {clampText(node.name || '(unnamed)', Math.floor((position.width - 58) / 6.4))}
        </text>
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

        {rows.length > 0 && (
          <>
            {rows.map((row, index) => {
              const rowY = contentY + index * FIELD_ROW_HEIGHT + 9;
              if (row.loading) {
                return (
                  <text
                    key={row.key}
                    x={position.x + 10}
                    y={rowY}
                    fontSize={10}
                    fontStyle="italic"
                    style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                  >
                    loading fields…
                  </text>
                );
              }
              return (
                <FieldRow
                  key={row.name || row.key}
                  x={position.x + 10}
                  y={rowY}
                  width={position.width - 20}
                  row={row}
                />
              );
            })}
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
          </>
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
        <span className="console-filter">{busy ? 'REFRESHING' : 'LIVE'}</span>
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

            {graph?.edges?.map(renderEdge)}
            {nodes.map(renderNode)}
          </svg>

          <div className="sg-status">
            <span>{sceneLabel}</span>
            <span className="muted">
              {counts.gameObject} OBJECTS · {counts.component} COMPONENTS · {counts.system} SYSTEMS · {counts.manager} MANAGERS
            </span>
            <span className="muted">Drag background to pan · wheel to zoom · chevron cycles collapsed → summary → expanded</span>
          </div>
        </>
      )}
    </section>
  );
}
