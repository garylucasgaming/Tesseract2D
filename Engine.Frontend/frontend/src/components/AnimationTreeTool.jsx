import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import GraphMinimap from './GraphMinimap.jsx';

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
// Grabbing an EXISTING transition within this screen distance of one of its
// endpoints picks it up into a pending wire (re-wire / sever drag) instead of
// click-selecting it — middle-of-the-wire presses keep the select gesture.
const EDGE_ENDPOINT_GRAB = 26;
// A stationary press-release on a grabbed transition endpoint must not sever:
// the empty-space drop only counts once the drag has travelled past this
// screen-space slop (same rule as SceneGraphTool's NODE_CLICK_SLOP_PX).
const EDGE_CLICK_SLOP_PX = 4;
const ROW_SLACK = 8;
const ZOOM_MIN = 0.4;
const ZOOM_MAX = 2.5;
const DEFAULT_FPS = 8;

// The Any State is a real node (draggable, persisted X/Y) rather than a
// computed anchor; any-state edges still serialize as transitions with an
// empty from-state. Its node id is editor-local — edges never store it.
const ANY_STATE_NODE = 'anyState';
const ANY_STATE_WIDTH = 120;
const ANY_STATE_HEIGHT = 48;

const FLOW_COLOR = 'var(--neon-cyan)';
const EVENT_COLOR = 'var(--neon-magenta)';
const ERROR_COLOR = 'var(--danger-text)';
const WARNING_COLOR = 'var(--neon-amber)';
const FRAME_COLOR = 'var(--neon-amber)';
const ENTRY_COLOR = 'var(--neon-green)';
// Binding edges (animation → state) are dashed purple so they never read as
// state-to-state transitions, which are solid cyan.
const BINDING_COLOR = 'var(--neon-purple)';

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

// Ports are derived live from the node itself (the descriptor's flow ports),
// matching what AnimTreeToolService computes when the document is
// saved/reopened. Cell-event ports live on animation nodes only.
function statePorts(state, descriptor) {
  const inputs = (descriptor?.inputs?.length
    ? descriptor.inputs
    : [{ id: 'in', name: 'In', type: 'flow' }]
  ).map((port) => ({ id: port.id, name: port.name, type: port.type, required: Boolean(port.required) }));
  const outputs = (descriptor?.outputs?.length
    ? descriptor.outputs
    : [{ id: 'out', name: 'Out', type: 'flow' }]
  ).map((port) => ({ id: port.id, name: port.name, type: port.type }));
  return { inputs, outputs };
}

// Animation nodes bind into states through their single flow in port: a
// state's out port connects to the animation's in port (the binding reads
// "this state tells that animation to play"); the reverse drag works too.
// When ExposeCellPorts is on, each event-bearing cell adds a typed event
// output port — the same ports AnimTreeToolService derives for the node.
function animationPorts(animation, descriptor) {
  const inputs = (descriptor?.inputs?.length
    ? descriptor.inputs
    : [{ id: 'in', name: 'In', type: 'flow' }]
  ).map((port) => ({ id: port.id, name: port.name, type: port.type, required: Boolean(port.required) }));
  const outputs = (Array.isArray(descriptor?.outputs)
    ? descriptor.outputs
    : []
  ).map((port) => ({ id: port.id, name: port.name, type: port.type }));
  if (animation.exposeCellPorts) {
    const seen = new Set();
    (animation.cellEvents || []).forEach((cellEvent) => {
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

// States are compact machine nodes: header, ports and one readout line with
// the bound animation's name.
function stateNodeHeight(state, ports) {
  const rows = Math.max(ports.inputs.length, ports.outputs.length, 1);
  return HEADER_HEIGHT + rows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD + READOUT_HEIGHT;
}

// Animation nodes carry the film-strip preview (moved off the state node when
// clips became their own node type).
function animationNodeHeight(animation, ports) {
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
// recomputed per paint — the backend only serves the sheet texture. Runs on
// the ANIMATION's defaults now; a state's overrides feed through at runtime,
// not in the clip preview.
function stepFrame(tick, animation, detail) {
  const frames = Array.isArray(animation.frames) && animation.frames.length > 0 ? animation.frames : null;
  const sheetCells = Math.max(1, (detail?.columns || 0) * (detail?.rows || 0));
  const frameCount = frames ? frames.length : sheetCells;
  const fps = Math.max(0.1, finiteNumber(animation.fps, DEFAULT_FPS)) * Math.max(0, finiteNumber(animation.speed, 1));
  const elapsedFrames = Math.floor((tick * TICK_MS * fps) / 1000);
  const playing = animation.loop === false ? Math.min(elapsedFrames, frameCount - 1) : elapsedFrames % frameCount;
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

function nextAnimationId(animations) {
  const ids = new Set(animations.map((animation) => animation.id));
  let index = 1;
  while (ids.has(`animation${index}`)) index += 1;
  return `animation${index}`;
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
  const [selectedAnimation, setSelectedAnimation] = useState('');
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
  const animationDescriptor = descriptorByType.get('anim.animation') || null;

  const portsByNode = useMemo(() => {
    const map = new Map();
    (edit?.states || []).forEach((state) => {
      map.set(state.id, statePorts(state, stateDescriptor));
    });
    (edit?.animations || []).forEach((animation) => {
      map.set(animation.id, animationPorts(animation, animationDescriptor));
    });
    return map;
  }, [edit, stateDescriptor, animationDescriptor]);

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
  // animated animation-node previews and the inspector film strip.
  const sheetSignature = useMemo(
    () => [...new Set((edit?.animations || []).map((animation) => animation.sheetPath).filter(Boolean))].sort().join('|'),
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
  // `includeReadOnly` is the condition-picker mode: get-only properties like
  // StateComponent.CurrentState (the runtime condition getter reads them, the
  // Inspector itself keeps hiding them) become selectable sources.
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
    Promise.all(typeNames.map((typeName) => sendCommand('property.describe', { typeName, includeReadOnly: true })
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
        // Null until the Any State node has a persisted position — older trees
        // keep the computed anchor until the node is dragged.
        anyState: { x: tree?.anyStateX ?? null, y: tree?.anyStateY ?? null },
        animations: (tree?.animations || []).map((animation) => ({
          id: animation.id,
          sheetPath: animation.sheetPath || '',
          frames: Array.isArray(animation.frames) ? [...animation.frames] : [],
          fps: animation.fps ?? null,
          loop: animation.loop ?? null,
          speed: animation.speed ?? null,
          cellEvents: (animation.cellEvents || []).map((cellEvent) => ({ ...cellEvent })),
          x: finiteNumber(animation.x, 0),
          y: finiteNumber(animation.y, 0),
          exposeCellPorts: Boolean(animation.exposeCellPorts),
        })),
        states: (tree?.states || []).map((state) => ({
          id: state.id,
          displayName: state.displayName || '',
          animationId: state.animationId || '',
          fps: state.fps ?? null,
          loop: state.loop ?? null,
          speed: state.speed ?? null,
          x: finiteNumber(state.x, 0),
          y: finiteNumber(state.y, 0),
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
      setSelectedAnimation('');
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
    setSelectedAnimation('');
    setSelectedEdge(-1);
    setSelectedCell(-1);
    setIssues([]);
    // New trees start with an Any State node, one starter animation clip and
    // one starter state pre-bound to it — a fresh tree plays with zero extra
    // authoring beyond picking a sheet on the animation. Entry stays
    // implicit: select the state and press "Set as entry".
    const starterAnimationId = nextAnimationId([]);
    setEdit({
      name: 'NewAnimTree',
      entryStateId: '',
      anyState: { x: 0, y: 0 },
      animations: [{
        id: starterAnimationId,
        sheetPath: '',
        frames: [],
        // Concrete defaults matching AnimationComponent's own defaults
        // (Engine\ECS\Components\AnimationComponent.cs:17-19) so the clip
        // plays immediately in the node preview and at runtime.
        fps: DEFAULT_FPS,
        loop: true,
        speed: 1,
        cellEvents: [],
        x: -260,
        y: 0,
        exposeCellPorts: false,
      }],
      states: [{
        id: nextStateId([]),
        displayName: '',
        animationId: starterAnimationId,
        fps: null,
        loop: null,
        speed: null,
        x: 240,
        y: 0,
      }],
      transitions: [],
    });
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
        anyStateX: edit.anyState?.x ?? null,
        anyStateY: edit.anyState?.y ?? null,
        animations: edit.animations.map((animation) => ({
          id: animation.id,
          sheetPath: animation.sheetPath,
          frames: animation.frames,
          fps: animation.fps,
          loop: animation.loop,
          speed: animation.speed,
          cellEvents: (animation.cellEvents || []).map((cellEvent) => ({
            cellIndex: cellEvent.cellIndex,
            targetGameObjectId: cellEvent.targetGameObjectId || '',
            targetComponentTypeName: cellEvent.targetComponentTypeName || '',
            methodName: cellEvent.methodName || '',
          })),
          x: animation.x,
          y: animation.y,
          exposeCellPorts: animation.exposeCellPorts,
        })),
        states: edit.states.map((state) => ({
          id: state.id,
          displayName: state.displayName,
          animationId: state.animationId,
          fps: state.fps,
          loop: state.loop,
          speed: state.speed,
          x: state.x,
          y: state.y,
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
      setSelectedAnimation('');
      setSelectedEdge(-1);
      return {
        ...current,
        states: [...current.states, {
          id,
          displayName: '',
          // Unbound until a binding edge is dragged from an animation node;
          // the validation surfaces it as a warning.
          animationId: '',
          // Playback values come from the bound animation; overrides stay
          // null until authored.
          fps: null,
          loop: null,
          speed: null,
          x: Math.round(world.x * 10) / 10,
          y: Math.round(world.y * 10) / 10,
        }],
      };
    });
  }, [view, canvasSize]);

  const addAnimation = useCallback(() => {
    setEdit((current) => {
      if (!current) return current;
      const world = screenToWorld({ x: canvasSize.width / 2, y: canvasSize.height / 2 }, view);
      const id = nextAnimationId(current.animations || []);
      setSelectedAnimation(id);
      setSelectedState('');
      setSelectedEdge(-1);
      return {
        ...current,
        animations: [...(current.animations || []), {
          id,
          sheetPath: '',
          frames: [],
          // Concrete defaults matching AnimationComponent's own defaults
          // (Engine\ECS\Components\AnimationComponent.cs:17-19) so new clips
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

  const updateAnimation = useCallback((animationId, patch) => {
    setEdit((current) => (!current ? current : {
      ...current,
      animations: (current.animations || []).map((animation) => (
        animation.id === animationId ? { ...animation, ...patch } : animation)),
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
      if (selectedAnimation) {
        setSelectedAnimation('');
        // Deleting a clip clears the bindings of the states that played it —
        // a dangling animationId would only surface as a validation error.
        return {
          ...current,
          animations: (current.animations || []).filter((animation) => animation.id !== selectedAnimation),
          states: current.states.map((state) => (
            state.animationId === selectedAnimation ? { ...state, animationId: '' } : state)),
        };
      }
      return current;
    });
  }, [edit, selectedState, selectedAnimation, selectedEdge]);

  // Severing a transition removes it from the in-memory document — the same
  // write the Delete key / inspector "Delete transition" button uses. There is
  // no undo stack in this tool (edits live until the explicit Save), so the
  // status line is the feedback channel.
  const severTransition = useCallback((index) => {
    setEdit((current) => {
      if (!current || index < 0 || index >= current.transitions.length) return current;
      return {
        ...current,
        transitions: current.transitions.filter((_, transitionIndex) => transitionIndex !== index),
      };
    });
    setSelectedEdge(-1); // edge identity is the array index — it just shifted
    setStatus('Transition severed — Save to persist.');
  }, []);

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

  // The Any State node's position: the persisted canvas position when the
  // tree carries one, else the computed anchor to the left of the leftmost
  // state node (older trees have no position; this keeps their rendering).
  // Declared before minimapPositions, whose deps array evaluates during
  // render — a later const here would be a TDZ ReferenceError (the same
  // ordering constraint SceneGraphTool documents at its deps-array comment).
  const anyStateAnchor = useMemo(() => {
    if (edit?.anyState && edit.anyState.x != null && edit.anyState.y != null) {
      return { x: edit.anyState.x, y: edit.anyState.y };
    }
    const states = edit?.states || [];
    if (!states.length) return { x: 0, y: 0 };
    const minX = Math.min(...states.map((state) => state.x));
    const minY = Math.min(...states.map((state) => state.y));
    // The node's top-left is offset so its out port lands on the old
    // point-anchor — pre-node trees keep their edge geometry.
    return { x: minX - 90 - ANY_STATE_WIDTH, y: minY + HEADER_HEIGHT + 40 - ANY_STATE_HEIGHT / 2 };
  }, [edit]);

  // Minimap state: node rects for the shared GraphMinimap overlay plus a
  // recenter callback for its click/drag navigation. Entry state dots
  // highlight; animation nodes pick their own color.
  const minimapPositions = useMemo(() => {
    const rects = new Map();
    // The Any State node navigates like a state on the minimap.
    rects.set(ANY_STATE_NODE, {
      x: anyStateAnchor.x,
      y: anyStateAnchor.y,
      width: ANY_STATE_WIDTH,
      height: ANY_STATE_HEIGHT,
    });
    for (const state of edit?.states || []) {
      rects.set(state.id, {
        x: state.x,
        y: state.y,
        width: NODE_WIDTH,
        height: stateNodeHeight(state, portsByNode.get(state.id) || { inputs: [], outputs: [] }),
      });
    }
    for (const animation of edit?.animations || []) {
      rects.set(animation.id, {
        x: animation.x,
        y: animation.y,
        width: NODE_WIDTH,
        height: animationNodeHeight(animation, portsByNode.get(animation.id) || { inputs: [], outputs: [] }),
      });
    }
    return rects;
  }, [edit, portsByNode, anyStateAnchor]);

  const centerViewOn = useCallback((worldX, worldY) => {
    setView((current) => ({
      zoom: current.zoom,
      x: worldX - canvasSize.width / 2 / current.zoom,
      y: worldY - canvasSize.height / 2 / current.zoom,
    }));
  }, [canvasSize.width, canvasSize.height]);

  const stateById = useMemo(
    () => new Map((edit?.states || []).map((state) => [state.id, state])),
    [edit]);

  const animationById = useMemo(
    () => new Map((edit?.animations || []).map((animation) => [animation.id, animation])),
    [edit]);

  const minimapDotColor = useCallback((nodeId) => {
    if (nodeId === ANY_STATE_NODE) return ENTRY_COLOR;
    const state = stateById.get(nodeId);
    if (state) return edit?.entryStateId === state.id ? ENTRY_COLOR : FLOW_COLOR;
    return animationById.has(nodeId) ? EVENT_COLOR : undefined;
  }, [stateById, animationById, edit]);

  const onBackgroundPointerDown = useCallback((event) => {
    if (event.button !== 0 && event.button !== 1) return;
    setSelectedState('');
    setSelectedAnimation('');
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
      if (dragNode.id === ANY_STATE_NODE) {
        setEdit((current) => (!current ? current : {
          ...current,
          anyState: {
            x: Math.round((point.x - dragNode.offsetX / view.zoom) * 10) / 10,
            y: Math.round((point.y - dragNode.offsetY / view.zoom) * 10) / 10,
          },
        }));
        return;
      }
      if (dragNode.kind === 'animation') {
        setEdit((current) => (!current ? current : {
          ...current,
          animations: (current.animations || []).map((animation) => (animation.id === dragNode.id
            ? {
              ...animation,
              x: Math.round((point.x - dragNode.offsetX / view.zoom) * 10) / 10,
              y: Math.round((point.y - dragNode.offsetY / view.zoom) * 10) / 10,
            }
            : animation)),
        }));
        return;
      }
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
    setSelectedAnimation('');
    setSelectedEdge(-1);
    const point = svgWorldPoint(event);
    if (!point) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragNode({
      id: state.id,
      kind: 'state',
      offsetX: (point.x - state.x) * view.zoom,
      offsetY: (point.y - state.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  // Animation nodes drag exactly like states (their own document list); the
  // inspector selection follows so the clip is editable after the drag.
  const startAnimationDrag = useCallback((animation, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedAnimation(animation.id);
    setSelectedState('');
    setSelectedEdge(-1);
    const point = svgWorldPoint(event);
    if (!point) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragNode({
      id: animation.id,
      kind: 'animation',
      offsetX: (point.x - animation.x) * view.zoom,
      offsetY: (point.y - animation.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  // The Any State node drags like a state but stores its position on the
  // tree document (edit.anyState) instead of a state record; it has no
  // inspector, so nothing is selected — the drag is the whole gesture.
  const startAnyStateDrag = useCallback((node, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedState('');
    setSelectedEdge(-1);
    const point = svgWorldPoint(event);
    if (!point) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    setDragNode({
      id: ANY_STATE_NODE,
      offsetX: (point.x - node.x) * view.zoom,
      offsetY: (point.y - node.y) * view.zoom,
    });
  }, [svgWorldPoint, view]);

  const startConnect = useCallback((node, port, direction, event, options) => {
    // A link whose endpoints are a state and an animation node authors a
    // BINDING edge (it sets the state's AnimationId) instead of a transition;
    // finishConnect resolves that from the dropped endpoint, so both drag
    // directions work: state.out → animation.in (or the reverse).
    const isAnimationNode = Boolean(options?.animation);
    // Alt+click a wired flow port severs its connection(s) immediately —
    // Unreal/Blueprint muscle memory (SceneGraphTool parity). On an animation
    // node it unbinds every state playing that clip; on state ports it severs
    // transitions. Cell event ports are visual only (nothing links to them),
    // so they are a no-op.
    if (event.button === 0 && event.altKey) {
      event.preventDefault();
      event.stopPropagation();
      if (!isFlowPort(port)) return;
      if (isAnimationNode) {
        const bound = (edit?.states || []).filter((state) => state.animationId === node.id).length;
        if (bound === 0) {
          setStatus('No state is bound to that animation.');
          return;
        }
        setEdit((current) => (!current ? current : {
          ...current,
          states: current.states.map((state) => (
            state.animationId === node.id ? { ...state, animationId: '' } : state)),
        }));
        setStatus(`Unbound ${bound} state${bound === 1 ? '' : 's'} — Save to persist.`);
        return;
      }
      const side = direction === 'input' ? 'toStateId' : 'fromStateId';
      // Count synchronously from the current document: the setEdit updater
      // runs at commit time, so a counter mutated inside it is too late here.
      const removed = (edit?.transitions || [])
        .filter((transition) => transition[side] === node.id).length;
      if (removed === 0) {
        setStatus('No transition connected on that port.');
        return;
      }
      setEdit((current) => (!current ? current : {
        ...current,
        transitions: current.transitions.filter((transition) => transition[side] !== node.id),
      }));
      setSelectedEdge(-1);
      setStatus(`Severed ${removed} transition${removed === 1 ? '' : 's'} — Save to persist.`);
      return;
    }
    event.preventDefault();
    event.stopPropagation();
    setSelectedEdge(-1);
    if (isAnimationNode) {
      setSelectedAnimation(node.id);
      setSelectedState('');
    } else {
      setSelectedState(node.id);
      setSelectedAnimation('');
    }
    const screen = svgScreenPoint(event);
    event.currentTarget.setPointerCapture(event.pointerId);
    setConnect({
      fromNode: node.id,
      fromPort: port.id,
      fromDirection: direction,
      fromType: port.type,
      cursorScreen: screen,
      overPort: null,
    });
  }, [svgScreenPoint, edit]);

  // Grabbing an existing transition at one of its endpoints: the edge follows
  // the cursor as a pending wire drawn from its FIXED endpoint (SceneGraphTool
  // re-wire parity). The connect drag is reused wholesale — overPort magnet
  // hit-testing and finishConnect's direction normalization both work
  // unchanged — with rewireIndex marking it as a re-wire instead of a fresh
  // link. Resolution happens in onPointerUp: compatible port → the transition
  // is re-targeted, empty space → severed, stationary press-release → no-op.
  const startRewire = useCallback((transition, index, end, event) => {
    event.preventDefault();
    event.stopPropagation();
    setSelectedEdge(-1);
    const screen = svgScreenPoint(event);
    event.currentTarget.setPointerCapture(event.pointerId);
    setConnect({
      rewireIndex: index,
      // Fixed side: grabbed 'from' (out) end → wire runs from the target's
      // 'in' port; grabbed 'to' (in) end → wire runs from the source's 'out'
      // port. For an any-state edge (fromStateId '') the fixed 'out' end is
      // the Any State node's out port (see the pending-wire rendering).
      fromNode: end === 'from' ? transition.toStateId : transition.fromStateId,
      fromPort: end === 'from' ? 'in' : 'out',
      fromDirection: end === 'from' ? 'input' : 'output',
      fromType: 'flow',
      cursorScreen: screen,
      overPort: null,
      // Screen-space grab origin: a stationary press-release must not sever —
      // the empty-space drop only counts past EDGE_CLICK_SLOP_PX of travel.
      grabX: event.clientX,
      grabY: event.clientY,
    });
  }, [svgScreenPoint]);

  // While a link is pending, every port hit-test feeds overPort; pointerup
  // over a compatible opposite-direction port creates the transition, or the
  // animation binding when one endpoint is an animation node (resolved in
  // finishConnect). Animation→animation pairs are excluded — a binding always
  // has a state on one side.
  const pendingTargets = useMemo(() => {
    if (!connect || !edit) return [];
    const candidates = [...edit.states.map((state) => ({ node: state, ports: portsByNode.get(state.id) || { inputs: [], outputs: [] } })),
      ...(edit.animations || []).map((animation) => ({ node: animation, ports: portsByNode.get(animation.id) || { inputs: [], outputs: [] } }))];
    return candidates.flatMap(({ node, ports }) => [
      ...ports.inputs.map((port) => ({ node, port, direction: 'input' })),
      ...ports.outputs.map((port) => ({ node, port, direction: 'output' })),
    ]).filter((target) => {
      if (target.node.id === connect.fromNode) return false;
      // No animation→animation links: bindings pair an animation with a state.
      if (animationById.has(connect.fromNode) && animationById.has(target.node.id)) return false;
      if (target.direction === connect.fromDirection) return false;
      const [fromType, toType] = connect.fromDirection === 'output'
        ? [connect.fromType, target.port.type]
        : [target.port.type, connect.fromType];
      return portTypesCompatible(fromType, toType);
    });
  }, [connect, edit, portsByNode, animationById]);

  useEffect(() => {
    if (!connect || !connect.cursorScreen) return;
    const world = screenToWorld(connect.cursorScreen, view);
    let best = null;
    let bestScore = Infinity;
    for (const target of pendingTargets) {
      const node = target.node;
      const position = portPosition(
        portsByNode.get(node.id), node.id, target.port.id, target.direction, node.x, node.y);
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
  }, [connect?.cursorScreen?.x, connect?.cursorScreen?.y, view, pendingTargets, portsByNode]);

  // Transitions are state-to-state: dropping a compatible flow link replaces
  // any existing transition between the same pair (the edge inspector edits
  // trigger/conditions/priority). When either endpoint is an animation node
  // the link is a BINDING instead: it sets the state's AnimationId (no
  // pair-duplicate rule — one animation per state, the last drop wins). Both
  // drag directions land here: state.out → animation.in, or the animation's
  // in port dragged back onto a state. A re-wired transition dropped on an
  // animation is refused (transitions connect states only), as is the Any
  // State node — it is a transition source, not a state that plays clips.
  // A grabbed transition released over a compatible port is RE-TARGETED
  // instead of created (fromStateId/toStateId rewritten, trigger/conditions
  // kept — the animtree.save write path serializes arbitrary endpoints), but
  // the one-transition-per-pair rule still holds: a drop landing on an
  // existing pair is refused with a status note, never silently merged.
  const finishConnect = useCallback(() => {
    setConnect((current) => {
      if (!current || !current.overPort) return null;
      const fromNode = current.fromDirection === 'output' ? current.fromNode : current.overPort.node;
      const toNode = current.fromDirection === 'output' ? current.overPort.node : current.fromNode;
      const rewireIndex = current.rewireIndex ?? null;
      const animationId = animationById.has(fromNode) ? fromNode
        : animationById.has(toNode) ? toNode : null;
      if (animationId != null) {
        const stateId = animationId === fromNode ? toNode : fromNode;
        if (rewireIndex != null) {
          setStatus('Transitions connect states only — an animation is bound by dragging a state onto it.');
          return null;
        }
        if (!stateId) {
          setStatus('The Any State node cannot play an animation — bind a real state instead.');
          return null;
        }
        setEdit((editCurrent) => {
          if (!editCurrent) return editCurrent;
          if (!editCurrent.states.some((state) => state.id === stateId)) return editCurrent;
          setStatus(`Bound animation ${animationId} → state ${stateId}`);
          return {
            ...editCurrent,
            states: editCurrent.states.map((state) => (
              state.id === stateId ? { ...state, animationId: animationId } : state)),
          };
        });
        return null;
      }
      setEdit((editCurrent) => {
        if (!editCurrent) return editCurrent;
        const duplicate = editCurrent.transitions.some((transition, index) =>
          index !== rewireIndex
          && transition.fromStateId === fromNode && transition.toStateId === toNode);
        if (rewireIndex != null) {
          if (duplicate) {
            setStatus('A transition already exists between those states — drop refused.');
            return editCurrent;
          }
          if (rewireIndex >= editCurrent.transitions.length) return editCurrent;
          setStatus(`Transition re-targeted: ${fromNode || 'any state'} → ${toNode}`);
          return {
            ...editCurrent,
            transitions: editCurrent.transitions.map((transition, index) => (
              index === rewireIndex
                ? { ...transition, fromStateId: fromNode, toStateId: toNode }
                : transition)),
          };
        }
        if (duplicate) return editCurrent;
        return {
          ...editCurrent,
          transitions: [...editCurrent.transitions, {
            fromStateId: fromNode,
            toStateId: toNode,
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
  }, [animationById]);

  const onPointerUp = useCallback((event) => {
    // Capture the pending connect before finishConnect clears it: a grabbed
    // transition (rewireIndex) released with no compatible port under the
    // cursor drops into empty space = sever, the same removal path the Delete
    // key uses. A fresh startConnect drag (no rewireIndex) still cancels
    // silently, and a stationary press-release (no travel) is a no-op, not an
    // accidental sever.
    const pending = connect;
    finishConnect();
    setPan(null);
    setDragNode(null);
    if (pending?.rewireIndex != null && !pending.overPort && event
      && Math.hypot(event.clientX - pending.grabX, event.clientY - pending.grabY)
      > EDGE_CLICK_SLOP_PX) {
      severTransition(pending.rewireIndex);
    }
  }, [connect, finishConnect, severTransition]);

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

  // Out port of the Any State node: where its any-state edges originate.
  const anyStatePort = useMemo(() => ({
    x: anyStateAnchor.x + ANY_STATE_WIDTH,
    y: anyStateAnchor.y + ANY_STATE_HEIGHT / 2,
  }), [anyStateAnchor]);

  const viewBox = `${view.x} ${view.y} ${canvasSize.width / view.zoom} ${canvasSize.height / view.zoom}`;

  const selectedStateModel = edit?.states.find((state) => state.id === selectedState) || null;
  const selectedAnimationModel = (edit?.animations || []).find((animation) => animation.id === selectedAnimation) || null;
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
        portsByNode.get(fromState.id), fromState.id, 'out', 'output', fromState.x, fromState.y)
      : anyStatePort;
    const to = portPosition(
      portsByNode.get(toState.id), toState.id, 'in', 'input', toState.x, toState.y);
    const isSelected = selectedEdge === index;
    // While this transition is grabbed at an endpoint its visible geometry
    // hides and the pending wire takes over; the hit band below stays mounted
    // so it keeps holding pointer capture for the drag.
    const rewiring = connect?.rewireIndex === index;
    const midX = (from.x + to.x) / 2;
    const midY = (from.y + to.y) / 2;
    return (
      <g key={`${transition.fromStateId}->${transition.toStateId}-${index}`}>
        {rewiring ? null : (
          <>
            <path
              d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
              fill="none"
              strokeWidth={isSelected ? 3 : 2}
              style={{ pointerEvents: 'none', stroke: isSelected ? 'var(--t2d-text-primary)' : FLOW_COLOR }}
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
          </>
        )}
        {/* Interaction band: click-select plus endpoint grab — a press within
            EDGE_ENDPOINT_GRAB of an endpoint picks the transition up into a
            pending wire instead of selecting it (an any-state edge only at its
            'in' end: the 'out' end is the virtual shared anchor). Alt+click
            near an endpoint severs it outright; middle-of-the-wire presses
            keep the select gesture. The band stays mounted while rewiring so
            pointer capture survives the visible geometry hiding; the drop
            resolves in onPointerUp: compatible port → retarget, empty space →
            sever, stationary press-release → no-op. */}
        <path
          d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
          fill="none"
          strokeWidth={12}
          stroke="transparent"
          style={{ pointerEvents: 'stroke', cursor: 'pointer' }}
          onPointerDown={(event) => {
            if (event.button !== 0 || connect) return; // a wire drag is already live
            const point = svgWorldPoint(event);
            if (!point) return;
            const grab = EDGE_ENDPOINT_GRAB / view.zoom;
            // Any-state edges: the 'from' endpoint is the shared anchor, not
            // this edge's own port, so it never grabs.
            const nearFrom = !isAnyState
              && Math.hypot(point.x - from.x, point.y - from.y) <= grab;
            const nearTo = Math.hypot(point.x - to.x, point.y - to.y) <= grab;
            if (event.altKey && (nearFrom || nearTo)) {
              event.preventDefault();
              event.stopPropagation();
              severTransition(index);
              return;
            }
            if (!nearFrom && !nearTo) {
              // Middle-of-the-wire press: the existing click-select gesture.
              event.preventDefault();
              event.stopPropagation();
              setSelectedEdge(index);
              setSelectedState('');
              setSelectedCell(-1);
              return;
            }
            startRewire(transition, index, nearFrom ? 'from' : 'to', event);
          }}
        />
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
            {nodeTypes.filter((descriptor) => descriptor.id === 'anim.animation').map((descriptor) => (
              <button
                key={descriptor.id}
                type="button"
                onClick={addAnimation}
                disabled={busy || !edit}
                title={descriptor.description}
              >
                {descriptor.displayName || 'Animation'}
              </button>
            ))}
          </div>
          <p className="muted" style={{ fontSize: 11 }}>
            Drag a State node's out port onto an Animation node's In port to bind it.
          </p>
          <p className="muted" style={{ fontSize: 11 }}>
            Entry is implicit: select a state and press “Set as entry”.
          </p>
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

              <GraphMinimap
                positions={minimapPositions}
                colorFor={minimapDotColor}
                canvasSize={canvasSize}
                view={view}
                onCenterOn={centerViewOn}
                label="Animation tree minimap"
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

                {edit.transitions.map(renderTransition)}

                {/* Binding edges: state → animation, authored by dragging a
                    state's out port onto an animation's in port (or dragging
                    the animation's in port back onto a state). Derived live
                    from the states' AnimationId (no stored edge list), dashed
                    purple so they never read as transitions. Alt+click severs
                    a binding by clearing the state's AnimationId. */}
                {(edit.states || []).map((state) => {
                  if (!state.animationId) return null;
                  const animation = animationById.get(state.animationId);
                  if (!animation) return null; // validation surfaces unknown bindings
                  const from = portPosition(
                    portsByNode.get(state.id), state.id, 'out', 'output', state.x, state.y);
                  const to = portPosition(
                    portsByNode.get(animation.id), animation.id, 'in', 'input', animation.x, animation.y);
                  const midX = (from.x + to.x) / 2;
                  const midY = (from.y + to.y) / 2;
                  return (
                    <g key={`binding-${state.id}`}>
                      <path
                        d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
                        fill="none"
                        strokeWidth={2}
                        strokeDasharray="6 4"
                        style={{ pointerEvents: 'none', stroke: BINDING_COLOR }}
                      />
                      <text
                        x={midX}
                        y={midY - 6}
                        textAnchor="middle"
                        fontSize={10}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                      >
                        bind
                      </text>
                      <path
                        d={`M ${from.x} ${from.y} C ${midX} ${from.y}, ${midX} ${to.y}, ${to.x} ${to.y}`}
                        fill="none"
                        strokeWidth={12}
                        stroke="transparent"
                        style={{ pointerEvents: 'stroke', cursor: 'pointer' }}
                        onPointerDown={(event) => {
                          if (event.button !== 0 || connect) return;
                          event.preventDefault();
                          event.stopPropagation();
                          if (event.altKey) {
                            updateState(state.id, { animationId: '' });
                            setStatus(`Unbound state ${state.id} — Save to persist.`);
                            return;
                          }
                          setSelectedState(state.id);
                          setSelectedAnimation('');
                          setSelectedEdge(-1);
                        }}
                      />
                    </g>
                  );
                })}

                {connect && connect.cursorScreen && (() => {
                  // A rewired any-state edge (grabbed at its 'in' end) has no
                  // fixed source state — the wire originates at the virtual
                  // shared anchor instead. A fresh startConnect drag always
                  // has a real node here (state, animation or the Any State).
                  const fromState = stateById.get(connect.fromNode)
                    || animationById.get(connect.fromNode);
                  const from = fromState
                    ? portPosition(
                      portsByNode.get(fromState.id), fromState.id,
                      connect.fromPort, connect.fromDirection, fromState.x, fromState.y)
                    : anyStatePort;
                  const overState = connect.overPort
                    ? stateById.get(connect.overPort.node)
                      || animationById.get(connect.overPort.node)
                    : null;
                  const over = overState
                    ? portPosition(
                      portsByNode.get(overState.id), overState.id,
                      connect.overPort.port, connect.overPort.direction, overState.x, overState.y)
                    : screenToWorld(connect.cursorScreen, view);
                  // A wire hovering an animation port is a binding (purple);
                  // hovering a state port stays flow-colored until the drop.
                  const overIsBinding = Boolean(
                    connect.overPort && animationById.get(connect.overPort.node));
                  return (
                    <line
                      x1={from.x}
                      y1={from.y}
                      x2={over.x}
                      y2={over.y}
                      strokeDasharray="5 4"
                      strokeWidth={2}
                      style={{ stroke: connect.overPort
                        ? (overIsBinding ? BINDING_COLOR : FLOW_COLOR)
                        : 'var(--t2d-text-muted)' }}
                    />
                  );
                })()}

                {/* The Any State node: always present (the entry-style implicit
                    node), draggable, with one flow out port — any-state edges
                    wire from it exactly like state out ports, via startConnect
                    with a synthetic empty-id state (empty from-state = any-state
                    transition in the runtime model). */}
                <g key={ANY_STATE_NODE}>
                  <rect
                    x={anyStateAnchor.x}
                    y={anyStateAnchor.y}
                    width={ANY_STATE_WIDTH}
                    height={ANY_STATE_HEIGHT}
                    rx={6}
                    strokeWidth={1}
                    style={{ cursor: 'grab', fill: 'var(--bg-panel)', stroke: ENTRY_COLOR }}
                    onPointerDown={(event) => startAnyStateDrag(anyStateAnchor, event)}
                  />
                  <text
                    x={anyStateAnchor.x + 10}
                    y={anyStateAnchor.y + 16}
                    fontSize={12}
                    style={{ pointerEvents: 'none', fill: ENTRY_COLOR }}
                  >
                    Any State
                  </text>
                  <circle
                    cx={anyStateAnchor.x + ANY_STATE_WIDTH}
                    cy={anyStateAnchor.y + ANY_STATE_HEIGHT / 2}
                    r={6}
                    style={{
                      cursor: 'crosshair',
                      fill: FLOW_COLOR,
                      stroke: 'var(--bg-input)',
                    }}
                    onPointerDown={(event) => startConnect({ id: '' }, { id: 'out', type: 'flow' }, 'output', event)}
                  />
                  <text
                    x={anyStateAnchor.x + ANY_STATE_WIDTH - 10}
                    y={anyStateAnchor.y + ANY_STATE_HEIGHT / 2 + 4}
                    textAnchor="end"
                    fontSize={10}
                    style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                  >
                    Out
                  </text>
                </g>

                {edit.states.map((state) => {
                  const ports = portsByNode.get(state.id) || { inputs: [], outputs: [] };
                  const isSelected = selectedState === state.id;
                  const isEntry = edit.entryStateId === state.id;
                  const boundAnimation = animationById.get(state.animationId);
                  const portRows = Math.max(ports.inputs.length, ports.outputs.length, 1);
                  const height = stateNodeHeight(state, ports);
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

                      {/* Readout: the bound animation (read-only — the binding
                          is authored by the dashed edge, not a field here). */}
                      <text
                        x={state.x + 10}
                        y={state.y + HEADER_HEIGHT + portRows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD + 12}
                        fontSize={9}
                        style={{ pointerEvents: 'none', fill: boundAnimation ? BINDING_COLOR : WARNING_COLOR }}
                      >
                        {boundAnimation ? `▶ ${boundAnimation.id}` : 'no animation bound'}
                      </text>
                    </g>
                  );
                })}

                {edit.animations.map((animation) => {
                  const ports = portsByNode.get(animation.id) || { inputs: [], outputs: [] };
                  const isSelected = selectedAnimation === animation.id;
                  const detail = sheetDetails[animation.sheetPath];
                  const frameIndex = stepFrame(tick, animation, detail);
                  const eventCells = [...new Set((animation.cellEvents || []).map((cellEvent) => cellEvent.cellIndex))];
                  const portRows = Math.max(ports.inputs.length, ports.outputs.length, 1);
                  const height = animationNodeHeight(animation, ports);
                  const previewTop = animation.y + HEADER_HEIGHT + portRows * PORT_ROW_HEIGHT + NODE_BOTTOM_PAD;
                  const previewWidth = NODE_WIDTH - PREVIEW_PAD * 2;
                  return (
                    <g key={animation.id}>
                      <rect
                        x={animation.x}
                        y={animation.y}
                        width={NODE_WIDTH}
                        height={height}
                        rx={6}
                        strokeWidth={isSelected ? 2 : 1}
                        style={{
                          cursor: 'grab',
                          fill: isSelected ? 'var(--bg-surface)' : 'var(--bg-panel)',
                          stroke: isSelected ? 'var(--neon-amber)' : 'var(--border-subtle)',
                        }}
                        onPointerDown={(event) => startAnimationDrag(animation, event)}
                      />
                      <text
                        x={animation.x + 10}
                        y={animation.y + 16}
                        fontSize={12}
                        style={{ pointerEvents: 'none', fill: EVENT_COLOR }}
                      >
                        {animation.id}
                      </text>
                      {ports.inputs.map((port, index) => (
                        <circle
                          key={`in-${port.id}`}
                          cx={animation.x}
                          cy={animation.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : EVENT_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(animation, port, 'input', event, { animation: true })}
                        />
                      ))}
                      {ports.outputs.map((port, index) => (
                        <circle
                          key={`out-${port.id}`}
                          cx={animation.x + NODE_WIDTH}
                          cy={animation.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2}
                          r={6}
                          style={{
                            cursor: 'crosshair',
                            fill: isFlowPort(port) ? FLOW_COLOR : EVENT_COLOR,
                            stroke: 'var(--bg-input)',
                          }}
                          onPointerDown={(event) => startConnect(animation, port, 'output', event, { animation: true })}
                        />
                      ))}
                      {ports.inputs.map((port, index) => (
                        <text
                          key={`in-label-${port.id}`}
                          x={animation.x + 10}
                          y={animation.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
                          fontSize={10}
                          style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                        >
                          {port.name || port.id}
                        </text>
                      ))}
                      {ports.outputs.map((port, index) => (
                        <text
                          key={`out-label-${port.id}`}
                          x={animation.x + NODE_WIDTH - 10}
                          y={animation.y + HEADER_HEIGHT + index * PORT_ROW_HEIGHT + PORT_ROW_HEIGHT / 2 + 4}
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
                        x={animation.x + PREVIEW_PAD}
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
                                {animation.sheetPath ? 'no preview' : 'no sheet'}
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
                        x={animation.x + PREVIEW_PAD}
                        y={previewTop + PREVIEW_HEIGHT + 12}
                        fontSize={9}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                      >
                        {(() => {
                          const frames = animation.frames.length > 0 ? animation.frames.length : 'all';
                          const fps = finiteNumber(animation.fps, DEFAULT_FPS);
                          const speed = finiteNumber(animation.speed, 1);
                          return `${frames} frames · ${fps} fps${speed !== 1 ? ` ×${speed}` : ''}${animation.loop === false ? '' : ' · loop'}${eventCells.length ? ` · ${eventCells.length} cell event(s)` : ''}`;
                        })()}
                      </text>
                      <text
                        x={animation.x + PREVIEW_PAD}
                        y={previewTop + PREVIEW_HEIGHT + 22}
                        fontSize={9}
                        style={{ pointerEvents: 'none', fill: 'var(--t2d-text-muted)' }}
                      >
                        {animation.sheetPath || 'no sheet bound'}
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
                  boundAnimation={animationById.get(selectedStateModel.animationId) || null}
                  isEntry={edit.entryStateId === selectedStateModel.id}
                  onUpdate={(patch) => updateState(selectedStateModel.id, patch)}
                  onSetEntry={() => setEntryState(selectedStateModel.id)}
                  onDelete={deleteSelected}
                />
              ) : selectedAnimationModel ? (
                <AnimationInspector
                  animation={selectedAnimationModel}
                  detail={sheetDetails[selectedAnimationModel.sheetPath]}
                  sheetKeys={sheetKeys}
                  componentTypes={componentTypes}
                  selectedCell={selectedCell}
                  onSelectCell={setSelectedCell}
                  onUpdate={(patch) => updateAnimation(selectedAnimationModel.id, patch)}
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
                  Select a state, an animation clip, or a transition to edit it — bindings
                  are authored by dragging a state's out port onto an animation's In port.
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
  state, boundAnimation, isEntry, onUpdate, onSetEntry, onDelete,
}) {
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
        <p style={{ fontSize: 10, color: boundAnimation ? BINDING_COLOR : WARNING_COLOR, margin: '6px 0 0' }}>
          {boundAnimation
            ? `Bound animation: ${boundAnimation.id}`
            : 'No animation bound — drag this state\u2019s out port onto an Animation node\u2019s In port.'}
        </p>
        <div style={{ display: 'flex', gap: 6, marginTop: 6 }}>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Fps override
            <input
              style={inputStyle}
              type="number"
              value={state.fps ?? ''}
              placeholder={boundAnimation?.fps != null ? String(boundAnimation.fps) : 'animation'}
              onChange={(event) => onUpdate({ fps: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Loop override
            <select
              style={inputStyle}
              value={state.loop === null || state.loop === undefined ? '' : String(state.loop)}
              onChange={(event) => onUpdate({
                loop: event.target.value === '' ? null : event.target.value === 'true',
              })}
            >
              <option value="">animation</option>
              <option value="true">on</option>
              <option value="false">off</option>
            </select>
          </label>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Speed override
            <input
              style={inputStyle}
              type="number"
              step="0.1"
              value={state.speed ?? ''}
              placeholder="animation"
              onChange={(event) => onUpdate({ speed: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
        </div>
        <p className="muted" style={{ fontSize: 10, marginTop: 4 }}>
          Empty fields play the bound animation's own values.
        </p>
        <div className="tool-buttons" style={{ flexWrap: 'wrap', marginTop: 6 }}>
          <button type="button" onClick={onSetEntry} disabled={isEntry}>Set as entry</button>
          <button type="button" onClick={onDelete}>Delete state</button>
        </div>
      </div>
    </div>
  );
}

// The animation clip inspector: the sheet picker, frame list, playback
// defaults, ExposeCellPorts toggle and the per-cell GameEvent editor (moved
// here from the state inspector when clips became their own node type).
function AnimationInspector({
  animation, detail, sheetKeys, componentTypes,
  selectedCell, onSelectCell, onUpdate, onDelete,
}) {
  const eventCells = [...new Set((animation.cellEvents || []).map((cellEvent) => cellEvent.cellIndex))];
  const frames = Array.isArray(animation.frames) ? animation.frames : [];

  const updateCellEvent = (index, patch) => {
    onUpdate({
      cellEvents: animation.cellEvents.map((cellEvent, cellIndex) => (
        cellIndex === index ? { ...cellEvent, ...patch } : cellEvent)),
    });
  };

  return (
    <div style={{ display: 'flex', gap: 12, maxHeight: 260, overflowY: 'auto' }}>
      <div style={{ width: 200, flexShrink: 0 }}>
        <span className="micro-label cyan">ANIMATION {animation.id}</span>
        <label style={{ display: 'block', fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          Sprite sheet (.sprsheet)
          <select
            style={inputStyle}
            value={animation.sheetPath}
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
              value={animation.fps ?? ''}
              placeholder="default"
              onChange={(event) => onUpdate({ fps: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
          <label style={{ flex: 1, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
            Loop
            <select
              style={inputStyle}
              value={animation.loop === null || animation.loop === undefined ? '' : String(animation.loop)}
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
              value={animation.speed ?? ''}
              placeholder="1"
              onChange={(event) => onUpdate({ speed: event.target.value === '' ? null : finiteNumber(event.target.value, null) })}
            />
          </label>
        </div>
        <label style={{ display: 'flex', gap: 6, alignItems: 'center', marginTop: 6, fontSize: 10, color: 'var(--t2d-text-muted)' }}>
          <input
            type="checkbox"
            checked={animation.exposeCellPorts}
            onChange={(event) => onUpdate({ exposeCellPorts: event.target.checked })}
          />
          Expose cell ports (typed event outputs)
        </label>
        {animation.exposeCellPorts && (
          <p className="muted" style={{ fontSize: 10, marginTop: 2 }}>
            {eventCells.length > 0
              ? `Exposing ${eventCells.length} event cell${eventCells.length === 1 ? '' : 's'} as typed port${eventCells.length === 1 ? '' : 's'} on the node.`
              : 'No cell events yet — add a cell event below and its cell appears as a typed output port on the node.'}
          </p>
        )}
        <div className="tool-buttons" style={{ flexWrap: 'wrap', marginTop: 6 }}>
          <button type="button" onClick={onDelete}>Delete animation</button>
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
        {(animation.cellEvents || []).map((cellEvent, index) => (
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
              onClick={() => onUpdate({ cellEvents: animation.cellEvents.filter((_, cellIndex) => cellIndex !== index) })}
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
              cellEvents: [...(animation.cellEvents || []), {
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
