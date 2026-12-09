import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);
const SELF_SOURCES = new Set(['animtree.save']);

// Node canvas geometry mirrors GraphEditorTool.jsx (pan/zoom canvas, typed
// ports) with an extra animated film-strip block per state node.
const NODE_WIDTH = 176;
const HEADER_HEIGHT = 24;
const PORT_ROW_HEIGHT = 22;
const NODE_BOTTOM_PAD = 8;
const PREVIEW_HEIGHT = 72;
const PREVIEW_PAD = 6;
const READOUT_HEIGHT = 26;
const PORT_HIT_RADIUS = 24;
const EDGE_MAGNET = 48;
const ROW_SLACK = 8;
const ZOOM_MIN = 0.4;
const ZOOM_MAX = 2.5;
const DEFAULT_FPS = 8;

const FLOW_COLOR = 'var(--neon-cyan)';
const EVENT_COLOR = 'var(--neon-magenta)';
const ERROR_COLOR = 'var(--danger-text)';
const WARNING_COLOR = 'var(--neon-amber)';
const FRAME_COLOR = 'var(--neon-amber)';
const ENTRY_COLOR = 'var(--neon-green)';

const OPERATORS = ['==', '!=', '>', '<', 'IsTrue', 'IsFalse'];
// Data conditions poll component properties, so only value kinds the runtime
// getter can compare are offered in the property dropdown.
const CONDITION_KINDS = new Set(['boolean', 'number', 'string', 'enum']);

const TICK_MS = 100;

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function finiteNumber(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

// Live mirror of Engine's NodeGraph.ArePortTypesCompatible so incompatible
// links are rejected while dragging; animtree.validate re-checks authoritatively.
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

// Live mirror of Engine's Spritesheet.ComputeGrid so film strips react while a
// state's sheet binding changes; the saved sheet is recomputed on the backend.
function computeGrid(cellWidth, cellHeight, spacing, margin, textureWidth, textureHeight) {
  if (cellWidth <= 0 || cellHeight <= 0 || textureWidth <= 0 || textureHeight <= 0) {
    return { columns: 0, rows: 0 };
  }

  const stepX = cellWidth + Math.max(0, spacing);
  const stepY = cellHeight + Math.max(0, spacing);
  const columns = Math.max(0, Math.floor(
    (textureWidth - 2 * Math.max(0, margin) + Math.max(0, spacing)) / stepX));
  const rows = Math.max(0, Math.floor(
    (textureHeight - 2 * Math.max(0, margin) + Math.max(0, spacing)) / stepY));
  return { columns, rows };
}

function cellRectangle(index, cellWidth, cellHeight, spacing, margin, columns) {
  if (columns <= 0 || index < 0) return null;
  const column = index % columns;
  const row = Math.floor(index / columns);
  return {
    x: Math.max(0, margin) + column * (cellWidth + Math.max(0, spacing)),
    y: Math.max(0, margin) + row * (cellHeight + Math.max(0, spacing)),
    width: cellWidth,
    height: cellHeight,
  };
}

// Ports are derived live from the state itself (descriptor flow ports plus one
// typed event port per event-bearing cell when ExposeCellPorts is on), matching
// what AnimTreeToolService computes when the document is saved/reopened.
function statePorts(state, descriptor) {
  const inputs = (descriptor?.inputs?.length
    ? descriptor.inputs
    : [{ id: 'in', name: 'In', type: 'flow' }]
  ).map((port) => ({ id: port.id, name: port.name, type: port.type, required: Boolean(port.required) }));
  const outputs = [{ id: 'out', name: 'Out', type: 'flow' }];
  if (state.exposeCellPorts) {
    const seen = new Set();
    (state.cellEvents || []).forEach((cellEvent) => {
      if (seen.has(cellEvent.cellIndex)) return;
      seen.add(cellEvent.cellIndex);
      outputs.push({
        id: `cell${cellEvent.cellIndex}`,
        name: `Cell ${cellEvent.cellIndex}`,
        type: 'event',
      });
    });
  }
  return { inputs, outputs };
}

function stateNodeHeight(state, ports) {
  const rows = Math.max(ports.inputs.length, ports.outputs.length, 1);
  return HEADER_HEIGHT + rows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD + PREVIEW_HEIGHT + READOUT_HEIGHT;
}

function portPosition(ports, nodeId, portId, direction, nodeX, nodeY) {
  const list = direction === 'input' ? ports.inputs : ports.outputs;
  const index = list.findIndex((port) => port.id === portId);
  return {
    x: direction === 'input' ? nodeX : nodeX + NODE_WIDTH,
    y: nodeY + HEADER_HEIGHT + Math.max(index, 0) * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2,
  };
}

// Frontend frame stepping: same accumulator idea as AnimationSystem but
// recomputed per paint — the backend only serves the sheet texture.
function stepFrame(tick, state, detail) {
  const frames = Array.isArray(state.frames) && state.frames.length > 0 ? state.frames : null;
  const sheetCells = Math.max(1, (detail?.columns || 0) * (detail?.rows || 0));
  const frameCount = frames ? frames.length : sheetCells;
  const fps = Math.max(0.1, finiteNumber(state.fps, DEFAULT_FPS)) * Math.max(0, finiteNumber(state.speed, 1));
  const elapsedFrames = Math.floor((tick * TICK_MS * fps) / 1000);
  const playing = state.loop === false ? Math.min(elapsedFrames, frameCount - 1) : elapsedFrames % frameCount;
  const index = Math.max(0, Math.min(playing, frameCount - 1));
  return frames ? frames[index] : index;
}

function parseFrameList(raw) {
  return String(raw || '')
    .split(',')
    .map((token) => Number.parseInt(token.trim(), 10))
    .filter((value) => Number.isInteger(value) && value >= 0);
}

function nextStateId(states) {
  const ids = new Set(states.map((state) => state.id));
  let index = 1;
  while (ids.has(`state${index}`)) index += 1;
  return `state${index}`;
}

export default function AnimationTreeTool() {
  const [trees, setTrees] = useState([]);
  const [nodeTypes, setNodeTypes] = useState([]);
  const [sheetKeys, setSheetKeys] = useState([]);
  const [componentTypes, setComponentTypes] = useState([]);
  const [propertySchemas, setPropertySchemas] = useState({});
  const [sheetDetails, setSheetDetails] = useState({});
  const [selectedPath, setSelectedPath] = useState('');
  const [edit, setEdit] = useState(null);
  const [selectedState, setSelectedState] = useState('');
  const [selectedEdge, setSelectedEdge] = useState(-1);
  const [selectedCell, setSelectedCell] = useState(-1);
  const [issues, setIssues] = useState([]);
  const [view, setView] = useState({ x: -20, y: -20, zoom: 1 });
  const [dragNode, setDragNode] = useState(null);
  const [connect, setConnect] = useState(null);
  const [pan, setPan] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const [tick, setTick] = useState(0);
  const mountedRef = useRef(true);
  const svgRef = useRef(null);
  const [canvasSize, setCanvasSize] = useState({ width: 800, height: 520 });

  // The anim node-type descriptors are served by graph.nodeTypes (shared
  // declarative *.nodetype.yaml registry); the tool filters to anim.* ids.
  const descriptorByType = useMemo(
    () => new Map(nodeTypes.map((descriptor) => [descriptor.id, descriptor])),
    [nodeTypes]);
  const stateDescriptor = descriptorByType.get('anim.state') || null;

  const portsByState = useMemo(() => {
    const map = new Map();
    (edit?.states || []).forEach((state) => {
      map.set(state.id, statePorts(state, stateDescriptor));
    });
    return map;
  }, [edit, stateDescriptor]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (SELF_SOURCES.has(envelope?.source)) return;
      loadTrees();
    });
    return () => {
      mountedRef.current = false;
      stop();
    };
    // loadTrees is stable below; the subscription is armed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // The svg only exists while a tree is open, so the canvas-size observer
  // attaches through the ref callback (same reasoning as GraphEditorTool).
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

  // One shared animation clock drives every state node's film strip.
  useEffect(() => {
    const timer = window.setInterval(() => setTick((current) => current + 1), TICK_MS);
    return () => window.clearInterval(timer);
  }, []);

  const loadTrees = useCallback(async () => {
    setBusy(true);
    try {
      const [list, types, keys, componentList] = await Promise.all([
        sendCommand('animtree.list'),
        sendCommand('graph.nodeTypes'),
        sendCommand('spritesheet.keys').catch(() => null),
        sendCommand('component.types.list').catch(() => null),
      ]);
      if (!mountedRef.current) return;
      setTrees(Array.isArray(list?.trees) ? list.trees : []);
      setNodeTypes((Array.isArray(types?.nodeTypes) ? types.nodeTypes : [])
        .filter((descriptor) => String(descriptor?.id || '').startsWith('anim.')));
      setSheetKeys(Array.isArray(keys?.keys) ? keys.keys : []);
      setComponentTypes(Array.isArray(componentList?.types) ? componentList.types : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list animation trees.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    loadTrees();
  }, [loadTrees]);

  // Sheet details (texture data URL + grid) for every bound sheet feed the
  // animated state previews and the inspector film strip.
  const sheetSignature = useMemo(
    () => [...new Set((edit?.states || []).map((state) => state.sheetPath).filter(Boolean))].sort().join('|'),
    [edit]);
  useEffect(() => {
    const keys = sheetSignature ? sheetSignature.split('|') : [];
    let cancelled = false;
    void (async () => {
      // `spritesheet.keys` returns Spritesheets-root-relative keys (the same
      // convention the runtime's Spritesheet.ResolvePath and the saved
      // .animtree use), but `spritesheet.get` wants a project-relative path.
      // Map each key to its sheet's project-relative path via spritesheet.list.
      let pathByKey = null;
      try {
        const list = await sendCommand('spritesheet.list');
        pathByKey = {};
        for (const key of keys) {
          const lower = `${String(key).toLowerCase()}.sprsheet`;
          const match = (Array.isArray(list?.sheets) ? list.sheets : []).find((sheet) => {
            const path = String(sheet?.path || '').replace(/\\/g, '/').toLowerCase();
            return path === lower || path.endsWith(`/${lower}`);
          });
          if (match?.path) pathByKey[key] = match.path;
        }
      } catch {
        pathByKey = null;
      }
      const entries = await Promise.all(keys.map((key) => sendCommand('spritesheet.get', { path: pathByKey?.[key] || key })
        .then((detail) => [key, detail])
        .catch(() => [key, { issue: 'missing' }])));
      if (!cancelled && mountedRef.current) {
        setSheetDetails(Object.fromEntries(entries));
      }
    })();
    return () => { cancelled = true; };
  }, [sheetSignature]);

  // Schemas for every component type referenced by a condition, so the edge
  // inspector can offer property/operator/value dropdowns. `property.describe`
  // is the same command the Inspector uses — no dedicated backend command.
  const conditionTypeSignature = useMemo(
    () => [...new Set((edit?.transitions || [])
      .flatMap((transition) => transition.conditions || [])
      .map((condition) => condition.componentType)
      .filter(Boolean))]
      .sort()
      .join('|'),
    [edit]);
  useEffect(() => {
    const typeNames = conditionTypeSignature ? conditionTypeSignature.split('|') : [];
    let cancelled = false;
    Promise.all(typeNames.map((typeName) => sendCommand('property.describe', { typeName })
      .then((schema) => [typeName, schema])
      .catch(() => [typeName, null])))
      .then((entries) => {
        if (!cancelled && mountedRef.current) {
          setPropertySchemas(Object.fromEntries(entries.filter(([, schema]) => schema)));
        }
      });
    return () => { cancelled = true; };
  }, [conditionTypeSignature]);

  const openTree = useCallback(async (path) => {
    setError('');
    setBusy(true);
    try {
      const opened = await sendCommand('animtree.open', { path });
      if (!mountedRef.current) return;
      const tree = opened?.tree;
      setSelectedPath(tree?.relativePath || path);
      setEdit({
        name: tree?.name || '',
        entryStateId: tree?.entryStateId || '',
        states: (tree?.states || []).map((state) => ({
          id: state.id,
          displayName: state.displayName || '',
          sheetPath: state.sheetPath || '',
          frames: Array.isArray(state.frames) ? [...state.frames] : [],
          fps: state.fps ?? null,
          loop: state.loop ?? null,
          speed: state.speed ?? null,
          cellEvents: (state.cellEvents || []).map((cellEvent) => ({ ...cellEvent })),
          x: finiteNumber(state.x, 0),
          y: finiteNumber(state.y, 0),
          exposeCellPorts: Boolean(state.exposeCellPorts),
        })),
        transitions: (tree?.transitions || []).map((transition) => ({
          fromStateId: transition.fromStateId,
          toStateId: transition.toStateId,
          trigger: transition.trigger || '',
          conditions: (transition.conditions || []).map((condition) => ({ ...condition })),
          exitTimeFraction: finiteNumber(transition.exitTimeFraction, 1),
          timerSeconds: transition.timerSeconds ?? null,
          priority: transition.priority ?? 0,
        })),
      });
      setSelectedState('');
      setSelectedEdge(-1);
      setSelectedCell(-1);
      setIssues(Array.isArray(opened?.issues) ? opened.issues : []);
      setStatus(`Loaded ${tree?.relativePath || path}`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, `Failed to open '${path}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  const newTree = useCallback(() => {
    setSelectedPath('');
    setSelectedState('');
    setSelectedEdge(-1);
    setSelectedCell(-1);
    setIssues([]);
    setEdit({ name: 'NewAnimTree', entryStateId: '', states: [], transitions: [] });
    setStatus('New animation tree — save to write the .animtree file.');
  }, []);

  const saveTree = useCallback(async () => {
    if (!edit) return;
    setError('');
    setBusy(true);
    try {
      const result = await sendCommand('animtree.save', {
        relativePath: selectedPath || null,
        name: edit.name,
        entryStateId: edit.entryStateId || '',
        states: edit.states.map((state) => ({
          id: state.id,
          displayName: state.displayName,
          sheetPath: state.sheetPath,
          frames: state.frames,
          fps: state.fps,
          loop: state.loop,
          speed: state.speed,
          cellEvents: (state.cellEvents || []).map((cellEvent) => ({
            cellIndex: cellEvent.cellIndex,
            targetGameObjectId: cellEvent.targetGameObjectId || '',
            targetComponentTypeName: cellEvent.targetComponentTypeName || '',
            methodName: cellEvent.methodName || '',
          })),
          x: state.x,
          y: state.y,
          exposeCellPorts: state.exposeCellPorts,
        })),
        transitions: edit.transitions.map((transition) => ({
          fromStateId: transition.fromStateId,
          toStateId: transition.toStateId,
          trigger: transition.trigger,
          conditions: transition.conditions,
          exitTimeFraction: transition.exitTimeFraction,
          timerSeconds: transition.timerSeconds ?? null,
          priority: transition.priority,
        })),
      });
      if (!mountedRef.current) return;
      const savedPath = result?.relativePath || selectedPath;
      setSelectedPath(savedPath || '');
      if (savedPath) {
        const validation = await sendCommand('animtree.validate', { path: savedPath });
        if (mountedRef.current) setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      }
      setStatus(`Saved ${savedPath}`);
      await loadTrees();
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to save animation tree.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [edit, selectedPath, loadTrees]);

  const validateTree = useCallback(async () => {
    if (!selectedPath) return;
    setError('');
    setBusy(true);
    try {
      const validation = await sendCommand('animtree.validate', { path: selectedPath });
      if (!mountedRef.current) return;
      setIssues(Array.isArray(validation?.issues) ? validation.issues : []);
      setStatus(`Validated ${selectedPath} — ${validation?.issues?.length || 0} issue(s).`);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to validate animation tree.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [selectedPath]);

  // --- state / transition editing -------------------------------------------

  const addState = useCallback(() => {
    setEdit((current) => {
      if (!current) return current;
      const world = screenToWorld({ x: canvasSize.width / 2, y: canvasSize.height / 2 }, view);
      const id = nextStateId(current.states);
      setSelectedState(id);
      setSelectedEdge(-1);
      return {
        ...current,
        states: [...current.states, {
          id,
          displayName: '',
          sheetPath: '',
          frames: [],
          // Concrete defaults matching AnimationComponent's own defaults
          // (Engine\ECS\Components\AnimationComponent.cs:17-19) so new states
          // play immediately in the node preview and at runtime.
          fps: DEFAULT_FPS,
          loop: true,
          speed: 1,
          cellEvents: [],
          x: Math.round(world.x * 10) / 10,
          y: Math.round(world.y * 10) / 10,
          exposeCellPorts: false,
        }],
      };
    });
  }, [view, canvasSize]);

  const updateState = useCallback((stateId, patch) => {
    setEdit((current) => (!current ? current : {
      ...current,
      states: current.states.map((state) => (state.id === stateId ? { ...state, ...patch } : state)),
    }));
  }, []);

  const setEntryState = useCallback((stateId) => {
    setEdit((current) => (!current ? current : { ...current, entryStateId: stateId }));
    setStatus(`Entry state: ${stateId}`);
  }, []);

  const deleteSelected = useCallback(() => {
    if (!edit) return;
    setEdit((current) => {
      if (selectedEdge >= 0 && selectedEdge < current.transitions.length) {
        setSelectedEdge(-1);
        return {
          ...current,
          transitions: current.transitions.filter((_, index) => index !== selectedEdge),
        };
      }
      if (selectedState) {
        setSelectedState('');
        return {
          ...current,
          entryStateId: current.entryStateId === selectedState ? '' : current.entryStateId,
          states: current.states.filter((state) => state.id !== selectedState),
          transitions: current.transitions.filter((transition) =>
            transition.fromStateId !== selectedState && transition.toStateId !== selectedState),
        };
      }
      return current;
    });
  }, [edit, selectedState, selectedEdge]);

  // --- viewport mapping (same canvas math as GraphEditorTool) ----------------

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
    setSelectedState('');
    setSelectedEdge(-1);
    setSelectedCell(-1);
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
      setEdit((current) => (!current ? current : {
        ...current,
        states: current.states.map((state) => (state.id === dragNode.id
          ? {
            ...state,
            x: Math.round((point.x - dragNode.offsetX / view.zoom) * 10) / 10,
            y: Math.round((point.y - dragNode.offsetY / view.zoom) * 10) / 10,
          }
          : state)),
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
    setConnect((current) => (current?.overPort ? current : null));
  }, []);

  const startStateDrag = useCallback((state, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedState(state.id);
    setSelectedEdge(-1);
    const point = svgWorldPoint(event);
    if (!point) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragNode({
      id: state.id,
      offsetX: (point.x - state.x) * view.zoom,
      offsetY: (point.y - state.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  const startConnect = useCallback((state, port, direction, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedEdge(-1);
    const screen = svgScreenPoint(event);
    event.currentTarget.setPointerCapture(event.pointerId);
    setConnect({
      fromState: state.id,
      fromPort: port.id,
      fromDirection: direction,
      fromType: port.type,
      cursorScreen: screen,
      overPort: null,
    });
  }, [svgScreenPoint]);

  // While a link is pending, every port hit-test feeds overPort; pointerup
  // over a compatible opposite-direction port creates the transition.
  const pendingTargets = useMemo(() => {
    if (!connect || !edit) return [];
    return edit.states.flatMap((state) => {
      const ports = portsByState.get(state.id) || { inputs: [], outputs: [] };
      return [
        ...ports.inputs.map((port) => ({ state, port, direction: 'input' })),
        ...ports.outputs.map((port) => ({ state, port, direction: 'output' })),
      ];
    }).filter((target) => {
      if (target.state.id === connect.fromState) return false;
      if (target.direction === connect.fromDirection) return false;
      const [fromType, toType] = connect.fromDirection === 'output'
        ? [connect.fromType, target.port.type]
        : [target.port.type, connect.fromType];
      return portTypesCompatible(fromType, toType);
    });
  }, [connect, edit, portsByState]);

  useEffect(() => {
    if (!connect || !connect.cursorScreen) return;
    const world = screenToWorld(connect.cursorScreen, view);
    let best = null;
    let bestScore = Infinity;
    for (const target of pendingTargets) {
      const node = target.state;
      const position = portPosition(
        portsByState.get(node.id), node.id, target.port.id, target.direction, node.x, node.y);
      const score = portHitScore(world, position, view.zoom);
      if (score !== null && score < bestScore) {
        bestScore = score;
        best = target;
      }
    }
    const overPort = best
      ? { state: best.state.id, port: best.port.id, direction: best.direction }
      : null;
    setConnect((current) => (current && current.overPort !== overPort
      ? { ...current, overPort }
      : current));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [connect?.cursorScreen?.x, connect?.cursorScreen?.y, view, pendingTargets, portsByState]);

  // Transitions are state-to-state: dropping a compatible flow link replaces
  // any existing transition between the same pair (the edge inspector edits
  // trigger/conditions/priority). Cell event ports stay visual only — 'event'
  // ports are deliberately not compatible with any receiver port.
  const finishConnect = useCallback(() => {
    setConnect((current) => {
      if (!current || !current.overPort) return null;
      const fromState = current.fromDirection === 'output' ? current.fromState : current.overPort.state;
      const toState = current.fromDirection === 'output' ? current.overPort.state : current.fromState;
      setEdit((editCurrent) => {
        if (!editCurrent) return editCurrent;
        if (editCurrent.transitions.some((transition) =>
          transition.fromStateId === fromState && transition.toStateId === toState)) {
          return editCurrent;
        }
        return {
          ...editCurrent,
          transitions: [...editCurrent.transitions, {
            fromStateId: fromState,
            toStateId: toState,
            trigger: '',
            conditions: [],
            exitTimeFraction: 1,
            timerSeconds: null,
            priority: 0,
          }],
        };
      });
      return null;
    });
  }, []);

  const onPointerUp = useCallback(() => {
    finishConnect();
    setPan(null);
    setDragNode(null);
  }, [finishConnect]);

  // Any-state edges (empty from-state) leave whatever state is current and are
  // evaluated in the same priority order as ordinary transitions. They target
  // the selected state, falling back to the entry state.
  const addAnyStateEdge = useCallback(() => {
    setEdit((editCurrent) => {
      if (!editCurrent) return editCurrent;
      const target = (selectedState && editCurrent.states.some((state) => state.id === selectedState))
        ? selectedState
        : editCurrent.states.find((state) => state.id === editCurrent.entryStateId)?.id
          || editCurrent.states[0]?.id;
      if (!target) return editCurrent;
      if (editCurrent.transitions.some((transition) => !transition.fromStateId && transition.toStateId === target)) {
        return editCurrent;
      }
      return {
        ...editCurrent,
        transitions: [...editCurrent.transitions, {
          fromStateId: '',
          toStateId: target,
          trigger: '',
          conditions: [],
          exitTimeFraction: 0,
          timerSeconds: null,
          priority: 0,
        }],
      };
    });
  }, [selectedState]);

  // --- render ----------------------------------------------------------------

  const stateById = useMemo(
    () => new Map((edit?.states || []).map((state) => [state.id, state])),
    [edit]);

  // Any-state edges originate from a fixed "Any state" anchor placed to the
  // left of the leftmost state node.
  const anyStateAnchor = useMemo(() => {
    const states = edit?.states || [];
    if (!states.length) return { x: 0, y: 0 };
    const minX = Math.min(...states.map((state) => state.x));
    const minY = Math.min(...states.map((state) => state.y));
    return { x: minX - 90, y: minY + HEADER_HEIGHT + 40 };
  }, [edit]);

  const viewBox = `${view.x} ${view.y} ${canvasSize.width / view.zoom} ${canvasSize.height / view.zoom}`;

  const selectedStateModel = edit?.states.find((state) => state.id === selectedState) || null;
  const selectedTransition = edit && selectedEdge >= 0 && selectedEdge < edit.transitions.length
    ? edit.transitions[selectedEdge]
    : null;

  const renderTransition = (transition, index) => {
    const fromState = stateById.get(transition.fromStateId);
    const toState = stateById.get(transition.toStateId);
    if (!toState) return null;
    const isAnyState = !fromState;
    const from = fromState
      ? portPosition(
        portsByState.get(fromState.id), fromState.id, 'out', 'output', fromState.x, fromState.y)
      : anyStateAnchor;
    const to = portPosition(
      portsByState.get(toState.id), toState.id, 'in', 'input', toState.x, toState.y);
    const isSelected = selectedEdge === index;
    const midX = (from.x + to.x) / 2;
    const midY = (from.y + to.y) / 2;
    // The anchor marker renders once, on the first any-state edge.
    const showAnyStateMarker = isAnyState &&
      index === (edit?.transitions || []).findIndex((candidate) => !candidate.fromStateId);
    return (
      <g key={`${transition.fromStateId}->${transition.toStateId}-${index}`}>
        {showAnyStateMarker && (
          <g>
            <circle cx={from.x} cy={from.y} r={9} style={{ fill: 'var(--bg-input)', stroke: ENTRY_COLOR, strokeWidth: 2 }} />
            <text
              x={from.x}
              y={from.y - 16}
              textAnchor="middle"
              fontSize={10}
              style={{ pointerEvents: 'none', fill: ENTRY_COLOR }}
            >
              Any state
            </text>
          </g>
        )}
        <path
          d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
          fill="none"
          strokeWidth={isSelected ? 3 : 2}
          style={{ cursor: 'pointer', stroke: isSelected ? 'var(--t2d-text-primary)' : FLOW_COLOR }}
          onPointerDown={(event) => {
            event.preventDefault();
            event.stopPropagation();
            setSelectedEdge(index);
            setSelectedState('');
            setSelectedCell(-1);
          }}
        />
        {transition.trigger && (
          <text
            x={midX}
            y={midY - 6}
            textAnchor="middle"
            fontSize={10}
            style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
          >
            {transition.trigger}
          </text>
        )}
      </g>
    );
  };

  return (
    <section className="panel graph-editor animation-tree">
      <div className="graph-editor-layout" style={{ display: 'flex', gap: 12, height: '100%' }}>
        <aside style={{ width: 220, flexShrink: 0, overflowY: 'auto' }}>
          <span className="micro-label cyan">ANIM TREES</span>
          <div className="tool-buttons">
            <button type="button" onClick={newTree} disabled={busy}>New tree</button>
          </div>
          <ul className="graph-list">
            {trees.map((tree) => (
              <li key={tree.relativePath}>
                <button
                  type="button"
                  onClick={() => openTree(tree.relativePath)}
                  disabled={busy}
                  className={tree.relativePath === selectedPath ? 'is-selected' : undefined}
                >
                  {tree.relativePath}
                  {tree.issue ? ` ⚠ ${tree.issue}` : ''}
                </button>
              </li>
            ))}
            {trees.length === 0 && <li className="muted">No .animtree files yet.</li>}
          </ul>

          <span className="micro-label cyan">NODE TYPES</span>
          <div className="tool-buttons">
            {nodeTypes.filter((descriptor) => descriptor.id === 'anim.state').map((descriptor) => (
              <button
                key={descriptor.id}
                type="button"
                onClick={addState}
                disabled={busy || !edit}
                title={descriptor.description}
              >
                {descriptor.displayName || 'State'}
              </button>
            ))}
          </div>
          <p className="muted" style={{ fontSize: 11 }}>
            Entry is implicit: select a state and press “Set as entry”.
          </p>
        </aside>

        <div style={{ flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', gap: 8 }}>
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
                <button type="button" onClick={saveTree} disabled={busy}>
                  {selectedPath ? 'Save' : 'Save as new'}
                </button>
                <button type="button" onClick={validateTree} disabled={busy || !selectedPath}>
                  Validate
                </button>
                <button type="button" onClick={addAnyStateEdge} disabled={busy || !edit || edit.states.length === 0}>
                  Add any-state edge
                </button>
                <span className="muted">Drag background to pan, wheel to zoom.</span>
              </div>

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

                {edit.transitions.map(renderTransition)}

                {connect && connect.cursorScreen && (() => {
                  const fromState = stateById.get(connect.fromState);
                  if (!fromState) return null;
                  const from = portPosition(
                    portsByState.get(fromState.id), fromState.id,
                    connect.fromPort, connect.fromDirection, fromState.x, fromState.y);
                  const overState = connect.overPort
                    ? stateById.get(connect.overPort.state)
                    : null;
                  const over = overState
                    ? portPosition(
                      portsByState.get(overState.id), overState.id,
                      connect.overPort.port, connect.overPort.direction, overState.x, overState.y)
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

                {edit.states.map((state) => {
                  const ports = portsByState.get(state.id) || { inputs: [], outputs: [] };
                  const isSelected = selectedState === state.id;
                  const isEntry = edit.entryStateId === state.id;
                  const detail = sheetDetails[state.sheetPath];
                  const frameIndex = stepFrame(tick, state, detail);
                  const eventCells = [...new Set((state.cellEvents || []).map((cellEvent) => cellEvent.cellIndex))];
                  const portRows = Math.max(ports.inputs.length, ports.outputs.length, 1);
                  const height = stateNodeHeight(state, ports);
                  const previewTop = state.y + HEADER_HEIGHT + portRows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD;
                  const previewWidth = NODE_WIDTH - PREVIEW_PAD * 2;
                  return (
                    <g key={state.id}>
                      <rect
                        x={state.x}
                        y={state.y}
                        width={NODE_WIDTH}
                        height={height}
                        rx={6}
                        strokeWidth={isSelected ? 2 : 1}
                        style={{
                          cursor: 'grab',
                          fill: isSelected ? 'var(--bg-surface)' : 'var(--bg-panel)',
                          stroke: isSelected ? 'var(--neon-amber)' : 'var(--border-subtle)',
                        }}
                        onPointerDown={(event) => startStateDrag(state, event)}
                      />
                      <text
                        x={state.x + 10}
                        y={state.y + 16}
                        fontSize={12}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-primary)' }}
                      >
                        {state.displayName || state.id}
                      </text>
                      {isEntry && (
                        <text
                          x={state.x + NODE_WIDTH - 10}
                          y={state.y + 16}
                          textAnchor="end"
                          fontSize={10}
                          style={{ pointerEvents: 'none', fill: ENTRY_COLOR }}
                        >
                          ▶ ENTRY
                        </text>
                      )}
                      {ports.inputs.map((port, index) => (
                        <circle
                          key={`in-${port.id}`}
                          cx={state.x}
                          cy={state.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : EVENT_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(state, port, 'input', event)}
                        />
                      ))}
                      {ports.outputs.map((port, index) => (
                        <circle
                          key={`out-${port.id}`}
                          cx={state.x + NODE_WIDTH}
                          cy={state.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : EVENT_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(state, port, 'output', event)}
                        />
                      ))}
                      {ports.inputs.map((port, index) => (
                        <text
                          key={`in-label-${port.id}`}
                          x={state.x + 10}
                          y={state.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                          fill={port.required ? WARNING_COLOR : 'var(--t2d-text-muted)'}
                          fontSize={10}
                          style={{ pointerEvents: 'none' }}
                        >
                          {port.name || port.id}{port.required ? ' *' : ''}
                        </text>
                      ))}
                      {ports.outputs.map((port, index) => (
                        <text
                          key={`out-label-${port.id}`}
                          x={state.x + NODE_WIDTH - 10}
                          y={state.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                          textAnchor="end"
                          fontSize={10}
                          style={{ pointerEvents: 'none', fill: isFlowPort(port) ? 'var(--t2d-text-muted)' : EVENT_COLOR }}
                        >
                          {port.name || port.id}
                        </text>
                      ))}

                      {/* Animated film-strip preview: the current cell of the
                          bound sheet, stepped on the shared frontend clock. */}
                      <svg
                        x={state.x + PREVIEW_PAD}
                        y={previewTop}
                        width={previewWidth}
                        height={PREVIEW_HEIGHT}
                        viewBox="0 0 64 64"
                        preserveAspectRatio="xMidYMid meet"
                        style={{ pointerEvents: 'none', borderRadius: 4, background: 'var(--bg-input)' }}
                      >
                        {(() => {
                          if (!detail || detail.issue || detail.textureIssue || !detail.textureDataUrl) {
                            return (
                              <text x={32} y={36} textAnchor="middle" fontSize={8}
                                style={{ fill: 'var(--t2d-text-muted)' }}>
                                {state.sheetPath ? 'no preview' : 'no sheet'}
                              </text>
                            );
                          }
                          const rect = cellRectangle(
                            frameIndex,
                            detail.cellWidth,
                            detail.cellHeight,
                            detail.spacing,
                            detail.margin,
                            detail.columns);
                          if (!rect) return null;
                          return (
                            <svg
                              x={0}
                              y={0}
                              width={64}
                              height={64}
                              viewBox={`${rect.x} ${rect.y} ${rect.width} ${rect.height}`}
                              preserveAspectRatio="xMidYMid slice"
                            >
                              <image
                                href={detail.textureDataUrl}
                                x={0}
                                y={0}
                                width={detail.textureWidth}
                                height={detail.textureHeight}
                              />
                            </svg>
                          );
                        })()}
                      </svg>

                      <text
                        x={state.x + PREVIEW_PAD}
                        y={previewTop + PREVIEW_HEIGHT + 12}
                        fontSize={9}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                      >
                        {(() => {
                          const frames = state.frames.length > 0 ? state.frames.length : 'all';
                          const fps = finiteNumber(state.fps, DEFAULT_FPS);
                          const speed = finiteNumber(state.speed, 1);
                          return `${frames} frames · ${fps} fps${speed !== 1 ? ` ×${speed}` : ''}${state.loop === false ? '' : ' · loop'}${eventCells.length ? ` · ${eventCells.length} cell event(s)` : ''}`;
                        })()}
                      </text>
                      <text
                        x={state.x + PREVIEW_PAD}
                        y={previewTop + PREVIEW_HEIGHT + 22}
                        fontSize={9}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                      >
                        {state.sheetPath || 'no sheet bound'}
                      </text>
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

              {selectedStateModel ? (
                <StateInspector
                  state={selectedStateModel}
                  detail={sheetDetails[selectedStateModel.sheetPath]}
                  sheetKeys={sheetKeys}
                  componentTypes={componentTypes}
                  isEntry={edit.entryStateId === selectedStateModel.id}
                  selectedCell={selectedCell}
                  onSelectCell={setSelectedCell}
                  onUpdate={(patch) => updateState(selectedStateModel.id, patch)}
                  onSetEntry={() => setEntryState(selectedStateModel.id)}
                  onDelete={deleteSelected}
                />
              ) : selectedTransition ? (
                <TransitionInspector
                  transition={selectedTransition}
                  fromState={stateById.get(selectedTransition.fromStateId)}
                  toState={stateById.get(selectedTransition.toStateId)}
                  componentTypes={componentTypes}
                  propertySchemas={propertySchemas}
                  onUpdate={(patch) => {
                    setEdit((current) => (!current ? current : {
                      ...current,
                      transitions: current.transitions.map((transition, index) => (
                        index === selectedEdge ? { ...transition, ...patch } : transition)),
                    }));
                  }}
                  onDelete={deleteSelected}
                />
              ) : (
                <p className="muted">
                  Select a state to edit its sheet, cell events and ports, or a transition to edit
                  its trigger and conditions.
                </p>
              )}
            </>
          ) : (
            <p className="muted">Open an animation tree from the list, or create a new one.</p>
          )}

          {status && <p className="muted">{status}</p>}
          {error && <p style={{ color: ERROR_COLOR }}>{error}</p>}
        </div>
      </div>
    </section>
  );
}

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

const inputStyle = {
  width: '100%',
  boxSizing: 'border-box',
  background: 'var(--bg-input)',
  border: '1px solid var(--border-subtle)',
  borderRadius: 3,
  color: 'var(--t2d-text-primary)',
  fontSize: 11,
  padding: '1px 4px',
};

// Static film strip for the state inspector: the sheet grid with per-cell
// overlays — amber for playback frames, magenta dots for event-bearing cells.
// Clicking a cell picks it for "add cell event".
function FilmStrip({ detail, frames, eventCells, selectedCell, onSelectCell }) {
  if (!detail || detail.issue || detail.textureIssue || !detail.textureDataUrl) {
    return <p className="muted" style={{ fontSize: 11 }}>{detail?.issue || detail?.textureIssue || 'No texture preview.'}</p>;
  }

  const cellRect = (index) => cellRectangle(
    index, detail.cellWidth, detail.cellHeight, detail.spacing, detail.margin, detail.columns);
  const cellCount = Math.max(0, (detail.columns || 0) * (detail.rows || 0));
  const frameSet = new Set(frames);

  return (
    <svg
      viewBox={`0 0 ${detail.textureWidth} ${detail.textureHeight}`}
      style={{ width: '100%', maxHeight: 140, background: 'var(--bg-input)', borderRadius: 4 }}
    >
      <image href={detail.textureDataUrl} x={0} y={0} width={detail.textureWidth} height={detail.textureHeight} />
      {Array.from({ length: cellCount }, (_, index) => cellRect(index))
        .filter(Boolean)
        .map((rect, index) => (
          <rect
            key={`cell-${index}`}
            x={rect.x}
            y={rect.y}
            width={rect.width}
            height={rect.height}
            fill="transparent"
            stroke={selectedCell === index ? 'var(--t2d-text-primary)' : frameSet.has(index) ? FRAME_COLOR : 'var(--border-neutral)'}
            strokeWidth={selectedCell === index ? 3 : frameSet.has(index) ? 2 : 1}
            style={{ cursor: 'pointer' }}
            onPointerDown={(event) => {
              event.preventDefault();
              event.stopPropagation();
              onSelectCell(index);
            }}
          />
        ))}
      {eventCells.map((cellIndex) => {
        const rect = cellRect(cellIndex);
        if (!rect) return null;
        return (
          <circle
            key={`event-${cellIndex}`}
            cx={rect.x + rect.width - 6}
            cy={rect.y + 6}
            r={4}
            style={{ pointerEvents: 'none', fill: EVENT_COLOR }}
          />
        );
      })}
    </svg>
  );
}

function StateInspector({
  state, detail, sheetKeys, componentTypes, isEntry,
  selectedCell, onSelectCell, onUpdate, onSetEntry, onDelete,
}) {
  const eventCells = [...new Set((state.cellEvents || []).map((cellEvent) => cellEvent.cellIndex))];
  const frames = Array.isArray(state.frames) ? state.frames : [];

  const updateCellEvent = (index, patch) => {
    onUpdate({
      cellEvents: state.cellEvents.map((cellEvent, cellIndex) => (
        cellIndex === index ? { ...cellEvent, ...patch } : cellEvent)),
    });
  };

  return (
    <div style={{ display: 'flex', gap: 12, maxHeight: 260, overflowY: 'auto' }}>
      <div style={{ width: 200, flexShrink: 0 }}>
        <span className="micro-label cyan">STATE {state.id}{isEntry ? ' · ENTRY' : ''}</span>
        <label style={{ display: 'block', fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Display name
          <input
            style={inputStyle}
            value={state.displayName}
            onChange={(event) => onUpdate({ displayName: event.target.value })}
          />
        </label>
        <label style={{ display: 'block', fontSize: 10, color: 'var(--t2d-text-muted)', marginTop: 4 }}>
          Sprite sheet (.sprsheet)
          <select
            style={inputStyle}
            value={state.sheetPath}
            onChange={(event) => onUpdate({ sheetPath: event.target.value })}
          >
            <option value="">— none —</option>
            {sheetKeys.map((key) => (
              <option key={key} value={key}>{key}</option>
            ))}
          </select>
        </label>
        <label style={{ display: 'block', fontSize: 10, color: 'var(--t2d-text-muted)', marginTop: 4 }}>
          Frames (empty = all cells)
          <input
            style={inputStyle}
            value={frames.join(',')}
            placeholder="e.g. 0,1,2"
            onChange={(event) => onUpdate({ frames: parseFrameList(event.target.value) })}
          />
        </label>
        <div style={{ display: 'flex', gap: 6, marginTop: 4 }}>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Fps
            <input
              style={inputStyle}
              type="number"
              value={state.fps ?? ''}
              placeholder="default"
              onChange={(event) => onUpdate({ fps: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Loop
            <select
              style={inputStyle}
              value={state.loop === null || state.loop === undefined ? '' : String(state.loop)}
              onChange={(event) => onUpdate({
                loop: event.target.value === '' ? null : event.target.value === 'true',
              })}
            >
              <option value="">default</option>
              <option value="true">on</option>
              <option value="false">off</option>
            </select>
          </label>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Speed
            <input
              style={inputStyle}
              type="number"
              step="0.1"
              value={state.speed ?? ''}
              placeholder="1"
              onChange={(event) => onUpdate({ speed: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
        </div>
        <label style={{ display: 'flex', gap: 6, alignItems: 'center', marginTop: 6, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          <input
            type="checkbox"
            checked={state.exposeCellPorts}
            onChange={(event) => onUpdate({ exposeCellPorts: event.target.checked })}
          />
          Expose cell ports (typed event outputs)
        </label>
        {state.exposeCellPorts && (
          <p className="muted" style={{ fontSize: 10, marginTop: 2 }}>
            {eventCells.length > 0
              ? `Exposing ${eventCells.length} event cell${eventCells.length === 1 ? '' : 's'} as typed port${eventCells.length === 1 ? '' : 's'} on the node.`
              : 'No cell events yet — add a cell event below and its cell appears as a typed output port on the node.'}
          </p>
        )}
        <div className="tool-buttons" style={{ flexWrap: 'wrap', marginTop: 6 }}>
          <button type="button" onClick={onSetEntry} disabled={isEntry}>Set as entry</button>
          <button type="button" onClick={onDelete}>Delete state</button>
        </div>
      </div>

      <div style={{ flex: 1, minWidth: 0 }}>
        <span className="micro-label cyan">CELL EVENTS</span>
        <FilmStrip
          detail={detail}
          frames={frames}
          eventCells={eventCells}
          selectedCell={selectedCell}
          onSelectCell={onSelectCell}
        />
        <p className="muted" style={{ fontSize: 10, margin: '4px 0' }}>
          {selectedCell >= 0
            ? `Cell ${selectedCell} selected — this list is the source of truth for cell events.`
            : 'Click a cell above to select it, then add its GameEvent.'}
        </p>
        {(state.cellEvents || []).map((cellEvent, index) => (
          <div key={`${cellEvent.cellIndex}-${index}`} className="tool-buttons" style={{ flexWrap: 'wrap', gap: 4 }}>
            <label style={{ width: 56, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Cell
              <input
                style={inputStyle}
                type="number"
                min={0}
                value={cellEvent.cellIndex}
                onChange={(event) => updateCellEvent(index, { cellIndex: Math.max(0, Math.floor(finiteNumber(event.target.value, 0))) })}
              />
            </label>
            <label style={{ flex: 1, minWidth: 150, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Target entity Guid (empty = self)
              <input
                style={inputStyle}
                value={cellEvent.targetGameObjectId || ''}
                onChange={(event) => updateCellEvent(index, { targetGameObjectId: event.target.value })}
              />
            </label>
            <label style={{ flex: 1, minWidth: 150, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Component type
              <select
                style={inputStyle}
                value={cellEvent.targetComponentTypeName || ''}
                onChange={(event) => updateCellEvent(index, { targetComponentTypeName: event.target.value })}
              >
                <option value="">— component —</option>
                {componentTypes.map((type) => (
                  <option key={type.fullName} value={type.fullName}>{type.fullName}</option>
                ))}
              </select>
            </label>
            <label style={{ flex: 1, minWidth: 110, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Method
              <input
                style={inputStyle}
                value={cellEvent.methodName || ''}
                onChange={(event) => updateCellEvent(index, { methodName: event.target.value })}
              />
            </label>
            <button
              type="button"
              onClick={() => onUpdate({ cellEvents: state.cellEvents.filter((_, cellIndex) => cellIndex !== index) })}
            >
              ✕
            </button>
          </div>
        ))}
        <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
          <button
            type="button"
            disabled={selectedCell < 0}
            onClick={() => onUpdate({
              cellEvents: [...(state.cellEvents || []), {
                cellIndex: selectedCell,
                targetGameObjectId: '',
                targetComponentTypeName: '',
                methodName: '',
              }],
            })}
          >
            Add cell event{selectedCell >= 0 ? ` (cell ${selectedCell})` : ''}
          </button>
        </div>
      </div>
    </div>
  );
}

function TransitionInspector({
  transition, fromState, toState, componentTypes, propertySchemas, onUpdate, onDelete,
}) {
  const updateCondition = (index, patch) => {
    onUpdate({
      conditions: transition.conditions.map((condition, conditionIndex) => (
        conditionIndex === index ? { ...condition, ...patch } : condition)),
    });
  };

  const addCondition = () => {
    onUpdate({
      conditions: [...(transition.conditions || []), {
        componentType: '',
        propertyName: '',
        operator: '==',
        value: '',
      }],
    });
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 6, maxHeight: 260, overflowY: 'auto' }}>
      <span className="micro-label cyan">
        TRANSITION {fromState?.id || transition.fromStateId || 'Any state'} → {toState?.id || transition.toStateId}
      </span>
      <div className="tool-buttons" style={{ flexWrap: 'wrap' }}>
        <label style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Trigger name
          <input
            style={{ ...inputStyle, width: 140 }}
            value={transition.trigger}
            placeholder="e.g. Attack"
            onChange={(event) => onUpdate({ trigger: event.target.value })}
          />
        </label>
        <label style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Exit time (0–1 of the animation)
          <input
            style={{ ...inputStyle, width: 70 }}
            type="number"
            min={0}
            max={1}
            step="0.05"
            value={transition.exitTimeFraction}
            onChange={(event) => onUpdate({ exitTimeFraction: finiteNumber(event.target.value, 1) })}
          />
        </label>
        <label style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Timer (s, overrides exit time)
          <input
            style={{ ...inputStyle, width: 70 }}
            type="number"
            min={0}
            step="0.1"
            value={transition.timerSeconds ?? ''}
            placeholder="—"
            onChange={(event) => onUpdate({ timerSeconds: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
          />
        </label>
        <label style={{ fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Priority
          <input
            style={{ ...inputStyle, width: 60 }}
            type="number"
            value={transition.priority}
            onChange={(event) => onUpdate({ priority: Math.round(finiteNumber(event.target.value, 0)) })}
          />
        </label>
        <button type="button" onClick={onDelete}>Delete transition</button>
      </div>

      <span className="micro-label cyan">CONDITIONS</span>
      {(transition.conditions || []).map((condition, index) => {
        const schema = propertySchemas[condition.componentType];
        const properties = (schema?.fields || []).filter((field) => CONDITION_KINDS.has(field.kind));
        const field = properties.find((candidate) => candidate.name === condition.propertyName);
        return (
          <div key={index} className="tool-buttons" style={{ flexWrap: 'wrap', gap: 4 }}>
            <label style={{ flex: 1, minWidth: 170, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Component type
              <select
                style={inputStyle}
                value={condition.componentType}
                onChange={(event) => updateCondition(index, { componentType: event.target.value, propertyName: '', value: '' })}
              >
                <option value="">— component —</option>
                {componentTypes.map((type) => (
                  <option key={type.fullName} value={type.fullName}>{type.fullName}</option>
                ))}
              </select>
            </label>
            <label style={{ flex: 1, minWidth: 140, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Property
              <select
                style={inputStyle}
                value={condition.propertyName}
                onChange={(event) => updateCondition(index, { propertyName: event.target.value, value: '' })}
              >
                <option value="">— property —</option>
                {properties.map((candidate) => (
                  <option key={candidate.name} value={candidate.name}>
                    {candidate.displayName || candidate.name} ({candidate.kind})
                  </option>
                ))}
              </select>
            </label>
            <label style={{ width: 84, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Operator
              <select
                style={inputStyle}
                value={condition.operator || '=='}
                onChange={(event) => updateCondition(index, { operator: event.target.value })}
              >
                {OPERATORS.map((operator) => (
                  <option key={operator} value={operator}>{operator}</option>
                ))}
              </select>
            </label>
            <label style={{ width: 100, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
              Value
              {field?.kind === 'boolean' ? (
                <select
                  style={inputStyle}
                  value={condition.value}
                  onChange={(event) => updateCondition(index, { value: event.target.value })}
                >
                  <option value="">—</option>
                  <option value="true">true</option>
                  <option value="false">false</option>
                </select>
              ) : field?.kind === 'enum' && field.allowedValues ? (
                <select
                  style={inputStyle}
                  value={condition.value}
                  onChange={(event) => updateCondition(index, { value: event.target.value })}
                >
                  <option value="">—</option>
                  {field.allowedValues.map((allowed) => (
                    <option key={allowed} value={allowed}>{allowed}</option>
                  ))}
                </select>
              ) : (
                <input
                  style={inputStyle}
                  value={condition.value}
                  onChange={(event) => updateCondition(index, { value: event.target.value })}
                />
              )}
            </label>
            <button
              type="button"
              onClick={() => onUpdate({ conditions: transition.conditions.filter((_, conditionIndex) => conditionIndex !== index) })}
            >
              ✕
            </button>
          </div>
        );
      })}
      <div className="tool-buttons">
        <button type="button" onClick={addCondition}>Add condition</button>
      </div>
    </div>
  );
}
