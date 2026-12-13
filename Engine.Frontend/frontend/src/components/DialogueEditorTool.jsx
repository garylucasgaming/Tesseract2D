import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import GraphMinimap from './GraphMinimap.jsx';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged', 'DatabaseChanged']);
const SELF_SOURCES = new Set(['dialogue.save', 'dialogue.row.set', 'dialogue.sampleDatabase']);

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
const ROW_SLACK = 8;
// Grabbing an EXISTING edge within this screen distance of one of its
// endpoints picks the wire up (drag-off re-wire) instead of click-selecting
// it — middle-of-the-wire presses keep the select gesture. Same pattern as
// SceneGraphTool's edge bands.
const EDGE_ENDPOINT_GRAB = 26;
// A grabbed edge dropped into empty space severs only once the drag has
// travelled this far; a stationary press-release is a no-op, never an
// accidental disconnect.
const WIRE_SEVER_SLOP_PX = 4;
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

// A line node renders one flow output per entry on its bound row's Choices
// list. Port ids are index-stable (choice0..choiceN-1) so editing choice text
// in the database only renames ports; edges always store which port they come
// from, so they survive renames untouched.
const CHOICE_PORT_PATTERN = /^choice\d+$/;

// Choice labels from a row schema's Choices field, which round-trips as
// comma-separated text (mirror of the backend's collection token). Returns
// null when the row schema has not loaded or has no Choices field — the
// node's stored outputs then stand as-is.
function rowChoiceTexts(rowSchema) {
  const field = (rowSchema?.fields || []).find((candidate) => (
    candidate.name === 'Choices' && candidate.kind === 'collection'));
  if (!field) return null;
  const value = String(field.value ?? '').trim();
  if (value.length === 0) return [];
  return value.split(',').map((text) => text.trim());
}

// Full effective outputs for a line node: its stored non-choice ports plus
// one flow port per Choices entry. Null when the row is unresolvable (no
// database binding, no dataId, or no loaded schema).
function lineChoiceOutputs(node, databaseName, rowSchemas) {
  if (String(node.type) !== 'dialogue.line' || !databaseName || !node.properties?.dataId) return null;
  const choices = rowChoiceTexts(rowSchemas[node.properties.dataId]);
  if (choices === null) return null;
  const statics = (node.outputs || []).filter((port) => !CHOICE_PORT_PATTERN.test(port.id));
  const choicePorts = choices.map((text, index) => ({
    id: `choice${index}`,
    name: text || `Choice ${index + 1}`,
    type: 'flow',
    required: false,
  }));
  return [...statics, ...choicePorts];
}

function samePortList(left, right) {
  if (left.length !== right.length) return false;
  return left.every((port, index) => (
    port.id === right[index].id && port.name === right[index].name && port.type === right[index].type));
}

export default function DialogueEditorTool() {
  const [graphs, setGraphs] = useState([]);
  const [nodeTypes, setNodeTypes] = useState([]);
  const [databases, setDatabases] = useState([]);
  const [rows, setRows] = useState([]);
  const [rowSchemas, setRowSchemas] = useState({});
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
      const [list, types, databaseList] = await Promise.all([
        sendCommand('dialogue.list'),
        sendCommand('dialogue.nodeTypes'),
        sendCommand('dialogue.databases'),
      ]);
      if (!mountedRef.current) return;
      setGraphs(Array.isArray(list?.graphs) ? list.graphs : []);
      setNodeTypes(Array.isArray(types?.nodeTypes) ? types.nodeTypes : []);
      setDatabases(Array.isArray(databaseList?.databases) ? databaseList.databases : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list dialogue graphs.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadGraphs();
  }, [loadGraphs]);

  // Rows for the currently bound database feed every line node's row picker.
  useEffect(() => {
    const databaseName = edit?.databaseName;
    if (!databaseName) {
      setRows([]);
      return undefined;
    }

    let cancelled = false;
    sendCommand('dialogue.rows', { databaseName })
      .then((result) => {
        if (!cancelled && mountedRef.current) {
          setRows(Array.isArray(result?.rows) ? result.rows : []);
        }
      })
      .catch((failure) => {
        if (!cancelled && mountedRef.current) {
          setError(failureMessage(failure, 'Failed to list dialogue rows.'));
        }
      });
    return () => { cancelled = true; };
  }, [edit?.databaseName]);

  // Field values for every referenced row. The signature keeps drags and
  // unrelated node edits from refetching the same schemas.
  const dataIdSignature = useMemo(
    () => (edit?.nodes || []).map((node) => node.properties?.dataId || '').sort().join('|'),
    [edit]);
  useEffect(() => {
    const databaseName = edit?.databaseName;
    if (!databaseName || !dataIdSignature) {
      setRowSchemas({});
      return undefined;
    }

    let cancelled = false;
    const assetIds = [...new Set(dataIdSignature.split('|').filter(Boolean))];
    Promise.all(assetIds.map((assetId) => sendCommand('dialogue.rowSchema', { databaseName, assetId })
      .then((schema) => [assetId, schema])
      .catch(() => [assetId, null])))
      .then((entries) => {
        if (!cancelled && mountedRef.current) {
          setRowSchemas(Object.fromEntries(entries.filter(([, schema]) => schema)));
        }
      });
    return () => { cancelled = true; };
  }, [edit?.databaseName, dataIdSignature]);

  // Keep line nodes' outputs in step with their bound row's Choices list: the
  // ports are derived from the row, not stored on the node. Port ids are
  // index-stable, so text edits keep edges; shrinking the list drops edges
  // from removed choice ports here and the backend validator reports any
  // stale file that slips through.
  useEffect(() => {
    setEdit((current) => {
      if (!current) return current;
      let changed = false;
      const nodes = current.nodes.map((node) => {
        const outputs = lineChoiceOutputs(node, current.databaseName, rowSchemas);
        if (!outputs || samePortList(outputs, node.outputs || [])) return node;
        changed = true;
        return { ...node, outputs };
      });
      if (!changed) return current;
      const validPorts = new Map(nodes.map((node) => [node.id, new Set((node.outputs || []).map((port) => port.id))]));
      return {
        ...current,
        nodes,
        edges: current.edges.filter((edge) => {
          const separator = edge.from.indexOf('.');
          const fromNode = edge.from.slice(0, separator);
          const fromPort = edge.from.slice(separator + 1);
          const ports = validPorts.get(fromNode);
          // Only choice ports are row-derived; every other source port is
          // structural and must never be dropped by this sync.
          return !ports || ports.has(fromPort) || !CHOICE_PORT_PATTERN.test(fromPort);
        }),
      };
    });
  }, [edit?.databaseName, dataIdSignature, rowSchemas]);

  const openGraph = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const opened = await sendCommand('dialogue.open', { path });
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

  const newGraph = useCallback(() => {
    const seedType = nodeTypes.find((descriptor) => descriptor.id === 'dialogue.line')?.id
      || nodeTypes[0]?.id;
    const seed = seedType ? makeNode('start', seedType, 60, 60, descriptorByType) : null;
    setSelectedPath('');
    setSelectedNode('');
    setSelectedEdge(-1);
    setIssues([]);
    setRows([]);
    setRowSchemas({});
    setEdit({
      name: 'NewDialogue',
      databaseName: databases[0]?.name || '',
      nodes: seed ? [seed] : [],
      edges: [],
    });
    setStatus('New dialogue — bind a database, then save to write the .graph file.');
  }, [nodeTypes, descriptorByType, databases]);

  const saveGraph = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('dialogue.save', {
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
        const validation = await sendCommand('dialogue.validate', { path: savedPath });
        if (mountedRef.current) setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      }
      setStatus(`Saved ${savedPath}`);
      await loadGraphs();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save dialogue.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadGraphs]);

  const validateGraph = useCallback(async () => {
    if (!selectedPath) return;
    setError('');
    setBusy(true);
    try {
      const validation = await sendCommand('dialogue.validate', { path: selectedPath });
      if (!mountedRef.current) return;
      setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      setStatus(`Validated ${selectedPath} — ${validation?.issues?.length || 0} issue(s).`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to validate dialogue.'));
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

  const updateOnEnterField = useCallback((nodeId, field, value) => {
    setEdit((current) => ({
      ...current,
      nodes: current.nodes.map((node) => (node.id === nodeId
        ? {
          ...node,
          properties: {
            ...node.properties,
            onEnter: { ...readOnEnter(node.properties?.onEnter), [field]: value },
          },
        }
        : node)),
    }));
  }, []);

  const setRowField = useCallback(async (assetId, fieldName, rawValue) => {
    if (!edit?.databaseName) return;
    setError('');
    setBusy(true);
    try {
      const schema = await sendCommand('dialogue.row.set', {
        databaseName: edit.databaseName,
        assetId,
        fieldName,
        rawValue,
      });
      if (!mountedRef.current) return;
      if (schema?.assetId) {
        setRowSchemas((current) => ({ ...current, [schema.assetId]: schema }));
      }
      const refreshed = await sendCommand('dialogue.rows', { databaseName: edit.databaseName });
      if (mountedRef.current) setRows(Array.isArray(refreshed?.rows) ? refreshed.rows : []);
      setStatus(`Updated ${fieldName}.`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to update '${fieldName}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit?.databaseName]);

  const createSampleDatabase = useCallback(async () => {
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('dialogue.sampleDatabase', {});
      if (mountedRef.current) {
        setStatus(`Sample database '${result?.databaseName}' ready (${result?.rowCount || 0} rows).`);
      }
      await loadGraphs();
      if (mountedRef.current && result?.databaseName) {
        setEdit((current) => (current ? { ...current, databaseName: current.databaseName || result.databaseName } : current));
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to create the sample database.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [loadGraphs]);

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
    return String(node.type || '') === 'dialogue.line' ? FLOW_COLOR : DATA_COLOR;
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

  const startConnect = useCallback((node, port, direction, event) => {
    event.preventDefault();
    event.stopPropagation();
    // Alt+click a wired port severs its connection(s) immediately —
    // Unreal/Blueprint muscle memory, mirroring the scene-graph tool's pin
    // behavior. The removal is the same local edit the "Delete edge" button
    // and node deletion use (persisted on the next Save); an unwired port is
    // a no-op that does not even start a drag.
    if (event.button === 0 && event.altKey) {
      const portKey = `${node.id}.${port.id}`;
      const wired = (edit?.edges || []).some((edge) => (direction === 'output' ? edge.from : edge.to) === portKey);
      if (wired) {
        setEdit((current) => (current
          ? {
            ...current,
            edges: current.edges.filter((edge) => (direction === 'output' ? edge.from : edge.to) !== portKey),
          }
          : current));
        setSelectedEdge(-1);
        setStatus(`Disconnected ${port.name || port.id}.`);
      }
      return;
    }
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
  }, [svgScreenPoint, edit]);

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

  // Commits the pending gesture. Three outcomes:
  //   • drop on a compatible port → create (or, for a grabbed edge via
  //     rewireKey, RE-ANCHOR) the edge through the existing cardinality
  //     cascade — data inputs replace their current source, flow ports fan out;
  //   • an edge grabbed at an endpoint and dropped into empty space SEVERS it
  //     (same local removal the "Delete edge" button performs) — but only once
  //     the drag has travelled past WIRE_SEVER_SLOP_PX, so a stationary
  //     press-release on an endpoint is a no-op, never an accidental cut;
  //   • a fresh startConnect drop in empty space cancels silently (unchanged).
  const finishConnect = useCallback((dropPoint) => {
    setConnect((current) => {
      if (!current) return null;
      if (current.overPort) {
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
          // A grabbed edge is MOVED, not duplicated: the original edge leaves
          // the array in the same commit that re-anchors the pending wire.
          // Dropping back onto the edge's own port pair nets a no-op.
          const baseEdges = current.rewireKey
            ? editCurrent.edges.filter((edge) => `${edge.from}->${edge.to}` !== current.rewireKey)
            : editCurrent.edges;
          const filtered = isFlowPort(toPort)
            ? baseEdges
            : baseEdges.filter((edge) => edge.to !== toKey);
          return {
            ...editCurrent,
            edges: [...filtered.filter((edge) => !(edge.from === fromKey && edge.to === toKey)), { from: fromKey, to: toKey }],
          };
        });
        return null;
      }
      if (current.rewireKey) {
        const travelled = Boolean(dropPoint)
          && Math.hypot(dropPoint.x - current.grabX, dropPoint.y - current.grabY) > WIRE_SEVER_SLOP_PX;
        if (travelled) {
          const severedKey = current.rewireKey;
          setEdit((editCurrent) => (editCurrent
            ? {
              ...editCurrent,
              edges: editCurrent.edges.filter((edge) => `${edge.from}->${edge.to}` !== severedKey),
            }
            : editCurrent));
          setSelectedEdge(-1);
          setStatus('Connection severed.');
        }
      }
      return null;
    });
  }, []);

  // Pointerup ends every gesture: commit a pending link (when hovering a
  // compatible port) or sever a dragged-off edge (empty space, after the
  // travel gate), and always release pan / node-drag. Each gesture
  // captures the pointer on pointerdown, so this fires even when the
  // mouse is released over another window — a node never keeps
  // following the cursor after release.
  const onPointerUp = useCallback((event) => {
    finishConnect({ x: event.clientX, y: event.clientY });
    setPan(null);
    setDragNode(null);
  }, [finishConnect]);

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
    const groups = new Map();
    nodeTypes.forEach((descriptor) => {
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
    const edgeKey = `${edge.from}->${edge.to}`;
    // While this edge is grabbed at an endpoint its visible geometry hides
    // and the pending wire takes over; the path stays mounted so it keeps
    // holding pointer capture for the drag (same trick as SceneGraphTool).
    const rewiring = connect?.rewireKey === edgeKey;
    const midX = (from.x + to.x) / 2;
    return (
      <path
        key={edgeKey}
        d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
        fill="none"
        strokeWidth={isSelected ? 3 : 2}
        strokeDasharray={colors.dash}
        style={{
          cursor: 'pointer',
          stroke: isSelected ? 'var(--t2d-text-primary)' : colors.stroke,
          opacity: rewiring ? 0 : undefined,
        }}
        onPointerDown={(event) => {
          if (event.button !== 0 || connect) return; // a drag is already live
          event.preventDefault();
          event.stopPropagation();
          // Alt+click anywhere on the edge severs that connection (same local
          // removal the "Delete edge" button performs; persisted on Save).
          if (event.altKey) {
            setEdit((current) => (current
              ? { ...current, edges: current.edges.filter((candidate) => `${candidate.from}->${candidate.to}` !== edgeKey) }
              : current));
            setSelectedEdge(-1);
            setStatus('Connection severed.');
            return;
          }
          const point = svgWorldPoint(event);
          const grab = EDGE_ENDPOINT_GRAB / view.zoom;
          const fromDist = point ? Math.hypot(point.x - from.x, point.y - from.y) : Infinity;
          const toDist = point ? Math.hypot(point.x - to.x, point.y - to.y) : Infinity;
          if (point && (fromDist <= grab || toDist <= grab)) {
            // Pick the edge up: the grabbed endpoint becomes the moving end of
            // a pending wire; the OPPOSITE end is the fixed anchor, expressed
            // in the existing connect vocabulary (an output anchor drags
            // forward toward inputs, an input anchor drags backward toward
            // outputs) so the magnet hit-test and the commit cascade are
            // reused untouched. Either way the edge keeps its identity via
            // rewireKey until the drop resolves in finishConnect.
            const grabbedInput = toDist <= fromDist;
            const anchorNode = grabbedInput ? fromNode : toNode;
            const anchorDirection = grabbedInput ? 'output' : 'input';
            const anchorPortId = grabbedInput ? edge.from.split('.')[1] : edge.to.split('.')[1];
            const anchorPort = (grabbedInput ? anchorNode.outputs : anchorNode.inputs)
              .find((port) => port.id === anchorPortId);
            if (!anchorPort) return;
            setSelectedEdge(-1);
            setSelectedNode('');
            event.currentTarget.setPointerCapture(event.pointerId);
            setConnect({
              fromNode: anchorNode.id,
              fromPort: anchorPort.id,
              fromDirection: anchorDirection,
              fromType: anchorPort.type,
              cursorScreen: svgScreenPoint(event),
              overPort: null,
              rewireKey: edgeKey,
              // Screen-space grab origin: a stationary press-release must not
              // sever the wire — the empty-space drop only counts once the
              // drag has travelled (WIRE_SEVER_SLOP_PX gate in finishConnect).
              grabX: event.clientX,
              grabY: event.clientY,
            });
            return;
          }
          // Middle-of-the-wire press: the existing click-select gesture.
          setSelectedEdge(index);
          setSelectedNode('');
        }}
      />
    );
  };

  return (
    <section className="panel graph-editor dialogue-editor">
      <div className="graph-editor-layout" style={{ display: 'flex', gap: 12, height: '100%' }}>
        <aside style={{ width: 220, flexShrink: 0, overflowY: 'auto' }}>
          <span className="micro-label cyan">DIALOGUES</span>
          <div className="tool-buttons">
            <button type="button" onClick={newGraph} disabled={busy}>New dialogue</button>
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
            {graphs.length === 0 && <li className="muted">No dialogue graphs yet.</li>}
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
                <label>
                  Database{' '}
                  <select
                    value={edit.databaseName || ''}
                    onChange={(event) => setEdit({
                      ...edit,
                      databaseName: event.target.value,
                      nodes: edit.nodes.map((node) => ({
                        ...node,
                        properties: { ...node.properties, dataId: '' },
                      })),
                    })}
                  >
                    <option value="">(none)</option>
                    {databases.map((database) => (
                      <option key={database.name} value={database.name}>
                        {database.name} ({database.rowCount})
                      </option>
                    ))}
                  </select>
                </label>
                <button type="button" onClick={createSampleDatabase} disabled={busy}>
                  Sample database
                </button>
                <button type="button" onClick={saveGraph} disabled={busy}>
                  {selectedPath ? 'Save' : 'Save as new'}
                </button>
                <button type="button" onClick={validateGraph} disabled={busy || !selectedPath}>
                  Validate
                </button>
                <span className="muted">Drag background to pan, wheel to zoom. Alt+click a port or wire to disconnect; drag a wire end to re-route or pull it off.</span>
              </div>

              <GraphMinimap
                positions={minimapPositions}
                colorFor={minimapDotColor}
                canvasSize={canvasSize}
                view={view}
                onCenterOn={centerViewOn}
                label="Dialogue editor minimap"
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
                  const inlineProperties = (descriptor?.properties || [])
                    .filter((property) => property.id !== 'onEnter');
                  const rowSchema = node.properties?.dataId ? rowSchemas[node.properties.dataId] : null;
                  const rowFieldCount = rowSchema?.fields?.length || 0;
                  const editorRows = inlineProperties.length + (rowFieldCount > 0 ? rowFieldCount + 1 : 0);
                  const height = nodeHeight(node, editorRows);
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
                      {editorRows > 0 && (
                        // Inline editor: properties plus the referenced row's
                        // schema fields. Row edits commit through
                        // dialogue.row.set on blur/Enter, never per keystroke.
                        <foreignObject
                          x={node.x + 6}
                          y={node.y + HEADER_HEIGHT + portRows * PORT_ROW_HEIGHT + 2}
                          width={NODE_WIDTH - 12}
                          height={editorRows * PROPERTY_ROW_HEIGHT + 4}
                          onPointerDown={(event) => {
                            // Don't pan/deselect behind the editor; editing
                            // a property also selects the node.
                            event.stopPropagation();
                            setSelectedNode(node.id);
                            setSelectedEdge(-1);
                          }}
                        >
                          <div style={{ display: 'flex', flexDirection: 'column', gap: 2 }}>
                            {inlineProperties.map((property) => (
                              <label
                                key={property.id}
                                style={{ display: 'block', fontSize: 9, color: 'var(--t2d-text-muted)', lineHeight: '11px' }}
                              >
                                {property.name || property.id}
                                {property.id === 'dataId' ? (
                                  <select
                                    style={propInputStyle}
                                    value={node.properties.dataId || ''}
                                    onChange={(event) => updateNodeProperty(node.id, 'dataId', event.target.value)}
                                  >
                                    <option value="">(no row)</option>
                                    {rows.map((row) => (
                                      <option key={row.assetId} value={row.assetId}>
                                        {row.displayName || row.assetId}
                                      </option>
                                    ))}
                                  </select>
                                ) : property.type === 'bool' ? (
                                  <input
                                    type="checkbox"
                                    checked={Boolean(node.properties[property.id])}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.checked)}
                                  />
                                ) : property.type === 'number' ? (
                                  <input
                                    type="number"
                                    style={propInputStyle}
                                    value={finiteNumber(node.properties[property.id], finiteNumber(property.default, 0))}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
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
                            {rowFieldCount > 0 && (
                              <>
                                <div style={{ fontSize: 9, color: 'var(--neon-cyan)', lineHeight: '11px' }}>
                                  {rowSchema.displayName || 'Row fields'}
                                </div>
                                {rowSchema.fields.map((field) => (
                                  <label
                                    key={field.name}
                                    style={{ display: 'block', fontSize: 9, color: 'var(--t2d-text-muted)', lineHeight: '11px' }}
                                  >
                                    {field.displayName || field.name}
                                    <input
                                      key={`${field.name}:${field.value}`}
                                      style={propInputStyle}
                                      defaultValue={field.value}
                                      onBlur={(event) => {
                                        if (event.target.value !== field.value) {
                                          setRowField(rowSchema.assetId, field.name, event.target.value);
                                        }
                                      }}
                                      onKeyDown={(event) => {
                                        if (event.key === 'Enter') event.currentTarget.blur();
                                      }}
                                    />
                                  </label>
                                ))}
                              </>
                            )}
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
                <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                  <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                    <span className="muted">{selected.id} ({selected.type})</span>
                    <button type="button" onClick={deleteSelected}>Delete node</button>
                  </div>
                  <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                    <span className="muted">On enter</span>
                    <label>
                      Target GO{' '}
                      <input
                        style={{ width: 220 }}
                        value={readOnEnter(selected.properties?.onEnter).targetGameObjectId}
                        onChange={(event) => updateOnEnterField(selected.id, 'targetGameObjectId', event.target.value)}
                      />
                    </label>
                    <label>
                      Component{' '}
                      <input
                        value={readOnEnter(selected.properties?.onEnter).targetComponentTypeName}
                        onChange={(event) => updateOnEnterField(selected.id, 'targetComponentTypeName', event.target.value)}
                      />
                    </label>
                    <label>
                      Method{' '}
                      <input
                        value={readOnEnter(selected.properties?.onEnter).methodName}
                        onChange={(event) => updateOnEnterField(selected.id, 'methodName', event.target.value)}
                      />
                    </label>
                  </div>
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

  const outputs = (descriptor?.outputs || []).map((port) => ({
    id: port.id, name: port.name, type: port.type, required: false,
  }));

  return {
    id,
    type: typeId,
    x: Math.round(x * 10) / 10,
    y: Math.round(y * 10) / 10,
    properties,
    inputs: (descriptor?.inputs || []).map((port) => ({
      id: port.id, name: port.name, type: port.type, required: Boolean(port.required),
    })),
    outputs,
  };
}

function readOnEnter(raw) {
  const empty = { targetGameObjectId: '', targetComponentTypeName: '', methodName: '' };
  if (!raw) return empty;
  if (typeof raw === 'string') {
    try {
      return { ...empty, ...JSON.parse(raw) };
    } catch {
      return empty;
    }
  }
  if (typeof raw === 'object') return { ...empty, ...raw };
  return empty;
}

function nextNodeId(nodes, typeId) {
  const base = (typeId.split('.').pop() || 'node').replace(/[^a-zA-Z0-9]/g, '') || 'node';
  const ids = new Set(nodes.map((node) => node.id));
  let index = 1;
  while (ids.has(`${base}${index}`)) index += 1;
  return `${base}${index}`;
}
