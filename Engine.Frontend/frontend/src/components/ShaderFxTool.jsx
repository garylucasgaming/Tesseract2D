import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import GraphMinimap from './GraphMinimap.jsx';
import { ShaderParameterControl } from './ShaderParameterEditor.jsx';

// JuiceFX tool — a clone of GraphEditorTool (the generic graph editor is
// slated for removal, so there is deliberately no shared canvas component).
// Differences: palette filtered to `shader.*` node types, `.shaderfx`
// commands (`juicefx.*`), a right panel with the compiled preview (checker or
// an optional input texture), parameter values, the generated HLSL viewer,
// and node-mapped diagnostics. No undo in v1, consistent with the graph tools.
// The PARAMETERS panel reuses the shared typed control (ShaderParameterEditor)
// for param-node defaults so graph authoring and the Inspector stay on one
// value contract: hex strings for colors, arrays for vectors.
const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['juicefx.save']);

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
const PROPERTY_ROW_HEIGHT = 34;
const PROPERTY_EDITOR_PAD = 10;
const ZOOM_MIN = 0.4;
const ZOOM_MAX = 2.5;
const PREVIEW_DEBOUNCE_MS = 600;

const FLOW_COLOR = 'var(--neon-cyan)';
const DATA_COLOR = 'var(--neon-amber)';
const ERROR_COLOR = 'var(--danger-text)';
const WARNING_COLOR = 'var(--neon-amber)';
const CODE_COLOR = 'var(--t2d-text-muted)';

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

const propSwatchStyle = {
  width: 22,
  height: 18,
  padding: 0,
  border: '1px solid var(--border-subtle)',
  borderRadius: 3,
  background: 'none',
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

function isVectorPropertyType(type) {
  return type === 'vector2' || type === 'vector3' || type === 'vector4';
}

function vectorPropertySize(type) {
  return type === 'vector2' ? 2 : type === 'vector3' ? 3 : type === 'vector4' ? 4 : 0;
}

// Color properties are authored as '#rrggbb' hex strings; the swatch input
// needs exactly that shape, so anything else falls back to the default.
function colorHex(value, fallback) {
  const text = String(value ?? '').trim();
  return /^#[0-9a-fA-F]{6}$/.test(text) ? text : (fallback || '#ffffff');
}

// Lighting param nodes store their float3 default as [x, y, z] float arrays;
// the color swatch needs '#rrggbb', so the LIGHTING panel converts both ways.
function vector3Of(value) {
  const base = Array.isArray(value) ? value : [];
  return [finiteNumber(base[0], 0), finiteNumber(base[1], 0), finiteNumber(base[2], 0)];
}

function arrayToHex(array) {
  const byte = (component) => Math.max(0, Math.min(255, Math.round(finiteNumber(component, 0) * 255)));
  return `#${vector3Of(array).map((component) => byte(component).toString(16).padStart(2, '0')).join('')}`;
}

function hexToArray(hex) {
  const text = String(hex ?? '').trim().replace('#', '');
  if (!/^[0-9a-fA-F]{6}$/.test(text)) return [1, 1, 1];
  return [0, 2, 4].map((offset) => parseInt(text.slice(offset, offset + 2), 16) / 255);
}

// shader.param.<suffix> node type → the shared ShaderParameterControl kind
// string (the @juicefx annotation strings). Null for non-param nodes.
function paramNodeKind(nodeType) {
  const suffix = String(nodeType || '').replace('shader.param.', '');
  return ({
    float: 'float',
    int: 'int',
    bool: 'bool',
    vector2: 'float2',
    vector3: 'float3',
    vector4: 'float4',
    color: 'color',
    texture2d: 'texture2d',
  })[suffix] || null;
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

export default function ShaderFxTool() {
  const [graphs, setGraphs] = useState([]);
  const [nodeTypes, setNodeTypes] = useState([]);
  const [textureKeys, setTextureKeys] = useState([]);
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

  // Right-panel preview state: compiled frame, generated HLSL, the optional
  // SpriteTexture input, and per-texture-parameter asset-key overrides.
  const [preview, setPreview] = useState(null);
  const [previewBusy, setPreviewBusy] = useState(false);
  const [generatedSource, setGeneratedSource] = useState('');
  const [previewInputTextureKey, setPreviewInputTextureKey] = useState('');
  const [paramTextures, setParamTextures] = useState({});
  const previewTimerRef = useRef(null);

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
      const [list, types, textures] = await Promise.all([
        sendCommand('juicefx.list'),
        sendCommand('graph.nodeTypes'),
        sendCommand('assets.keys', { assetType: 'texture' }).catch(() => null),
      ]);
      if (!mountedRef.current) return;
      setGraphs(Array.isArray(list?.graphs) ? list.graphs : []);
      // The shared node-type catalog serves every graph tool; the JuiceFX
      // palette only shows the shader.* descriptors (lighting/normal-map
      // nodes land with P4 and join the palette automatically).
      setNodeTypes(Array.isArray(types?.nodeTypes)
        ? types.nodeTypes.filter((descriptor) => typeof descriptor?.id === 'string' && descriptor.id.startsWith('shader.'))
        : []);
      setTextureKeys(Array.isArray(textures?.keys) ? textures.keys : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list shader graphs.'));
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
      const opened = await sendCommand('juicefx.open', { path });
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

  // "New Shader Graph" seeds a project file from a repository template via
  // the shared files.createScript command (kind ShaderGraph / the two lit
  // kinds), then opens it — the same path the Assets browser uses for new
  // assets. The lit kinds carry the P4 lighting/normal-map nodes.
  const newShaderGraph = useCallback(async (kind) => {
    const templateKind = kind || 'ShaderGraph';
    const name = window.prompt('Shader graph name', 'NewShader');
    if (!name || !name.trim()) return;
    setError('');
    setBusy(true);
    try {
      const created = await sendCommand('files.createScript', {
        relativePath: 'Content/Assets/Shaders',
        kind: templateKind,
        className: name.trim(),
      });
      if (!mountedRef.current) return;
      await loadGraphs();
      if (created?.path) await openGraph(created.path);
      else setStatus('Created shader graph — open it from the list.');
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to create the shader graph.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [loadGraphs, openGraph]);

  const saveGraph = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('juicefx.save', {
        relativePath: selectedPath || null,
        name: edit.name,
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
      const diagnostics = Array.isArray(result?.diagnostics) ? result.diagnostics : [];
      if (result?.success === false) {
        // Save gate: the graph never touched disk; surface the diagnostics
        // (node-mapped) and keep the previous generated effect alive.
        setIssues(diagnostics);
        setStatus('Save blocked — fix the diagnostics and try again.');
      } else {
        const savedPath = result?.relativePath || selectedPath;
        setSelectedPath(savedPath || '');
        setIssues(diagnostics.filter((issue) => issue?.severity === 'warning'));
        setStatus(`Saved ${savedPath} → ${result?.generatedEffectPath || 'no generated effect'}`);
        await loadGraphs();
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save shader graph.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadGraphs]);

  const validateGraph = useCallback(async () => {
    if (!selectedPath) return;
    setError('');
    setBusy(true);
    try {
      const validation = await sendCommand('juicefx.validate', { path: selectedPath });
      if (!mountedRef.current) return;
      const validationIssues = Array.isArray(validation?.issues) ? validation.issues : [];
      setIssues(validationIssues);
      setStatus(`Validated ${selectedPath} — ${validationIssues.length} issue(s).`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to validate shader graph.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [selectedPath]);

  // Deleting removes the .shaderfx (recycle bin) and its orphaned generated
  // Effects/JuiceFX/<name>.fx in one command; warnings surface in status.
  const deleteGraph = useCallback(async () => {
    if (!selectedPath) return;
    if (!window.confirm(`Delete '${selectedPath}' and its generated effect?`)) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('juicefx.delete', { path: selectedPath });
      if (!mountedRef.current) return;
      setSelectedPath('');
      setEdit(null);
      setSelectedNode('');
      setSelectedEdge(-1);
      setIssues([]);
      setPreview(null);
      setGeneratedSource('');
      setStatus(
        `Deleted ${result?.relativePath || selectedPath}`
        + (result?.removedGeneratedEffect ? ' (generated effect removed)' : '')
        + (result?.warning ? ` — ${result.warning}` : ''));
      await loadGraphs();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to delete shader graph.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [selectedPath, loadGraphs]);

  // --- preview ----------------------------------------------------------------

  const requestPreview = useCallback(async () => {
    if (!edit) return;
    setPreviewBusy(true);
    try {
      // The inline document is sent so the preview tracks unsaved edits; the
      // backend validates, emits, and temp-compiles it in memory and renders
      // the compiled bytes — preview never writes project files.
      const result = await sendCommand('juicefx.preview', {
        relativePath: selectedPath || null,
        name: edit.name,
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
        inputTextureKey: previewInputTextureKey || undefined,
        textures: paramTextures,
      });
      if (!mountedRef.current) return;
      setPreview({
        width: result?.width || 0,
        height: result?.height || 0,
        dataUrl: result?.dataUrl || '',
        issue: result?.issue || null,
      });
      if (typeof result?.source === 'string') setGeneratedSource(result.source);
      setIssues(Array.isArray(result?.diagnostics) ? result.diagnostics : []);
      setStatus(result?.issue
        ? `Preview issue: ${result.issue}`
        : `Previewed ${result?.effectKey || edit.name}`);
      setError('');
    } catch (failure) {
      if (!mountedRef.current) return;
      setPreview(null);
      setError(failureMessage(failure, 'Preview failed.'));
    } finally {
      if (mountedRef.current) setPreviewBusy(false);
    }
  }, [edit, selectedPath, previewInputTextureKey, paramTextures]);

  // Debounced re-preview on graph edits: property edits and node moves keep
  // resetting the timer, so the backend only compiles once the editing
  // settles (and never per keystroke).
  useEffect(() => {
    if (!edit) return undefined;
    if (previewTimerRef.current) clearTimeout(previewTimerRef.current);
    previewTimerRef.current = setTimeout(() => { requestPreview(); }, PREVIEW_DEBOUNCE_MS);
    return () => clearTimeout(previewTimerRef.current);
  }, [edit, previewInputTextureKey, paramTextures, requestPreview]);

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
    if (type.startsWith('shader.param.')) return CODE_COLOR;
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

  const startConnect = useCallback((node, port, direction, event) => {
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
  }, [svgScreenPoint]);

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
  const onPointerUp = useCallback(() => {
    finishConnect();
    setPan(null);
    setDragNode(null);
  }, [finishConnect]);

  // --- render ----------------------------------------------------------------

  // Nodes an error diagnostic points at (compile errors are mapped back
  // through the emitter's line map) get a red stroke on the canvas.
  const errorNodeIds = useMemo(
    () => new Set(issues
      .filter((issue) => issue?.severity === 'error' && issue?.nodeId)
      .map((issue) => issue.nodeId)),
    [issues]);

  // The parameter panel edits the graph's param-node values directly — the
  // full typed ShaderComponent editor is a later phase; here the values are
  // the param nodes' own properties, baked into the preview compile.
  const paramNodes = useMemo(
    () => (edit?.nodes || []).filter((node) => node.type?.startsWith('shader.param.')),
    [edit]);

  // The LIGHTING panel edits the graph's lighting nodes directly (the same
  // values the debounced preview bakes into the uniforms): the param nodes'
  // `default` properties for direction/color and the ambient const's baked
  // hex. Nodes absent from the graph render as hints instead of controls.
  const lightingNodes = useMemo(() => {
    const nodes = edit?.nodes || [];
    return {
      direction: nodes.find((node) => node.type === 'shader.lightDirection'),
      color: nodes.find((node) => node.type === 'shader.lightColor'),
      ambient: nodes.find((node) => node.type === 'shader.lightAmbient'),
    };
  }, [edit]);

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

  // Node currently selected on the canvas, derived from the edit document by
  // id — a ReferenceError here ("selected is not defined") crashed the whole
  // tool window as soon as a graph was open.
  const selectedNodeObject = edit
    ? edit.nodes.find((node) => node.id === selectedNode) || null
    : null;

  const renderEdge = (edge, index) => {
    const fromNode = nodesForEdge.get(edge.from.split('.')[0]);
    const toNode = nodesForEdge.get(edge.to.split('.')[0]);
    if (!fromNode || !toNode) return null;
    const from = portPosition(fromNode, edge.from.split('.')[1], 'output');
    const to = portPosition(toNode, edge.to.split('.')[1], 'input');
    const colors = edgeColors({ ...edge, _nodes: { [edge.from.split('.')[0]]: fromNode } });
    const isSelected = selectedEdge === index;
    const midX = (from.x + to.x) / 2;
    return (
      <path
        key={`${edge.from}->${edge.to}`}
        d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
        fill="none"
        strokeWidth={isSelected ? 3 : 2}
        strokeDasharray={colors.dash}
        style={{ cursor: 'pointer', stroke: isSelected ? 'var(--t2d-text-primary)' : colors.stroke }}
        onPointerDown={(event) => {
          event.preventDefault();
          event.stopPropagation();
          setSelectedEdge(index);
          setSelectedNode('');
        }}
      />
    );
  };

  return (
    <section className="panel graph-editor juicefx-tool">
      <div className="graph-editor-layout" style={{ display: 'flex', gap: 12, height: '100%' }}>
        <aside style={{ width: 220, flexShrink: 0, overflowY: 'auto' }}>
          <span className="micro-label cyan">SHADER GRAPHS</span>
          <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
            <button type="button" onClick={() => newShaderGraph('ShaderGraph')} disabled={busy}>New Shader Graph</button>
            <button type="button" onClick={() => newShaderGraph('ShaderGraphLitDirectional')} disabled={busy}>New Lit (Directional)</button>
            <button type="button" onClick={() => newShaderGraph('ShaderGraphLitLightMap')} disabled={busy}>New Lit (Light Map)</button>
          </div>
          <ul className="graph-list">
            {graphs.map((graph) => (
              <li key={graph.relativePath}>
                <button
                  type="button"
                  onClick={() => openGraph(graph.relativePath)}
                  disabled={busy}
                  className={graph.relativePath === selectedPath ? 'is-selected' : undefined}
                  title={graph.effectKey ? `${graph.effectKey} — effect ${graph.generatedEffectExists ? 'generated' : 'not generated'}` : undefined}
                >
                  {graph.relativePath}
                  {graph.issue ? ` ⚠ ${graph.issue}` : ''}
                </button>
              </li>
            ))}
            {graphs.length === 0 && <li className="muted">No .shaderfx files yet.</li>}
          </ul>
          <div className="tool-buttons">
            <button type="button" onClick={deleteGraph} disabled={busy || !selectedPath}>Delete selected</button>
          </div>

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
          {nodeTypes.length === 0 && <p className="muted">No shader node types registered.</p>}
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
                <span className="muted">Drag background to pan, wheel to zoom. No undo in v1.</span>
              </div>

              <GraphMinimap
                positions={minimapPositions}
                colorFor={minimapDotColor}
                canvasSize={canvasSize}
                view={view}
                onCenterOn={centerViewOn}
                label="Shader graph minimap"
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
                  const hasError = errorNodeIds.has(node.id);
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
                          stroke: hasError
                            ? ERROR_COLOR
                            : isSelected ? 'var(--neon-amber)' : 'var(--border-subtle)',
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
                      {node.outputs.map((port, index) => (
                        <text
                          key={`out-label-${port.id}`}
                          x={node.x + NODE_WIDTH - 10}
                          y={node.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                          textAnchor="end"
                          fontSize={10}
                          style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                        >
                          {port.name || port.id}
                        </text>
                      ))}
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
                                  <input
                                    type="number"
                                    style={propInputStyle}
                                    value={finiteNumber(node.properties[property.id], finiteNumber(property.default, 0))}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                  />
                                ) : property.type === 'color' ? (
                                  // Color widget: native swatch + exact hex,
                                  // both writing the '#rrggbb' token the
                                  // emitter parses into a float4.
                                  <span style={{ display: 'flex', gap: 3, alignItems: 'center' }}>
                                    <input
                                      type="color"
                                      style={propSwatchStyle}
                                      value={colorHex(node.properties[property.id], property.default)}
                                      onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                    />
                                    <input
                                      style={{ ...propInputStyle, flex: 1 }}
                                      value={node.properties[property.id] ?? property.default ?? '#ffffff'}
                                      onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                    />
                                  </span>
                                ) : property.type === 'texture' ? (
                                  // Texture widget: asset key with the
                                  // discovered texture keys as datalist hints.
                                  <input
                                    style={propInputStyle}
                                    list="juicefx-texture-keys"
                                    value={node.properties[property.id] ?? property.default ?? ''}
                                    onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                                  />
                                ) : isVectorPropertyType(property.type) ? (
                                  <span style={{ display: 'flex', gap: 2 }}>
                                    {(() => {
                                      const size = vectorPropertySize(property.type);
                                      const stored = node.properties[property.id];
                                      const base = Array.isArray(stored) ? stored
                                        : Array.isArray(property.default) ? property.default : [];
                                      return Array.from({ length: size }, (_, axis) => (
                                        <input
                                          key={axis}
                                          type="number"
                                          style={{ ...propInputStyle, width: `${100 / size}%` }}
                                          value={finiteNumber(base[axis], 0)}
                                          onChange={(event) => {
                                            const next = Array.from({ length: size }, (_, index) => (
                                              index === axis
                                                ? finiteNumber(event.target.value, 0)
                                                : finiteNumber(base[index], 0)));
                                            updateNodeProperty(node.id, property.id, next);
                                          }}
                                        />
                                      ));
                                    })()}
                                  </span>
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

              {selectedNodeObject ? (
                <div className="tool-buttons" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                  <span className="muted">{selectedNodeObject.id} ({selectedNodeObject.type})</span>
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
            <p className="muted">Open a shader graph from the list, or create a new one from the Unlit template.</p>
          )}

          {status && <p className="muted">{status}</p>}
          {error && <p style={{ color: ERROR_COLOR }}>{error}</p>}
        </div>

        <aside style={{ width: 280, flexShrink: 0, overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: 8 }}>
          <span className="micro-label cyan">PREVIEW</span>
          <label>
            <span className="muted" style={{ fontSize: 11 }}>Input texture</span>
            <select
              style={propInputStyle}
              value={previewInputTextureKey}
              onChange={(event) => setPreviewInputTextureKey(event.target.value)}
            >
              <option value="">Checker (built-in)</option>
              {textureKeys.map((key) => (
                <option key={key} value={key}>{key}</option>
              ))}
            </select>
          </label>
          <div className="sprite-editor-canvas-pane">
            {preview?.dataUrl ? (
              <img
                className="sprite-editor-canvas"
                src={preview.dataUrl}
                alt={`Preview of ${selectedPath || edit?.name || 'shader'}`}
                width={preview.width}
                height={preview.height}
                style={{ maxWidth: '100%' }}
              />
            ) : (
              <p className="hierarchy-empty">
                {previewBusy
                  ? 'Compiling…'
                  : preview?.issue
                    ? `Preview unavailable (${preview.issue}).`
                    : 'Preview compiles as you edit.'}
              </p>
            )}
          </div>

          <span className="micro-label cyan">LIGHTING (PREVIEW)</span>
          {/* Preview-time lighting controls: they edit the lighting nodes'
              properties in the open graph, so the debounced preview picks the
              values up as uniform defaults. The engine binds nothing until B5;
              these ride the same preview-only path as the texture overrides. */}
          <label>
            <span className="muted" style={{ fontSize: 11 }}>Light direction (X, Y, Z)</span>
            {lightingNodes.direction ? (
              <span style={{ display: 'flex', gap: 2 }}>
                {[0, 1, 2].map((axis) => (
                  <input
                    key={axis}
                    type="number"
                    step="0.1"
                    style={{ ...propInputStyle, width: '33%' }}
                    value={vector3Of(lightingNodes.direction.properties?.default)[axis]}
                    onChange={(event) => {
                      const next = vector3Of(lightingNodes.direction.properties?.default);
                      next[axis] = finiteNumber(event.target.value, 0);
                      updateNodeProperty(lightingNodes.direction.id, 'default', next);
                    }}
                  />
                ))}
              </span>
            ) : (
              <span className="muted" style={{ fontSize: 10 }}>Add a Light Direction (Param) node.</span>
            )}
          </label>
          <label>
            <span className="muted" style={{ fontSize: 11 }}>Light color</span>
            {lightingNodes.color ? (
              <input
                type="color"
                style={propSwatchStyle}
                value={arrayToHex(lightingNodes.color.properties?.default)}
                onChange={(event) => updateNodeProperty(lightingNodes.color.id, 'default', hexToArray(event.target.value))}
              />
            ) : (
              <span className="muted" style={{ fontSize: 10 }}>Add a Light Color (Param) node.</span>
            )}
          </label>
          <label>
            <span className="muted" style={{ fontSize: 11 }}>Ambient</span>
            {lightingNodes.ambient ? (
              <span style={{ display: 'flex', gap: 3, alignItems: 'center' }}>
                <input
                  type="color"
                  style={propSwatchStyle}
                  value={colorHex(lightingNodes.ambient.properties?.value, '#333333')}
                  onChange={(event) => updateNodeProperty(lightingNodes.ambient.id, 'value', event.target.value)}
                />
                <input
                  style={{ ...propInputStyle, flex: 1 }}
                  value={lightingNodes.ambient.properties?.value ?? '#333333'}
                  onChange={(event) => updateNodeProperty(lightingNodes.ambient.id, 'value', event.target.value)}
                />
              </span>
            ) : (
              <span className="muted" style={{ fontSize: 10 }}>Add an Ambient node.</span>
            )}
          </label>
          <label>
            <span className="muted" style={{ fontSize: 11 }}>Debug light map</span>
            {/* Preview-only EngineLightMap binding: the tool overrides the
                built-in uniform by name, exactly like a texture param. The
                engine binds nothing until B5 (unset keeps the white fallback). */}
            <select
              style={propInputStyle}
              value={paramTextures.EngineLightMap ?? ''}
              onChange={(event) => setParamTextures((current) => {
                const next = { ...current };
                if (event.target.value) next.EngineLightMap = event.target.value;
                else delete next.EngineLightMap;
                return next;
              })}
            >
              <option value="">None (white fallback)</option>
              {textureKeys.map((key) => (
                <option key={key} value={key}>{key}</option>
              ))}
            </select>
          </label>

          <span className="micro-label cyan">PARAMETERS</span>
          {edit && paramNodes.length > 0 ? (
            paramNodes.map((node) => {
              const descriptor = descriptorByType.get(node.type);
              const kind = node.type.replace('shader.param.', '');
              const sharedKind = paramNodeKind(node.type);
              return (
                <div key={node.id} style={{ border: '1px solid var(--border-subtle)', borderRadius: 4, padding: 4 }}>
                  <div className="muted" style={{ fontSize: 10 }}>{descriptor?.displayName || kind}</div>
                  {(descriptor?.properties || []).map((property) => (
                    <label key={property.id} style={{ display: 'block', fontSize: 9, color: 'var(--t2d-text-muted)' }}>
                      {property.name || property.id}
                      {property.id === 'default' && sharedKind ? (
                        // Param-node defaults ride the shared typed control so
                        // the graph editor and the Inspector edit one value
                        // contract (hex strings for colors, arrays for vectors).
                        <ShaderParameterControl
                          kind={sharedKind}
                          value={node.properties[property.id] ?? property.default}
                          disabled={false}
                          onChange={(next) => updateNodeProperty(node.id, property.id, next)}
                        />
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
                      ) : property.type === 'color' ? (
                        <span style={{ display: 'flex', gap: 3, alignItems: 'center' }}>
                          <input
                            type="color"
                            style={propSwatchStyle}
                            value={colorHex(node.properties[property.id], property.default)}
                            onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                          />
                          <input
                            style={{ ...propInputStyle, flex: 1 }}
                            value={node.properties[property.id] ?? property.default ?? '#ffffff'}
                            onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                          />
                        </span>
                      ) : isVectorPropertyType(property.type) ? (
                        <span style={{ display: 'flex', gap: 2 }}>
                          {(() => {
                            const size = vectorPropertySize(property.type);
                            const stored = node.properties[property.id];
                            const base = Array.isArray(stored) ? stored
                              : Array.isArray(property.default) ? property.default : [];
                            return Array.from({ length: size }, (_, axis) => (
                              <input
                                key={axis}
                                type="number"
                                style={{ ...propInputStyle, width: `${100 / size}%` }}
                                value={finiteNumber(base[axis], 0)}
                                onChange={(event) => {
                                  const next = Array.from({ length: size }, (_, index) => (
                                    index === axis
                                      ? finiteNumber(event.target.value, 0)
                                      : finiteNumber(base[index], 0)));
                                  updateNodeProperty(node.id, property.id, next);
                                }}
                              />
                            ));
                          })()}
                        </span>
                      ) : (
                        <input
                          style={propInputStyle}
                          value={node.properties[property.id] ?? property.default ?? ''}
                          onChange={(event) => updateNodeProperty(node.id, property.id, event.target.value)}
                        />
                      )}
                    </label>
                  ))}
                  {kind === 'texture2d' && (
                    <label style={{ display: 'block', fontSize: 9, color: 'var(--t2d-text-muted)' }}>
                      Preview texture
                      <input
                        style={propInputStyle}
                        list="juicefx-texture-keys"
                        placeholder="asset key (optional)"
                        value={paramTextures[node.properties?.name] ?? ''}
                        onChange={(event) => setParamTextures((current) => {
                          const name = node.properties?.name;
                          if (!name) return current;
                          const next = { ...current };
                          if (event.target.value) next[name] = event.target.value;
                          else delete next[name];
                          return next;
                        })}
                      />
                    </label>
                  )}
                </div>
              );
            })
          ) : (
            <p className="muted">Add shader.param.* nodes to expose uniforms.</p>
          )}

          <span className="micro-label cyan">GENERATED CODE</span>
          {generatedSource ? (
            <pre
              style={{
                margin: 0,
                maxHeight: 220,
                overflow: 'auto',
                fontSize: 10,
                lineHeight: '13px',
                whiteSpace: 'pre',
                color: CODE_COLOR,
                background: 'var(--bg-input)',
                border: '1px solid var(--border-subtle)',
                borderRadius: 4,
                padding: 6,
              }}
            >
              {generatedSource}
            </pre>
          ) : (
            <p className="muted">The emitted HLSL appears after the first preview.</p>
          )}

          <span className="micro-label cyan">DIAGNOSTICS</span>
          {issues.length > 0 ? (
            issues.map((issue, index) => (
              <button
                key={index}
                type="button"
                style={{
                  display: 'block',
                  width: '100%',
                  textAlign: 'left',
                  color: issue.severity === 'error' ? ERROR_COLOR : WARNING_COLOR,
                  margin: 0,
                  padding: '2px 4px',
                  background: 'none',
                  border: 'none',
                  cursor: issue.nodeId ? 'pointer' : 'default',
                  fontSize: 11,
                }}
                onClick={() => issue.nodeId && setSelectedNode(issue.nodeId)}
                title={issue.nodeId ? `Select node ${issue.nodeId}` : undefined}
              >
                {issue.severity === 'error' ? '⛔' : '⚠'} {issue.message}
              </button>
            ))
          ) : (
            <p className="muted">No issues.</p>
          )}
        </aside>
      </div>

      <datalist id="juicefx-texture-keys">
        {textureKeys.map((key) => (
          <option value={key} key={key} />
        ))}
      </datalist>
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
