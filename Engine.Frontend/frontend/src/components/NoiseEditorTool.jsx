import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import GraphMinimap from './GraphMinimap.jsx';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['noise.save']);

const NODE_WIDTH = 150;
const HEADER_HEIGHT = 24;
const PORT_ROW_HEIGHT = 22;
const NODE_BOTTOM_PAD = 8;
// Port hit-testing while a link is pending (screen px, divided by zoom):
// inside PORT_HIT_RADIUS of a port center, or anywhere in the port's row
// band within EDGE_MAGNET of the node edge — so aiming at the input row
// connects without pixel-hunting the small port circle.
const PORT_HIT_RADIUS = 24;
const EDGE_MAGNET = 48;
// Grabbing an EXISTING edge within this screen distance (divided by zoom) of
// one of its endpoints picks the wire up (drag-off re-wire / sever) instead
// of click-selecting it — middle-of-the-wire presses keep the select gesture.
const EDGE_ENDPOINT_GRAB = 26;
// Travel slop for a grabbed edge: a stationary press-release on an endpoint
// is a click (no-op), never an accidental sever — same rule the scene graph
// tool applies to its node click-select.
const NODE_CLICK_SLOP_PX = 4;
const ROW_SLACK = 8;
const PROPERTY_ROW_HEIGHT = 34;
const PROPERTY_EDITOR_PAD = 10;
const ZOOM_MIN = 0.4;
const ZOOM_MAX = 2.5;

const FLOW_COLOR = 'var(--neon-cyan)';
const DATA_COLOR = 'var(--neon-amber)';
const ERROR_COLOR = 'var(--danger-text)';
const WARNING_COLOR = 'var(--neon-amber)';

// Inline property inputs rendered on the selected node itself.
const propInputStyle = {
  width: '100%',
  boxSizing: 'border-box',
  background: 'var(--bg-input)',
  border: '1px solid var(--border-subtle)',
  borderRadius: 3,
  color: 'var(--t2d-text-primary)',
  fontSize: 11,
  padding: '1px 4px',
};

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function finiteNumber(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

// Number input that holds the raw text in local state while the field is
// focused, so intermediate values ('', '0.', '-') are never snapped back by
// the controlled value mid-keystroke. A keystroke commits the parsed number
// only when the text parses to a finite value (empty/partial text keeps the
// previously committed value); blur/Enter commits the final value. `clamp`
// normalizes at commit time (never per keystroke).
function NumberInput({ value, onCommit, clamp, step, min, max, style }) {
  const [text, setText] = useState(String(value));
  const [editing, setEditing] = useState(false);
  useEffect(() => {
    if (!editing) setText(String(value));
  }, [value, editing]);
  const commit = (raw) => {
    const parsed = Number(raw);
    if (String(raw).trim() === '' || !Number.isFinite(parsed)) return;
    onCommit(clamp ? clamp(parsed) : parsed);
  };
  return (
    <input
      type="number"
      step={step}
      min={min}
      max={max}
      style={style}
      value={editing ? text : String(value)}
      onChange={(event) => {
        setText(event.target.value);
        commit(event.target.value);
      }}
      onBlur={() => {
        setEditing(false);
        commit(text);
      }}
      onKeyDown={(event) => {
        if (event.key === 'Enter') event.currentTarget.blur();
      }}
    />
  );
}

// Live mirror of Engine's NodeGraph.ArePortTypesCompatible so incompatible
// links are rejected while dragging; the saved graph is re-validated
// authoritatively on the backend side.
function portTypesCompatible(fromType, toType) {
  const from = String(fromType || 'any').toLowerCase();
  const to = String(toType || 'any').toLowerCase();
  if (from === to || from === 'any' || to === 'any') return true;
  if (from === 'data:*' && to.startsWith('data:')) return true;
  if (to === 'data:*' && from.startsWith('data:')) return true;
  // Numeric family (data:number/float/float2/3/4) is mutually compatible;
  // consumers convert at their boundary — mirror of Engine's
  // NodeGraph.IsNumericPortType rule used by the JuiceFX shader codegen.
  const numeric = ['data:number', 'data:float', 'data:float2', 'data:float3', 'data:float4'];
  if (numeric.includes(from) && numeric.includes(to)) return true;
  return false;
}

function isFlowPort(port) {
  const type = String(port?.type || '').toLowerCase();
  return type === 'flow' || type === 'exec';
}

function nodeHeight(node, propertyRows = 0) {
  const rows = Math.max(node.inputs?.length || 0, node.outputs?.length || 0, 1);
  let height = HEADER_HEIGHT + rows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD;
  if (propertyRows > 0) height += propertyRows * PROPERTY_ROW_HEIGHT + PROPERTY_EDITOR_PAD;
  return height;
}

function portPosition(node, portId, direction) {
  const ports = direction === 'input' ? node.inputs || [] : node.outputs || [];
  const index = ports.findIndex((port) => port.id === portId);
  return {
    x: direction === 'input' ? node.x : node.x + NODE_WIDTH,
    y: node.y + HEADER_HEIGHT + Math.max(index, 0) * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2,
  };
}

// Score one candidate port for the pending link: null when the cursor
// misses, otherwise a distance-ish number where smaller is better. A hit
// is either within PORT_HIT_RADIUS of the port center, or anywhere in the
// port's row band within EDGE_MAGNET of the node edge (the magnet).
function portHitScore(cursor, position, zoom) {
  const dx = Math.abs(position.x - cursor.x);
  const dy = Math.abs(position.y - cursor.y);
  const radius = PORT_HIT_RADIUS / zoom;
  const magnet = EDGE_MAGNET / zoom;
  const slack = ROW_SLACK / zoom;
  const near = dx * dx + dy * dy <= radius * radius;
  const inRow = dy <= PORT_ROW_HEIGHT / 2 + slack;
  const inMagnet = dx <= magnet;
  if (!near && !(inRow && inMagnet)) return null;
  return dy + dx;
}

// Static output preview: what a node's data output will produce, computed
// from property values and upstream node previews. Returns { port, value }
// or null when it cannot be determined statically (unconnected input,
// unknown node type, or a cycle in the data path).
function nodeOutputPreview(node, nodesById, sourceByInput, seen) {
  if (!node || (seen && seen.has(node.id))) return null;
  const visited = new Set(seen || []);
  visited.add(node.id);
  const inputValue = (portId) => {
    const fromKey = sourceByInput.get(`${node.id}.${portId}`);
    if (!fromKey) return null;
    const upstream = nodeOutputPreview(
      nodesById.get(fromKey.split('.')[0]), nodesById, sourceByInput, visited);
    return upstream ? upstream.value : null;
  };
  const preview = (port, value) => (Number.isFinite(value) ? { port, value } : null);
  switch (node.type) {
    case 'sample.number': {
      const value = Number(node.properties?.value);
      return preview('value', value);
    }
    case 'math.add': {
      const a = inputValue('a');
      const b = inputValue('b');
      return a === null || b === null ? null : preview('value', a + b);
    }
    case 'math.subtract': {
      const a = inputValue('a');
      const b = inputValue('b');
      return a === null || b === null ? null : preview('value', a - b);
    }
    case 'math.multiply': {
      const a = inputValue('a');
      const b = inputValue('b');
      return a === null || b === null ? null : preview('value', a * b);
    }
    case 'math.divide': {
      const a = inputValue('a');
      const b = inputValue('b');
      if (a === null || b === null || b === 0) return null;
      return preview('value', a / b);
    }
    case 'sample.echo': {
      const value = inputValue('value');
      return value === null ? null : preview('out', value);
    }
    default:
      return null;
  }
}

function formatPreviewValue(value) {
  return String(Math.round(value * 10000) / 10000);
}

function edgeColors(edge) {
  // Edge color follows the source port's type; flow edges draw solid cyan,
  // data edges draw dashed amber.
  const fromNode = edge._nodes?.[edge.from];
  const portId = edge.from.split('.').pop();
  const port = fromNode?.outputs?.find((candidate) => candidate.id === portId);
  const flow = isFlowPort(port);
  return flow
    ? { stroke: FLOW_COLOR, dash: undefined }
    : { stroke: DATA_COLOR, dash: '4 3' };
}

export default function GraphEditorTool() {
  const [graphs, setGraphs] = useState([]);
  const [nodeTypes, setNodeTypes] = useState([]);
  const [selectedPath, setSelectedPath] = useState('');
  const [edit, setEdit] = useState(null);
  const [selectedNode, setSelectedNode] = useState('');
  const [selectedEdge, setSelectedEdge] = useState(-1);
  const [issues, setIssues] = useState([]);
  const [view, setView] = useState({ x: -20, y: -20, zoom: 1 });
  const [dragNode, setDragNode] = useState(null);
  const [connect, setConnect] = useState(null);
  const [pan, setPan] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const mountedRef = useRef(true);
  const svgRef = useRef(null);
  const [canvasSize, setCanvasSize] = useState({ width: 800, height: 520 });
  const [preview, setPreview] = useState(null);
  const [previewInfo, setPreviewInfo] = useState(null);
  const [previewError, setPreviewError] = useState('');
  const [previewBusy, setPreviewBusy] = useState(false);
  const [previewParams, setPreviewParams] = useState({
    mode: 'slice2d',
    span: 64,
    z: 0,
    zMin: 0,
    zMax: 7,
    slices: 4,
    fogAlpha: 0.45,
  });
  const previewTimerRef = useRef(null);
  // Preview request pipeline: one command in flight at a time, each tagged
  // with a sequence id so a stale response can never overwrite a newer one.
  const previewSequenceRef = useRef(0);
  const previewInFlightRef = useRef(false);
  const previewOwedRef = useRef(false);
  const [previewRefreshTick, setPreviewRefreshTick] = useState(0);

  const descriptorByType = useMemo(
    () => new Map(nodeTypes.map((descriptor) => [descriptor.id, descriptor])),
    [nodeTypes]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadGraphs();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadGraphs is stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // The svg only exists while a graph is open, so the canvas-size observer
  // attaches through the ref callback — a mount-time effect would run while
  // svgRef is still null and never observe, leaving canvasSize at its stale
  // default and skewing every screen→world mapping (the zoom-offset bug).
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

  const loadGraphs = useCallback(async () => {
    setBusy(true);
    try {
      const [list, types] = await Promise.all([
        sendCommand('noise.list'),
        sendCommand('graph.nodeTypes'),
      ]);
      if (!mountedRef.current) return;
      setGraphs(Array.isArray(list?.graphs) ? list.graphs : []);
      setNodeTypes(Array.isArray(types?.nodeTypes) ? types.nodeTypes : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list noises.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadGraphs();
  }, [loadGraphs]);

  const openGraph = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const opened = await sendCommand('noise.open', { path });
      if (!mountedRef.current) return;
      const graph = opened?.graph;
      setSelectedPath(graph?.relativePath || path);
      setEdit({
        name: graph?.name || '',
        databaseName: graph?.databaseName || '',
        nodes: (graph?.nodes || []).map((node) => ({
          id: node.id,
          type: node.type,
          x: finiteNumber(node.x, 0),
          y: finiteNumber(node.y, 0),
          properties: { ...(node.properties || {}) },
          inputs: node.inputs || [],
          outputs: node.outputs || [],
        })),
        edges: (graph?.edges || []).map((edge) => ({ from: edge.from, to: edge.to })),
      });
      setSelectedNode('');
      setSelectedEdge(-1);
      setIssues(Array.isArray(opened?.issues) ? opened.issues : []);
      setStatus(`Loaded ${graph?.relativePath || path}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${path}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  // --- preview ----------------------------------------------------------------

  const requestPreview = useCallback(async () => {
    if (!edit) return;
    // Only one preview may run at a time; while one is in flight remember
    // that a trailing run is owed instead of queueing another command. The
    // owed run re-enters through the debounce effect below (via
    // previewRefreshTick) so it uses the latest `edit` state, not this closure.
    if (previewInFlightRef.current) {
      previewOwedRef.current = true;
      return;
    }
    previewInFlightRef.current = true;
    const sequence = ++previewSequenceRef.current;
    setPreviewBusy(true);
    try {
      const result = await sendCommand('noise.preview', {
        // The inline document is preferred so the preview tracks unsaved
        // edits; the backend renders it the same way as a saved .noise file
        // (root output node, evaluated through the runtime evaluators).
        path: selectedPath || null,
        graph: {
          name: edit.name,
          databaseName: edit.databaseName || '',
          nodes: edit.nodes.map((node) => ({
            id: node.id,
            type: node.type,
            x: node.x,
            y: node.y,
            properties: node.properties,
            inputs: (node.inputs || []).map((port) => ({
              id: port.id, name: port.name, type: port.type, required: Boolean(port.required),
            })),
            outputs: (node.outputs || []).map((port) => ({
              id: port.id, name: port.name, type: port.type, required: false,
            })),
          })),
          edges: edit.edges.map((edge) => ({ from: edge.from, to: edge.to })),
        },
        ...previewParams,
      });
      if (!mountedRef.current) return;
      if (sequence !== previewSequenceRef.current) return;
      // The backend reports an unpreviewable graph (e.g. two root nodes before
      // wiring) as a normal result with an error message instead of a failed
      // command — mid-editing states must not raise CommandFailed events.
      if (result?.error) {
        setPreview(null);
        setPreviewInfo(result || null);
        setPreviewError(`Unable to preview: ${result.error}`);
      } else {
        setPreview(result?.imageDataUrl || null);
        setPreviewInfo(result || null);
        setPreviewError('');
      }
    } catch (failure) {
      if (!mountedRef.current) return;
      if (sequence !== previewSequenceRef.current) return;
      setPreview(null);
      setPreviewError(failureMessage(failure, 'Unable to preview.'));
    } finally {
      previewInFlightRef.current = false;
      if (previewOwedRef.current) {
        previewOwedRef.current = false;
        // Retrigger the debounce effect so the owed run picks up the latest
        // state; busy stays on through the trailing request.
        if (mountedRef.current) setPreviewRefreshTick((tick) => tick + 1);
      } else if (mountedRef.current) {
        setPreviewBusy(false);
      }
    }
  }, [edit, selectedPath, previewParams]);

  // Debounced re-preview on graph edits: property edits and node moves keep
  // resetting the timer, so the backend only rasterizes once the editing
  // settles (and never per keystroke).
  useEffect(() => {
    if (!edit) return undefined;
    if (previewTimerRef.current) clearTimeout(previewTimerRef.current);
    previewTimerRef.current = setTimeout(() => { requestPreview(); }, 600);
    return () => clearTimeout(previewTimerRef.current);
  }, [edit, previewParams, requestPreview, previewRefreshTick]);

  const newGraph = useCallback(() => {
    const seedType = nodeTypes.find((type) => type.id === 'noise.perlin')?.id || nodeTypes[0]?.id;
    const seed = seedType ? makeNode('start', seedType, 60, 60, descriptorByType) : null;
    setSelectedPath('');
    setSelectedNode('');
    setSelectedEdge(-1);
    setIssues([]);
    setEdit({ name: 'NewNoise', databaseName: '', nodes: seed ? [seed] : [], edges: [] });
    setStatus('New noise — save to write the .noise file.');
  }, [nodeTypes, descriptorByType]);

  const saveGraph = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('noise.save', {
        relativePath: selectedPath || null,
        name: edit.name,
        databaseName: edit.databaseName || '',
        nodes: edit.nodes.map((node) => ({
          id: node.id,
          type: node.type,
          x: node.x,
          y: node.y,
          properties: node.properties,
          inputs: (node.inputs || []).map((port) => ({
            id: port.id, name: port.name, type: port.type, required: Boolean(port.required),
          })),
          outputs: (node.outputs || []).map((port) => ({
            id: port.id, name: port.name, type: port.type, required: false,
          })),
        })),
        edges: edit.edges.map((edge) => ({ from: edge.from, to: edge.to })),
      });
      if (!mountedRef.current) return;
      const savedPath = result?.relativePath || selectedPath;
      setSelectedPath(savedPath || '');
      if (savedPath) {
        const validation = await sendCommand('noise.validate', { path: savedPath });
        if (mountedRef.current) setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      }
      setStatus(`Saved ${savedPath}`);
      requestPreview();
      await loadGraphs();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save noise.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadGraphs, requestPreview]);

  const validateGraph = useCallback(async () => {
    if (!selectedPath) return;
    setError('');
    setBusy(true);
    try {
      const validation = await sendCommand('noise.validate', { path: selectedPath });
      if (!mountedRef.current) return;
      setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      setStatus(`Validated ${selectedPath} — ${validation?.issues?.length || 0} issue(s).`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to validate noise.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [selectedPath]);

  // --- node / edge editing ---------------------------------------------------

  const addNode = useCallback((typeId) => {
    if (!edit || !descriptorByType.has(typeId)) return;
    setEdit((current) => {
      const world = screenToWorld({ x: canvasSize.width / 2, y: canvasSize.height / 2 }, view);
      const node = makeNode(nextNodeId(current.nodes, typeId), typeId, world.x, world.y, descriptorByType);
      setSelectedNode(node.id);
      setSelectedEdge(-1);
      return { ...current, nodes: [...current.nodes, node] };
    });
  }, [edit, view, canvasSize, descriptorByType]);

  const deleteSelected = useCallback(() => {
    if (!edit) return;
    setEdit((current) => {
      if (selectedEdge >= 0 && selectedEdge < current.edges.length) {
        setSelectedEdge(-1);
        return {
          ...current,
          edges: current.edges.filter((_, index) => index !== selectedEdge),
        };
      }
      if (selectedNode) {
        setSelectedNode('');
        return {
          ...current,
          nodes: current.nodes.filter((node) => node.id !== selectedNode),
          edges: current.edges.filter((edge) => !edge.from.startsWith(`${selectedNode}.`) && !edge.to.startsWith(`${selectedNode}.`)),
        };
      }
      return current;
    });
  }, [edit, selectedNode, selectedEdge]);

  const updateNodeProperty = useCallback((nodeId, propertyId, value) => {
    setEdit((current) => ({
      ...current,
      nodes: current.nodes.map((node) => (node.id === nodeId
        ? { ...node, properties: { ...node.properties, [propertyId]: value } }
        : node)),
    }));
  }, []);

  // --- viewport mapping ------------------------------------------------------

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
      // Anchor factor is OLD/NEW: keeping the cursor's world point at the same
      // screen spot means (point − x′)·z′ = (point − x)·z. The NEW/OLD ratio
      // inverted this and slid the camera a full screen-width per wheel notch.
      const scale = current.zoom / zoom;
      return {
        zoom,
        x: point.x - (point.x - current.x) * scale,
        y: point.y - (point.y - current.y) * scale,
      };
    });
  }, [svgWorldPoint]);

  // Minimap state: node rects for the shared GraphMinimap overlay plus a
  // recenter callback for its click/drag navigation.
  const minimapPositions = useMemo(() => {
    const rects = new Map();
    for (const node of edit?.nodes || []) {
      rects.set(node.id, { x: node.x, y: node.y, width: NODE_WIDTH, height: nodeHeight(node) });
    }
    return rects;
  }, [edit]);

  const centerViewOn = useCallback((worldX, worldY) => {
    setView((current) => ({
      zoom: current.zoom,
      x: worldX - canvasSize.width / 2 / current.zoom,
      y: worldY - canvasSize.height / 2 / current.zoom,
    }));
  }, [canvasSize.width, canvasSize.height]);

  const nodesForEdge = useMemo(
    () => new Map((edit?.nodes || []).map((node) => [node.id, node])),
    [edit]);

  const minimapDotColor = useCallback((nodeId) => {
    const node = nodesForEdge.get(nodeId);
    if (!node) return undefined;
    const type = String(node.type || '');
    return (type.startsWith('flow') || type.startsWith('exec')) ? FLOW_COLOR : DATA_COLOR;
  }, [nodesForEdge]);

  const onBackgroundPointerDown = useCallback((event) => {
    if (event.button !== 0 && event.button !== 1) return;
    setSelectedNode('');
    setSelectedEdge(-1);
    setPan({ clientX: event.clientX, clientY: event.clientY, view: { ...view } });
    // Capture so the pan keeps tracking and the pointerup is delivered
    // to the svg even when the mouse is released outside the window.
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
      setEdit((current) => ({
        ...current,
        nodes: current.nodes.map((node) => (node.id === dragNode.id
          ? {
            ...node,
            // Grab offset is stored in svg-screen px (see startNodeDrag),
            // divided by the live zoom so zooming mid-drag keeps the node
            // anchored under the physical mouse.
            x: Math.round((point.x - dragNode.offsetX / view.zoom) * 10) / 10,
            y: Math.round((point.y - dragNode.offsetY / view.zoom) * 10) / 10,
          }
          : node)),
      }));
      return;
    }
    if (connect) {
      const screen = svgScreenPoint(event);
      if (screen) setConnect((current) => ({ ...current, cursorScreen: screen }));
    }
  }, [pan, dragNode, connect, view, svgWorldPoint, svgScreenPoint]);

  const endPointer = useCallback(() => {
    setPan(null);
    setDragNode(null);
    setConnect((current) => {
      if (!current) return null;
      // Dropped outside any port: cancel the pending link.
      return current.overPort ? current : null;
    });
  }, []);

  const startNodeDrag = useCallback((node, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedNode(node.id);
    setSelectedEdge(-1);
    const point = svgWorldPoint(event);
    if (!point) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    // Grab offset in svg-screen px; onPointerMove divides by the live zoom
    // so a mid-drag zoom cannot desync the node from the physical mouse.
    setDragNode({
      id: node.id,
      offsetX: (point.x - node.x) * view.zoom,
      offsetY: (point.y - node.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  // Wire severing (adapted from SceneGraphTool's wire severing): edges are
  // removed through the same in-memory write path the Delete-edge button
  // uses (setEdit; noise.save persists). This tool has no toast/undo system
  // — the status line is its feedback channel, matching the existing delete.
  const severEdges = useCallback((predicate, label) => {
    if (!edit) return;
    const removed = edit.edges.filter(predicate);
    if (removed.length === 0) return;
    setEdit({ ...edit, edges: edit.edges.filter((edge) => !predicate(edge)) });
    setSelectedEdge(-1);
    setStatus(`Disconnected ${label}${removed.length > 1 ? ` (${removed.length} links)` : ''}`);
  }, [edit]);

  const startConnect = useCallback((node, port, direction, event) => {
    // Alt+click a wired port severs every edge touching it (Unreal muscle
    // memory); an unwired port is a no-op (severEdges returns early).
    if (event.button === 0 && event.altKey) {
      event.preventDefault();
      event.stopPropagation();
      severEdges(
        (edge) => edge.from === `${node.id}.${port.id}` || edge.to === `${node.id}.${port.id}`,
        `${node.id}.${port.id}`);
      return;
    }
    event.preventDefault();
    event.stopPropagation();
    setSelectedEdge(-1);
    const screen = svgScreenPoint(event);
    event.currentTarget.setPointerCapture(event.pointerId);
    setConnect({
      fromNode: node.id,
      fromPort: port.id,
      fromDirection: direction,
      fromType: port.type,
      // Cursor lives in svg-screen space and is converted to world at use
      // time, so zooming mid-drag cannot desync the line from the mouse.
      cursorScreen: screen,
      overPort: null,
    });
  }, [svgScreenPoint, severEdges]);

  // Picks an existing edge up at one of its endpoints (see EDGE_ENDPOINT_GRAB
  // in renderEdge): the wire follows the cursor as a pending link drawn from
  // the still-anchored opposite end — grabbed at its input end the pending
  // wire is redrawn from the source output (dropping on another compatible
  // input re-routes it), grabbed at its output end from the target input
  // (dropping on another compatible output re-routes it). The release
  // resolves in onPointerUp: compatible port → re-route, empty space →
  // sever, stationary press-release → no-op.
  const startRewire = useCallback((edge, end, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedEdge(-1);
    const screen = svgScreenPoint(event);
    event.currentTarget.setPointerCapture(event.pointerId);
    const [anchorNodeId, anchorPortId] = (end === 'to' ? edge.from : edge.to).split('.');
    const anchorNode = nodesForEdge.get(anchorNodeId);
    const anchorPort = (end === 'to' ? anchorNode?.outputs : anchorNode?.inputs)
      ?.find((candidate) => candidate.id === anchorPortId);
    setConnect({
      fromNode: anchorNodeId,
      fromPort: anchorPortId,
      fromDirection: end === 'to' ? 'output' : 'input',
      fromType: anchorPort?.type || 'any',
      // Cursor lives in svg-screen space and is converted to world at use
      // time, so zooming mid-drag cannot desync the line from the mouse.
      cursorScreen: screen,
      overPort: null,
      // The grabbed edge's triple: removed on an empty-space drop (sever) or
      // replaced on a port drop (re-route) — never left dangling.
      rewire: { from: edge.from, to: edge.to },
      // Screen-space grab origin: a stationary press-release must not sever
      // the wire (same slop rule as the scene graph tool's node click).
      grabX: event.clientX,
      grabY: event.clientY,
    });
  }, [svgScreenPoint, nodesForEdge]);

  // While a link is pending, every port hit-test feeds overPort; pointerup
  // over a compatible opposite-direction port creates the edge.
  const pendingTargets = useMemo(() => {
    if (!connect || !edit) return [];
    return edit.nodes.flatMap((node) => [
      ...node.inputs.map((port) => ({ node, port, direction: 'input' })),
      ...node.outputs.map((port) => ({ node, port, direction: 'output' })),
    ]).filter((target) => {
      if (target.node.id === connect.fromNode) return false;
      if (target.direction === connect.fromDirection) return false;
      const [fromType, toType] = connect.fromDirection === 'output'
        ? [connect.fromType, target.port.type]
        : [target.port.type, connect.fromType];
      return portTypesCompatible(fromType, toType);
    });
  }, [connect, edit]);

  useEffect(() => {
    if (!connect || !connect.cursorScreen) return;
    // Convert the screen-space cursor with the live view: zoom or pan
    // mid-drag re-runs this effect, so the hovered port stays the one
    // actually under the physical mouse.
    const world = screenToWorld(connect.cursorScreen, view);
    // Nearest compatible port wins; ties go to the closest row so a cursor
    // between two ports picks the intended one.
    let best = null;
    let bestScore = Infinity;
    for (const target of pendingTargets) {
      const position = portPosition(target.node, target.port.id, target.direction);
      const score = portHitScore(world, position, view.zoom);
      if (score !== null && score < bestScore) {
        bestScore = score;
        best = target;
      }
    }
    const overPort = best
      ? { node: best.node.id, port: best.port.id, direction: best.direction }
      : null;
    setConnect((current) => (current && current.overPort !== overPort
      ? { ...current, overPort }
      : current));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [connect?.cursorScreen?.x, connect?.cursorScreen?.y, view]);

  const finishConnect = useCallback(() => {
    setConnect((current) => {
      if (!current || !current.overPort) return null;
      const fromKey = current.fromDirection === 'output'
        ? `${current.fromNode}.${current.fromPort}`
        : `${current.overPort.node}.${current.overPort.port}`;
      const toKey = current.fromDirection === 'output'
        ? `${current.overPort.node}.${current.overPort.port}`
        : `${current.fromNode}.${current.fromPort}`;
      setEdit((editCurrent) => {
        if (!editCurrent) return editCurrent;
        // Data inputs keep a single source: replace an existing edge into the
        // same input; flow outputs fan out freely.
        const toNodeId = current.fromDirection === 'output' ? current.overPort.node : current.fromNode;
        const toPortId = current.fromDirection === 'output' ? current.overPort.port : current.fromPort;
        const toPort = editCurrent.nodes
          .find((node) => node.id === toNodeId)?.inputs
          ?.find((port) => port.id === toPortId);
        const filtered = isFlowPort(toPort)
          ? editCurrent.edges
          : editCurrent.edges.filter((edge) => edge.to !== toKey);
        return {
          ...editCurrent,
          edges: [...filtered.filter((edge) => !(edge.from === fromKey && edge.to === toKey)), { from: fromKey, to: toKey }],
        };
      });
      return null;
    });
  }, []);

  // Pointerup ends every gesture: commit a pending link (when hovering a
  // compatible port) and always release pan / node-drag. Each gesture
  // captures the pointer on pointerdown, so this fires even when the
  // mouse is released over another window — a node never keeps
  // following the cursor after release.
  const onPointerUp = useCallback((event) => {
    setPan(null);
    setDragNode(null);
    // A re-wire release resolves before the generic commit: the pending link
    // carries the grabbed edge's triple, and the release either re-routes it
    // (compatible port under the cursor — the tool's existing replacement
    // rule still applies), severs it (empty space, the same in-memory write
    // the Delete-edge button uses) or — on a stationary press-release —
    // leaves it untouched (travel slop gate, so a plain click never severs).
    const rewired = connect?.rewire;
    if (rewired) {
      setConnect(null);
      setSelectedEdge(-1);
      const travelled = Boolean(event)
        && Math.hypot(event.clientX - connect.grabX, event.clientY - connect.grabY)
          > NODE_CLICK_SLOP_PX;
      if (!travelled) return;
      if (connect.overPort) {
        const fromKey = connect.fromDirection === 'output'
          ? `${connect.fromNode}.${connect.fromPort}`
          : `${connect.overPort.node}.${connect.overPort.port}`;
        const toKey = connect.fromDirection === 'output'
          ? `${connect.overPort.node}.${connect.overPort.port}`
          : `${connect.fromNode}.${connect.fromPort}`;
        // Dropping the wire back exactly where it came from is a no-op.
        if (fromKey === rewired.from && toKey === rewired.to) return;
        const toNodeId = connect.fromDirection === 'output'
          ? connect.overPort.node : connect.fromNode;
        const toPortId = connect.fromDirection === 'output'
          ? connect.overPort.port : connect.fromPort;
        setEdit((editCurrent) => {
          if (!editCurrent) return editCurrent;
          const toPort = editCurrent.nodes
            .find((node) => node.id === toNodeId)?.inputs
            ?.find((port) => port.id === toPortId);
          // Re-route = move: the grabbed edge is removed from its old triple
          // first, then the normal replacement rule applies (data inputs
          // keep a single source, flow inputs fan out).
          const withoutOld = editCurrent.edges.filter(
            (edge) => !(edge.from === rewired.from && edge.to === rewired.to));
          const filtered = isFlowPort(toPort)
            ? withoutOld
            : withoutOld.filter((edge) => edge.to !== toKey);
          return {
            ...editCurrent,
            edges: [
              ...filtered.filter((edge) => !(edge.from === fromKey && edge.to === toKey)),
              { from: fromKey, to: toKey },
            ],
          };
        });
        setStatus(`Rewired ${rewired.from} → ${toKey}`);
        return;
      }
      // Dropped into empty space = sever the connection.
      setEdit((editCurrent) => {
        if (!editCurrent) return editCurrent;
        return {
          ...editCurrent,
          edges: editCurrent.edges.filter(
            (edge) => !(edge.from === rewired.from && edge.to === rewired.to)),
        };
      });
      setStatus(`Disconnected ${rewired.from} → ${rewired.to}`);
      return;
    }
    finishConnect();
  }, [connect, finishConnect]);

  // --- render ----------------------------------------------------------------

  // Live output previews keyed by "nodeId.portId"; recomputed whenever the
  // graph or its properties change, so the values track edits instantly.
  const previewsByPort = useMemo(() => {
    const map = new Map();
    if (!edit) return map;
    const nodesById = new Map(edit.nodes.map((node) => [node.id, node]));
    const sourceByInput = new Map(edit.edges.map((edge) => [edge.to, edge.from]));
    edit.nodes.forEach((node) => {
      const preview = nodeOutputPreview(node, nodesById, sourceByInput);
      if (preview) map.set(`${node.id}.${preview.port}`, preview.value);
    });
    return map;
  }, [edit]);

  const selected = edit?.nodes.find((node) => node.id === selectedNode) || null;

  const paletteByCategory = useMemo(() => {
    // The noise tool shows the noise palette plus the math combines (add /
    // multiply / min / max / lerp) needed to mix noise chains; everything
    // else (sample/dialogue/anim) stays in the graph editor's palette.
    const groups = new Map();
    nodeTypes
      .filter((descriptor) => {
        const id = String(descriptor.id || '');
        return id.startsWith('noise.') || id.startsWith('math.');
      })
      .forEach((descriptor) => {
        const category = descriptor.category || 'Other';
        if (!groups.has(category)) groups.set(category, []);
        groups.get(category).push(descriptor);
      });
    return [...groups.entries()];
  }, [nodeTypes]);

  const viewBox = `${view.x} ${view.y} ${canvasSize.width / view.zoom} ${canvasSize.height / view.zoom}`;

  const renderEdge = (edge, index) => {
    const fromNode = nodesForEdge.get(edge.from.split('.')[0]);
    const toNode = nodesForEdge.get(edge.to.split('.')[0]);
    if (!fromNode || !toNode) return null;
    const from = portPosition(fromNode, edge.from.split('.')[1], 'output');
    const to = portPosition(toNode, edge.to.split('.')[1], 'input');
    const colors = edgeColors({ ...edge, _nodes: { [edge.from.split('.')[0]]: fromNode } });
    const isSelected = selectedEdge === index;
    // While this edge is being re-wired (grabbed at an endpoint) its visible
    // geometry hides and the pending wire takes over; the hit band below
    // stays mounted so it keeps holding pointer capture for the drag.
    const rewiring = Boolean(connect?.rewire
      && connect.rewire.from === edge.from && connect.rewire.to === edge.to);
    const midX = (from.x + to.x) / 2;
    const d = `M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`;
    return (
      <g key={`${edge.from}->${edge.to}`}>
        <path
          d={d}
          fill="none"
          strokeWidth={isSelected ? 3 : 2}
          strokeDasharray={colors.dash}
          style={{
            pointerEvents: 'none',
            stroke: rewiring
              ? 'transparent'
              : isSelected ? 'var(--t2d-text-primary)' : colors.stroke,
          }}
        />
        {/* Interaction band: click-select and endpoint grab. A press within
            EDGE_ENDPOINT_GRAB of either endpoint picks the wire up instead of
            selecting it (Alt+click there severs it); a middle-of-the-wire
            press keeps the existing click-select gesture. Drop resolution
            lives in onPointerUp: compatible port → re-route, empty space →
            sever, stationary press-release → no-op. */}
        <path
          d={d}
          fill="none"
          strokeWidth={10}
          stroke="transparent"
          style={{ pointerEvents: 'stroke', cursor: 'pointer' }}
          onPointerDown={(event) => {
            if (connect || dragNode || pan) return; // a drag is already live
            const point = svgWorldPoint(event);
            const grab = EDGE_ENDPOINT_GRAB / view.zoom;
            const nearFrom = Boolean(point)
              && Math.hypot(point.x - from.x, point.y - from.y) <= grab;
            const nearTo = Boolean(point)
              && Math.hypot(point.x - to.x, point.y - to.y) <= grab;
            if (event.button !== 0 || (!nearFrom && !nearTo)) {
              // Middle-of-the-wire press (or a non-primary button): the
              // existing click-select gesture, unchanged.
              event.preventDefault();
              event.stopPropagation();
              setSelectedEdge(index);
              setSelectedNode('');
              return;
            }
            event.preventDefault();
            event.stopPropagation();
            if (event.altKey) {
              // Alt+click an edge endpoint severs that connection.
              severEdges(
                (candidate) => candidate.from === edge.from && candidate.to === edge.to,
                `${edge.from} → ${edge.to}`);
              return;
            }
            startRewire(edge, nearTo ? 'to' : 'from', event);
          }}
        />
      </g>
    );
  };

  return (
    <section className="panel graph-editor">
      <div className="graph-editor-layout" style={{ display: 'flex', gap: 12, height: '100%' }}>
        <aside style={{ width: 220, flexShrink: 0, overflowY: 'auto' }}>
          <span className="micro-label cyan">NOISES</span>
          <div className="tool-buttons">
            <button type="button" onClick={newGraph} disabled={busy}>New graph</button>
          </div>
          <ul className="graph-list">
            {graphs.map((graph) => (
              <li key={graph.relativePath}>
                <button
                  type="button"
                  onClick={() => openGraph(graph.relativePath)}
                  disabled={busy}
                  className={graph.relativePath === selectedPath ? 'is-selected' : undefined}
                >
                  {graph.relativePath}
                  {graph.issue ? ` ⚠ ${graph.issue}` : ''}
                </button>
              </li>
            ))}
            {graphs.length === 0 && <li className="muted">No .noise files yet.</li>}
          </ul>

          <span className="micro-label cyan">NODE TYPES</span>
          {paletteByCategory.map(([category, descriptors]) => (
            <div key={category} style={{ margin: '6px 0' }}>
              <div className="muted" style={{ fontSize: 11 }}>{category}</div>
              <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
                {descriptors.map((descriptor) => (
                  <button
                    key={descriptor.id}
                    type="button"
                    onClick={() => addNode(descriptor.id)}
                    disabled={busy || !edit}
                    title={descriptor.description}
                  >
                    {descriptor.displayName}
                  </button>
                ))}
              </div>
            </div>
          ))}
          {nodeTypes.length === 0 && <p className="muted">No node types registered.</p>}
        </aside>

        <div style={{ flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', gap: 8, position: 'relative' }}>
          {edit ? (
            <>
              <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
                <label>
                  Name{' '}
                  <input
                    value={edit.name}
                    onChange={(event) => setEdit({ ...edit, name: event.target.value })}
                  />
                </label>
                <button type="button" onClick={saveGraph} disabled={busy}>
                  {selectedPath ? 'Save' : 'Save as new'}
                </button>
                <button type="button" onClick={validateGraph} disabled={busy || !selectedPath}>
                  Validate
                </button>
                <span className="muted">Drag background to pan, wheel to zoom.</span>
              </div>

              <GraphMinimap
                positions={minimapPositions}
                colorFor={minimapDotColor}
                canvasSize={canvasSize}
                view={view}
                onCenterOn={centerViewOn}
                label="Noise graph minimap"
              />
              <svg
                ref={attachSvg}
                viewBox={viewBox}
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

                {edit.edges.map(renderEdge)}

                {connect && connect.cursorScreen && (() => {
                  const fromNode = nodesForEdge.get(connect.fromNode);
                  if (!fromNode) return null;
                  const from = portPosition(fromNode, connect.fromPort, connect.fromDirection);
                  // The pending line tracks the mouse exactly, and snaps
                  // onto the hovered port so the drop point is visually
                  // unambiguous.
                  const overNode = connect.overPort
                    ? nodesForEdge.get(connect.overPort.node)
                    : null;
                  const over = overNode
                    ? portPosition(overNode, connect.overPort.port, connect.overPort.direction)
                    : screenToWorld(connect.cursorScreen, view);
                  return (
                    <line
                      x1={from.x}
                      y1={from.y}
                      x2={over.x}
                      y2={over.y}
                      strokeDasharray="5 4"
                      strokeWidth={2}
                      style={{ stroke: connect.overPort ? FLOW_COLOR : 'var(--t2d-text-muted)' }}
                    />
                  );
                })()}

                {edit.nodes.map((node) => {
                  const descriptor = descriptorByType.get(node.type);
                  const isSelected = selectedNode === node.id;
                  const portRows = Math.max(node.inputs?.length || 0, node.outputs?.length || 0, 1);
                  const propertyCount = descriptor?.properties?.length || 0;
                  const height = nodeHeight(node, propertyCount);
                  return (
                    <g key={node.id}>
                      <rect
                        x={node.x}
                        y={node.y}
                        width={NODE_WIDTH}
                        height={height}
                        rx={6}
                        strokeWidth={isSelected ? 2 : 1}
                        style={{
                          cursor: 'grab',
                          fill: isSelected ? 'var(--bg-surface)' : 'var(--bg-panel)',
                          stroke: isSelected ? 'var(--neon-amber)' : 'var(--border-subtle)',
                        }}
                        onPointerDown={(event) => startNodeDrag(node, event)}
                      />
                      <text
                        x={node.x + NODE_WIDTH / 2}
                        y={node.y + 16}
                        textAnchor="middle"
                        fontSize={12}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-primary)' }}
                      >
                        {descriptor?.displayName || node.type}
                      </text>
                      {node.inputs.map((port, index) => (
                        <circle
                          key={`in-${port.id}`}
                          cx={node.x}
                          cy={node.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : DATA_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(node, port, 'input', event)}
                        />
                      ))}
                      {node.outputs.map((port, index) => (
                        <circle
                          key={`out-${port.id}`}
                          cx={node.x + NODE_WIDTH}
                          cy={node.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : DATA_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(node, port, 'output', event)}
                        />
                      ))}
                      {node.inputs.map((port, index) => (
                        <text
                          key={`in-label-${port.id}`}
                          x={node.x + 10}
                          y={node.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                          fill={port.required ? WARNING_COLOR : 'var(--t2d-text-muted)'}
                          fontSize={10}
                          style={{ pointerEvents: 'none' }}
                        >
                          {port.name || port.id}{port.required ? ' *' : ''}
                        </text>
                      ))}
                      {node.outputs.map((port, index) => {
                        const preview = previewsByPort.get(`${node.id}.${port.id}`);
                        const hasPreview = preview !== undefined;
                        return (
                          <text
                            key={`out-label-${port.id}`}
                            x={node.x + NODE_WIDTH - 10}
                            y={node.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                            textAnchor="end"
                            fontSize={10}
                            style={{
                              pointerEvents: 'none',
                              fill: hasPreview ? 'var(--t2d-text-primary)' : 'var(--t2d-text-muted)',
                            }}
                          >
                            {hasPreview
                              ? `${port.name || port.id} = ${formatPreviewValue(preview)}`
                              : port.name || port.id}
                          </text>
                        );
                      })}
                      {propertyCount > 0 && (
                        // Inline property editor: every node carries its own
                        // editable properties at all times, no panel needed.
                        <foreignObject
                          x={node.x + 6}
                          y={node.y + HEADER_HEIGHT + portRows * PORT_ROW_HEIGHT + 2}
                          width={NODE_WIDTH - 12}
                          height={propertyCount * PROPERTY_ROW_HEIGHT + 4}
                          onPointerDown={(event) => {
                            // Don't pan/deselect behind the editor; editing
                            // a property also selects the node.
                            event.stopPropagation();
                            setSelectedNode(node.id);
                            setSelectedEdge(-1);
                          }}
                        >
                          <div style={{ display: 'flex', flexDirection: 'column', gap: 2 }}>
                            {(descriptor?.properties || []).map((property) => (
                              <label
                                key={property.id}
                                style={{ display: 'block', fontSize: 9, color: 'var(--t2d-text-muted)', lineHeight: '11px' }}
                              >
                                {property.name || property.id}
                                {property.type === 'bool' ? (
                                  <input
                                    type="checkbox"
                                    checked={Boolean(node.properties[property.id])}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.checked)}
                                  />
                                ) : Array.isArray(property.options) && property.options.length > 0 ? (
                                  <select
                                    style={propInputStyle}
                                    value={node.properties[property.id] ?? property.default ?? ''}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                  >
                                    {property.options.map((option) => (
                                      <option key={option} value={option}>{option}</option>
                                    ))}
                                  </select>
                                ) : property.type === 'number' ? (
                                  <NumberInput
                                    style={propInputStyle}
                                    value={finiteNumber(node.properties[property.id], finiteNumber(property.default, 0))}
                                    onCommit={(parsed) => updateNodeProperty(node.id, property.id, parsed)}
                                  />
                                ) : (
                                  <input
                                    style={propInputStyle}
                                    value={node.properties[property.id] ?? property.default ?? ''}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                  />
                                )}
                              </label>
                            ))}
                          </div>
                        </foreignObject>
                      )}
                    </g>
                  );
                })}
              </svg>

              {issues.length > 0 && (
                <div style={{ maxHeight: 110, overflowY: 'auto' }}>
                  {issues.map((issue, index) => (
                    <p key={index} style={{ color: issue.severity === 'error' ? ERROR_COLOR : WARNING_COLOR, margin: '2px 0', fontSize: 12 }}>
                      {issue.severity === 'error' ? '⛔' : '⚠'} {issue.message}
                    </p>
                  ))}
                </div>
              )}

              {selected ? (
                <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                  <span className="muted">{selected.id} ({selected.type})</span>
                  <button type="button" onClick={deleteSelected}>Delete node</button>
                </div>
              ) : selectedEdge >= 0 && selectedEdge < edit.edges.length ? (
                <div className="tool-buttons">
                  <span className="muted">{edit.edges[selectedEdge].from} → {edit.edges[selectedEdge].to}</span>
                  <button type="button" onClick={deleteSelected}>Delete edge</button>
                </div>
              ) : (
                <p className="muted">Properties are edited on each node; select a node or an edge to delete it.</p>
              )}
            </>
          ) : (
            <p className="muted">Open a graph from the list, or create a new one.</p>
          )}

          {status && <p className="muted">{status}</p>}
          {error && <p style={{ color: ERROR_COLOR }}>{error}</p>}
        </div>

        <aside style={{ width: 300, flexShrink: 0, display: 'flex', flexDirection: 'column', gap: 8, overflowY: 'auto' }}>
          <span className="micro-label cyan">PREVIEW</span>
          <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
            <select
              value={previewParams.mode}
              onChange={(event) => setPreviewParams({ ...previewParams, mode: event.target.value })}
            >
              <option value="slice2d">2D slice</option>
              <option value="slice3d">3D z-slice</option>
              <option value="fog">Z fog</option>
            </select>
            <button type="button" onClick={requestPreview} disabled={previewBusy || !edit}>
              {previewBusy ? 'Rendering…' : 'Refresh'}
            </button>
          </div>
          {previewParams.mode === 'slice3d' ? (
            <label className="muted" style={{ fontSize: 11 }}>
              z{' '}
              <NumberInput
                step="any"
                style={{ width: 72 }}
                value={previewParams.z}
                onCommit={(parsed) => setPreviewParams((current) => ({ ...current, z: parsed }))}
              />
            </label>
          ) : null}
          {previewParams.mode === 'fog' ? (
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
              <label className="muted" style={{ fontSize: 11 }}>
                zMin{' '}
                <NumberInput
                  step="any"
                  style={{ width: 56 }}
                  value={previewParams.zMin}
                  onCommit={(parsed) => setPreviewParams((current) => ({ ...current, zMin: parsed }))}
                />
              </label>
              <label className="muted" style={{ fontSize: 11 }}>
                zMax{' '}
                <NumberInput
                  step="any"
                  style={{ width: 56 }}
                  value={previewParams.zMax}
                  onCommit={(parsed) => setPreviewParams((current) => ({ ...current, zMax: parsed }))}
                />
              </label>
              <label className="muted" style={{ fontSize: 11 }}>
                slices{' '}
                <NumberInput
                  min="1"
                  max="32"
                  style={{ width: 48 }}
                  value={previewParams.slices}
                  onCommit={(parsed) => setPreviewParams((current) => ({ ...current, slices: Math.max(1, Math.round(parsed)) }))}
                />
              </label>
              <label className="muted" style={{ fontSize: 11 }}>
                fog α{' '}
                <NumberInput
                  step="0.05"
                  min="0"
                  max="1"
                  style={{ width: 52 }}
                  value={previewParams.fogAlpha}
                  onCommit={(parsed) => setPreviewParams((current) => ({ ...current, fogAlpha: Math.min(1, Math.max(0, parsed)) }))}
                />
              </label>
            </div>
          ) : null}
          <label className="muted" style={{ fontSize: 11 }}>
            span{' '}
            <NumberInput
              step="1"
              min="1"
              style={{ width: 64 }}
              value={previewParams.span}
              onCommit={(parsed) => setPreviewParams((current) => ({ ...current, span: Math.max(1, parsed) }))}
            />{' '}
            tiles across
          </label>
          {preview ? (
            <img
              src={preview}
              alt="noise preview"
              style={{ width: '100%', imageRendering: 'pixelated', border: '1px solid var(--border-subtle)', borderRadius: 4 }}
            />
          ) : (
            <p className="muted">No preview yet — editing settles or refreshes it.</p>
          )}
          {previewInfo ? (
            <p className="muted" style={{ fontSize: 11 }}>
              {previewInfo.width}×{previewInfo.height} · span {previewInfo.span} tiles
              {previewInfo.mode === 'slice3d' ? ` · z ${previewInfo.z}` : ''}
              {previewInfo.mode === 'fog'
                ? ` · z ${previewInfo.zMin}..${previewInfo.zMax} · ${previewInfo.slices} slices · α ${previewInfo.fogAlpha}`
                : ''}
            </p>
          ) : null}
          {previewError ? <p style={{ color: ERROR_COLOR, fontSize: 12 }}>{previewError}</p> : null}
        </aside>
      </div>
    </section>
  );
}

function makeNode(id, typeId, x, y, descriptorByType) {
  const descriptor = descriptorByType.get(typeId);
  const properties = {};
  (descriptor?.properties || []).forEach((property) => {
    if (property.default !== undefined && property.default !== null) {
      properties[property.id] = property.default;
    }
  });
  return {
    id,
    type: typeId,
    x: Math.round(x * 10) / 10,
    y: Math.round(y * 10) / 10,
    properties,
    inputs: (descriptor?.inputs || []).map((port) => ({
      id: port.id, name: port.name, type: port.type, required: Boolean(port.required),
    })),
    outputs: (descriptor?.outputs || []).map((port) => ({
      id: port.id, name: port.name, type: port.type, required: false,
    })),
  };
}

function nextNodeId(nodes, typeId) {
  const base = (typeId.split('.').pop() || 'node').replace(/[^a-zA-Z0-9]/g, '') || 'node';
  const ids = new Set(nodes.map((node) => node.id));
  let index = 1;
  while (ids.has(`${base}${index}`)) index += 1;
  return `${base}${index}`;
}
