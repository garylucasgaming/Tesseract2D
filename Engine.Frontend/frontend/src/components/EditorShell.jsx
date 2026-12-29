import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, sendMessage, subscribe, subscribeMessages } from '../bridge.js';
import { applyThemeFx, applyThemeOverrides, applyUserCss, loadUserCss, readThemeOverrides, readUserCssPayload, themePayloadObject } from '../theme.js';
import { beginWindowDrag } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';
import ToolsStrip from './ToolsStrip.jsx';
import ErrorBoundary from './ErrorBoundary.jsx';
import { REAL_TOOL_BODIES } from './ToolHost.jsx';
import {
  activateDockTool,
  createDockLayout,
  DOCK_EDGES,
  dockZoneForPoint,
  moveDockTool,
  normalizeDockLayout,
  reconcileDockLayout,
  resizeDockEdge,
  resizeDockGroups,
  setDockGroupActive,
  splitDockGroup,
} from '../dockLayout.js';

function simulationAvailability(mode) {
  return {
    canPlay: mode === 'Editor' || mode === 'Paused',
    canPause: mode === 'Playing',
    canStop: mode === 'Playing' || mode === 'Paused',
  };
}

// The SimulationStateChanged event and the simulation.* command responses
// carry the same DTO; normalizing in one place keeps a malformed/missing
// payload from stranding the shell buttons in the wrong mode.
function normalizeSimulationMode(mode) {
  return mode === 'Playing' || mode === 'Paused' ? mode : 'Editor';
}

// Browser-side half of the editor clipboard bridge: the engine forwards copy
// requests as a `viewport-clipboard-set` shell message. WebView2 may reject
// the async Clipboard API when user activation/permission is missing, so fall
// back to a hidden textarea + execCommand('copy').
async function writeTextToBrowserClipboard(text) {
  if (typeof text !== 'string') return false;
  try {
    if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Fall through to the execCommand fallback.
  }
  try {
    if (typeof document === 'undefined') return false;
    const previous = document.activeElement;
    const textarea = document.createElement('textarea');
    textarea.value = text;
    textarea.setAttribute('readonly', '');
    textarea.style.position = 'fixed';
    textarea.style.left = '-9999px';
    textarea.style.top = '0';
    document.body.appendChild(textarea);
    textarea.select();
    const copied = document.execCommand?.('copy') === true;
    document.body.removeChild(textarea);
    if (previous && typeof previous.focus === 'function') previous.focus();
    return copied;
  } catch {
    return false;
  }
}

const VIEWPORT_MODES = [
  { mode: 'Translate', label: 'Translate' },
  { mode: 'Scale', label: 'Scale' },
  { mode: 'Size', label: 'Size' },
  { mode: 'TilePaint', label: 'Tile Paint' },
];

// Frame-server port seed from the editor URI (…/index.html?mode=editor&framePort=N):
// the document reload that enters editor mode carries the port deterministically,
// so a lost one-shot announce message or an EditorShell remount still attaches
// the composited stream. 0 when absent/invalid.
function seedFrameServerPort() {
  if (typeof window === 'undefined') return 0;
  const value = Number(new URLSearchParams(window.location.search).get('framePort'));
  return Number.isInteger(value) && value > 0 ? value : 0;
}

function ViewportModeButton({ mode, label, simulationMode, tilemapOpen, onSelect, ...pressedProps }) {
  return (
    <button
      type="button"
      {...pressedProps}
      className={`viewport-mode-button ${pressedProps['aria-pressed'] ? 'active' : ''}`}
      disabled={simulationMode === 'Playing' || (mode === 'TilePaint' && !tilemapOpen)}
      onClick={() => onSelect(mode)}
    >
      {label}
    </button>
  );
}

export default function EditorShell() {
  const slotRef = useRef(null);
  // Pointer-lock state tracked outside React state: pointer-move forwarding
  // runs per event, and the stream image must not re-render on lock changes.
  const pointerLockedRef = useRef(false);
  const refreshRequestRef = useRef(0);
  const [project, setProject] = useState(null);
  const [tools, setTools] = useState([]);
  const [pinnedIds, setPinnedIds] = useState([]);
  const [paletteOpen, setPaletteOpen] = useState(false);
  // The composited WebView viewport is the primary presentation: MonoGame
  // frames stream into this DOM image, so overlays/modals and docking behave
  // like ordinary web UI. The native child HWND remains an explicit fallback.
  const [composited, setComposited] = useState(true);
  const [dockLayout, setDockLayout] = useState(() => createDockLayout());
  const [dockLayoutHydrated, setDockLayoutHydrated] = useState(false);
  const [dockDrag, setDockDrag] = useState(null);
  // Live dock-zone preview for floating tool-window drags: the native side
  // broadcasts which workspace strip (if any) a release would dock into
  // (window-drag-preview); null means the drop would float. Drives the same
  // strip highlight the tab-drag overlay uses.
  const [floatDragZone, setFloatDragZone] = useState(null);
  const workspaceRef = useRef(null);
  const pendingActivateToolRef = useRef('');
  const lastSavedLayoutRef = useRef('');
  const dockLayoutSaveRef = useRef(Promise.resolve());
  const overlayOpenRef = useRef(false);
  const streamImgRef = useRef(null);
  const snapshotImgRef = useRef(null);
  const snapshotFallbackRef = useRef(0);
  // Loopback frame server port and a ref mirror of `composited` so message
  // handlers can read it without resubscribing. The port is seeded from the
  // editor URI's framePort query parameter (deterministic across document
  // reloads and EditorShell remounts); the one-shot viewport-frame-server
  // message stays as the live channel and overrides with a nonzero port.
  const frameServerPortRef = useRef(seedFrameServerPort());
  const compositedRef = useRef(composited);
  const [error, setError] = useState('');
  const [simulationMode, setSimulationMode] = useState('Editor');
  const [viewportMode, setViewportMode] = useState('Translate');
  const [targetWidth, setTargetWidth] = useState('');
  const [targetHeight, setTargetHeight] = useState('');
  // Project rendering setting: cursor visible during play (no pointer lock).
  // Default true; mouse-look projects author false in the manifest.
  const [showCursorInPlay, setShowCursorInPlay] = useState(true);
  // Unsaved-changes guard for returning to the launcher: DirtyStateChanged is
  // the backend's single dirty signal (scene/project writes and saves).
  const [dirty, setDirty] = useState(false);
  const [exitPrompt, setExitPrompt] = useState(false);
  const overlayOpen = paletteOpen || exitPrompt;
  // One-click AI setup: the shell has no dedicated button; the `ai-setup` tool
  // window opens from the ALL TOOLS palette / pinned strip via the same
  // openTool path, and the tool body dispatches `ai.setup` itself and renders
  // the result, so the viewport is never covered by a modal.
  const tilemapOpen = tools.some((tool) => tool.id === 'tilemap' && tool.isOpen);
  const { canPlay, canPause, canStop } = simulationAvailability(simulationMode);

  // Frame transport: JPEG streams over loopback HTTP (viewport-frame-server
  // announces the port; the browser <img> consumes multipart/x-mixed-replace
  // natively). Photino is no longer in the per-frame path.
  function attachStreamImage() {
    const image = streamImgRef.current;
    if (!image) return;
    const port = frameServerPortRef.current;
    if (compositedRef.current && port > 0) {
      image.src = `http://127.0.0.1:${port}/stream`;
    } else {
      image.removeAttribute('src');
    }
  }

  useEffect(() => subscribeMessages((envelope) => {
    if (envelope?.type === 'viewport-frame-server') {
      const port = Number(envelope.port);
      if (Number.isInteger(port) && port > 0) {
        frameServerPortRef.current = port;
        // If the composited viewport is already active, attach immediately.
        attachStreamImage();
      }
    }
  }), []);

  // Engine copy request (`viewport-clipboard-set`) is fulfilled on the browser
  // side, where the composited WebView viewport's clipboard lives.
  useEffect(() => subscribeMessages((envelope) => {
    if (envelope?.type === 'viewport-clipboard-set' && typeof envelope.text === 'string') {
      void writeTextToBrowserClipboard(envelope.text);
    }
  }), []);

  // Native viewport child HWNDs paint above everything WebView2 draws in their
  // rectangle. When an overlay covers the native viewport, load a frozen frame
  // snapshot from the frame server and hide the HWND once it arrives; the
  // overlay then renders over the snapshot instead of a blank placeholder. In
  // composited mode the viewport is already DOM content, so overlays work
  // directly.
  useEffect(() => {
    overlayOpenRef.current = overlayOpen;
    compositedRef.current = composited;
    window.clearTimeout(snapshotFallbackRef.current);
    if (!overlayOpen || composited) {
      sendMessage({ type: 'viewport-occlusion', occluded: false });
      return undefined;
    }

    const image = snapshotImgRef.current;
    const port = frameServerPortRef.current;
    if (image && port > 0) {
      // Hide the HWND once the frozen frame has actually loaded, mirroring the
      // old snapshot-message arrival; a load failure falls through to the
      // timeout below.
      image.onload = () => {
        if (overlayOpenRef.current) {
          window.clearTimeout(snapshotFallbackRef.current);
          sendMessage({ type: 'viewport-occlusion', occluded: true });
        }
      };
      image.src = `http://127.0.0.1:${port}/snapshot?t=${Date.now()}`;
    }
    // If no frame is available (server unknown / viewport stopped), hide the
    // HWND anyway so the overlay stays usable.
    snapshotFallbackRef.current = window.setTimeout(() => {
      if (overlayOpenRef.current) {
        sendMessage({ type: 'viewport-occlusion', occluded: true });
      }
    }, 800);

    return () => window.clearTimeout(snapshotFallbackRef.current);
  }, [overlayOpen, composited]);

  function toggleComposited() {
    setComposited((current) => !current);
  }

  useEffect(() => {
    sendMessage({ type: 'viewport-compositor', enabled: composited });
  }, [composited]);

  useEffect(() => {
    compositedRef.current = composited;
    attachStreamImage();
  }, [composited]);

  useEffect(() => () => {
    // Leaving the editor (launcher/close) releases the native viewport and stops
    // frame capture until the next editor activation requests it again.
    sendMessage({ type: 'viewport-compositor', enabled: false });
  }, []);

  // Pointer-lock lifecycle: the browser exits the lock on Esc (like Unity's
  // cursor release), and any lock loss drops held game input so the engine
  // never keeps stale keys/buttons.
  useEffect(() => {
    function handleLockChange() {
      const locked = document.pointerLockElement === slotRef.current;
      pointerLockedRef.current = locked;
      if (!locked) {
        sendMessage({ type: 'viewport-input', kind: 'clear' });
      }
    }
    document.addEventListener('pointerlockchange', handleLockChange);
    return () => document.removeEventListener('pointerlockchange', handleLockChange);
  }, []);

  // Window-level focus lifecycle: alt-tab / clicking another app (or a native
  // tool window) can swallow the keyup for a held movement key, leaving the
  // forwarded key state latched. Clear on blur and forward the real focus state
  // so the engine's focus-loss guard arms in the editor session too.
  useEffect(() => {
    const onWindowBlur = () => {
      sendMessage({ type: 'viewport-input', kind: 'clear' });
      sendMessage({ type: 'viewport-input', kind: 'focus', focused: false });
    };
    const onWindowFocus = () => {
      sendMessage({ type: 'viewport-input', kind: 'focus', focused: true });
    };
    const onVisibilityChange = () => {
      if (document.hidden)
        onWindowBlur();
      else
        sendMessage({ type: 'viewport-input', kind: 'focus', focused: document.hasFocus?.() === true });
    };
    window.addEventListener('blur', onWindowBlur);
    window.addEventListener('focus', onWindowFocus);
    document.addEventListener('visibilitychange', onVisibilityChange);
    return () => {
      window.removeEventListener('blur', onWindowBlur);
      window.removeEventListener('focus', onWindowFocus);
      document.removeEventListener('visibilitychange', onVisibilityChange);
    };
  }, []);

  const forwardPointer = useCallback((event) => {
    const slot = slotRef.current;
    if (!slot) return;
    // While pointer-locked, movementX/Y are the only meaningful signal and
    // clientX/Y stop tracking the cursor, so forward relative deltas.
    if (pointerLockedRef.current) {
      sendMessage({
        type: 'viewport-input',
        kind: 'mouse-delta',
        dx: Math.round(event.movementX || 0),
        dy: Math.round(event.movementY || 0),
        buttons: event.buttons,
      });
      return;
    }
    const rect = slot.getBoundingClientRect();
    sendMessage({
      type: 'viewport-input',
      kind: 'mouse',
      x: Math.round(event.clientX - rect.left),
      y: Math.round(event.clientY - rect.top),
      buttons: event.buttons,
    });
  }, []);

  // Browser paste path: onPaste / Ctrl+V deliver text through the same
  // `viewport-input` forwarder as keys, and the engine inserts it into the
  // focused text field (ContentKind/MaxLength rules still apply there).
  const sendPasteText = useCallback((text) => {
    if (typeof text !== 'string' || text.length === 0) return false;
    sendMessage({ type: 'viewport-input', kind: 'paste', text });
    return true;
  }, []);

  const handleViewportPaste = useCallback((event) => {
    if (!compositedRef.current) return;
    const text = event.clipboardData?.getData?.('text/plain') ?? '';
    event.preventDefault();
    sendPasteText(text);
  }, [sendPasteText]);

  function forwardKey(event, down) {
    if (!composited) return;
    if (event.key === 'Tab') return;
    // Unity-style Ctrl+P stop chord: while the sim is running the viewport
    // owns keyboard focus, so the chord must stop it here instead of
    // forwarding the key into the game (or reaching a webview print dialog).
    if (event.ctrlKey && !event.altKey && !event.metaKey &&
        event.key.toLowerCase() === 'p' && simulationMode !== 'Editor') {
      if (down) {
        event.preventDefault();
        void stopSimulation();
      }
      return;
    }
    // Ctrl+V in the composited viewport: the browser owns the clipboard, and
    // preventDefault below suppresses the native paste event on the non-editable
    // viewport slot, so read the browser clipboard explicitly and forward the
    // text. If the Clipboard API is unavailable/denied, synthesize one Ctrl+V
    // key edge so the engine can fall back to its native SDL clipboard.
    if (event.ctrlKey && !event.altKey && !event.metaKey &&
        event.key.toLowerCase() === 'v') {
      event.preventDefault();
      if (!down) return;
      const clipboard = typeof navigator !== 'undefined' ? navigator.clipboard : null;
      const forwardNativeFallback = () => {
        sendMessage({ type: 'viewport-input', kind: 'key', name: 'v', down: true });
        sendMessage({ type: 'viewport-input', kind: 'key', name: 'v', down: false });
      };
      if (clipboard?.readText) {
        clipboard.readText()
          .then((text) => {
            if (typeof text === 'string') {
              if (text.length > 0) sendPasteText(text);
            } else {
              forwardNativeFallback();
            }
          })
          .catch(() => forwardNativeFallback());
      } else {
        forwardNativeFallback();
      }
      return;
    }
    sendMessage({ type: 'viewport-input', kind: 'key', name: event.key, down });
    event.preventDefault();
  }

  const refreshTools = useCallback(async () => {
    const request = ++refreshRequestRef.current;
    const list = await sendCommand('tools.list');
    if (request !== refreshRequestRef.current) return;
    setTools(Array.isArray(list) ? list : []);
  }, []);

  useEffect(() => {
    let active = true;
    const request = ++refreshRequestRef.current;
    Promise.all([sendCommand('settings.load'), sendCommand('tools.list')])
      .then(([settings, list]) => {
        if (!active || request !== refreshRequestRef.current) return;
        const initialTools = Array.isArray(list) ? list : [];
        setTools(initialTools);
        let parsedLayout = null;
        if (typeof settings?.dockLayoutJson === 'string' && settings.dockLayoutJson.trim()) {
          try {
            parsedLayout = normalizeDockLayout(JSON.parse(settings.dockLayoutJson));
          } catch {
            parsedLayout = null;
          }
        }
        const baseLayout = parsedLayout ?? createDockLayout();
        setDockLayout(reconcileDockLayout(baseLayout, initialTools));
        lastSavedLayoutRef.current = typeof settings?.dockLayoutJson === 'string'
          ? settings.dockLayoutJson
          : '';
        setDockLayoutHydrated(true);
        setPinnedIds(Array.isArray(settings?.pinnedToolIds) ? settings.pinnedToolIds : []);
        applyThemeOverrides(readThemeOverrides(settings?.themeColors));
        applyThemeFx(settings?.themeFx);
        const recent = settings?.recentProjects ?? [];
        if (recent.length > 0) {
          setProject({ name: recent[0].name, rootPath: recent[0].path });
        }
      })
      .catch((failure) => setError(failure.message));
    return () => { active = false; };
  }, []);

  // Keep the dock workspace reconciled with the backend open/docked tool list.
  useEffect(() => {
    if (!dockLayoutHydrated) return;
    const pendingActivate = pendingActivateToolRef.current;
    pendingActivateToolRef.current = '';
    setDockLayout((current) => {
      const reconciled = reconcileDockLayout(current, tools);
      return pendingActivate ? activateDockTool(reconciled, pendingActivate) : reconciled;
    });
  }, [tools, dockLayoutHydrated]);

  // Persist dock layout (groups, tabs, sizes) into user settings, debounced so
  // live resize drags do not issue a save per pointer move.
  useEffect(() => {
    if (!dockLayoutHydrated) return undefined;
    const serialized = JSON.stringify(dockLayout);
    if (serialized === lastSavedLayoutRef.current) return undefined;

    const timer = window.setTimeout(() => {
      lastSavedLayoutRef.current = serialized;
      dockLayoutSaveRef.current = dockLayoutSaveRef.current
        .then(async () => {
          const fresh = await sendCommand('settings.load');
          await sendCommand('settings.save', { settings: { ...fresh, dockLayoutJson: serialized } });
        })
        .catch((failure) => setError(failure.message));
    }, 250);

    return () => window.clearTimeout(timer);
  }, [dockLayout, dockLayoutHydrated]);

  // Chip state can desync while the strip is hidden; opening the ALL TOOLS
  // palette is a cheap reconciliation point, so re-sync the tools list there.
  useEffect(() => {
    if (!paletteOpen) return;
    refreshTools().catch((failure) => setError(failure.message));
  }, [paletteOpen]);

  // Inject persisted user css once per document (shell and every tool window).
  useEffect(() => {
    loadUserCss();
  }, []);

  // Resync the simulation buttons on (re)mount: a shell reload while the
  // backend is playing replays no SimulationStateChanged event, so without
  // this fetch the shell renders 'Editor' and offers no Stop.
  useEffect(() => {
    let active = true;
    sendCommand('simulation.state')
      .then((state) => {
        if (active) setSimulationMode(normalizeSimulationMode(state?.mode));
      })
      .catch(() => {});
    return () => { active = false; };
  }, []);

  // Load the authored viewport target resolution for the open project; a
  // closed project leaves the fields empty (Apply fails with a clear error).
  useEffect(() => {
    let active = true;
    if (!project?.rootPath) return undefined;
    sendCommand('project.rendering.get')
      .then((rendering) => {
        if (!active) return;
        setTargetWidth(String(rendering?.targetWidth ?? ''));
        setTargetHeight(String(rendering?.targetHeight ?? ''));
        setShowCursorInPlay(rendering?.showCursorInPlay !== false);
      })
      .catch(() => {});
    return () => { active = false; };
  }, [project?.rootPath]);

  useEffect(() => subscribe((envelope) => {
    if (envelope.name === 'SettingsChanged' || envelope.name === 'ThemePreviewChanged') {
      const payload = themePayloadObject(envelope.payload);
      if (payload && Object.prototype.hasOwnProperty.call(payload, 'themeColors')) {
        applyThemeOverrides(readThemeOverrides(payload.themeColors));
        // Preview payloads carry the fx toggles alongside the colors so both
        // preview live without touching persisted settings.
        if (Object.prototype.hasOwnProperty.call(payload, 'themeFx')) {
          applyThemeFx(payload.themeFx);
        }
      }
      // The usercss commands emit a SettingsChanged payload carrying the css
      // text and enable flag; re-apply the injected style element here so user
      // css stays in sync without a reload. Settings saves do not carry a
      // userCss key, so they leave the injected css untouched.
      if (envelope.name === 'SettingsChanged') {
        const userCss = readUserCssPayload(payload);
        if (userCss) applyUserCss(userCss.css, userCss.enabled);
      }
    }
    if (envelope.name === 'ProjectOpened' || envelope.name === 'ProjectCreated') {
      setProject(envelope.payload);
    }
    if (envelope.name === 'ProjectSettingsChanged') {
      const payload = envelope.payload;
      if (payload && Number.isInteger(payload.targetWidth) && Number.isInteger(payload.targetHeight)) {
        setTargetWidth(String(payload.targetWidth));
        setTargetHeight(String(payload.targetHeight));
      }
      // Both event shapes carry the cursor setting: project.rendering.set
      // returns it top-level, project.manifest.save nests it under rendering.
      const rendering = payload?.rendering && typeof payload.rendering === 'object'
        ? payload.rendering
        : payload;
      if (rendering && Object.prototype.hasOwnProperty.call(rendering, 'showCursorInPlay')) {
        setShowCursorInPlay(rendering.showCursorInPlay !== false);
      }
    }
    if (envelope.name === 'ToolsReloaded' || envelope.name === 'ToolClosed') {
      refreshTools().catch((failure) => setError(failure.message));
    }
    // The Create Tool wizard runs entirely inside its own tool window: opening
    // it and the tools.create it performs (ToolManifestsChanged) must refresh
    // the strip here instead of the removed onCreated callback plumbing.
    if (envelope.name === 'ToolOpened' || envelope.name === 'ToolManifestsChanged') {
      if (envelope.name === 'ToolOpened') {
        const opened = envelope.payload;
        if (opened?.isDocked && opened.id) {
          pendingActivateToolRef.current = opened.id;
        }
      }
      refreshTools().catch((failure) => setError(failure.message));
    }
    if (envelope.name === 'DirtyStateChanged') {
      setDirty(Boolean(envelope.payload?.dirty));
    }
    if (envelope.name === 'SimulationStateChanged') {
      setSimulationMode(normalizeSimulationMode(envelope.payload?.mode));
    }
    if (envelope.name === 'ViewportModeChanged') {
      const mode = envelope.payload?.mode;
      if (VIEWPORT_MODES.some((candidate) => candidate.mode === mode)) {
        setViewportMode(mode);
      }
    }
  }), [refreshTools]);

  useEffect(() => {
    const slot = slotRef.current;
    if (!slot) return undefined;

    let lastPayload = '';
    const reportSlot = () => {
      const rect = slot.getBoundingClientRect();
      const payload = {
        type: 'viewport-slot',
        x: Math.round(rect.left),
        y: Math.round(rect.top),
        width: Math.round(rect.width),
        height: Math.round(rect.height),
      };
      const encoded = JSON.stringify(payload);
      if (encoded === lastPayload) return;

      lastPayload = encoded;
      sendMessage(payload);
    };

    const stopMessages = subscribeMessages((envelope) => {
      if (envelope?.type === 'request-viewport-slot') reportSlot();
    });
    const observer = new ResizeObserver(reportSlot);
    observer.observe(slot);
    window.addEventListener('load', reportSlot);
    window.addEventListener('resize', reportSlot);
    reportSlot();

    return () => {
      stopMessages();
      observer.disconnect();
      window.removeEventListener('load', reportSlot);
      window.removeEventListener('resize', reportSlot);
    };
  }, []);

  // Floating tool windows broadcast their live dock-zone while dragged
  // (WindowControl.BuildDragPreviewMessage → window-drag-preview). The zone
  // decision lives native-side with the same predicate as the drop, so the
  // lit strip and the actual release outcome always agree.
  useEffect(() => subscribeMessages((envelope) => {
    if (envelope?.type !== 'window-drag-preview') return;
    setFloatDragZone(envelope.phase === 'end' ? null : envelope.edge || null);
  }), []);

  async function openTool(id) {
    setError('');
    // Idempotent open: dispatching tools.open for a tool that is already open
    // bumps its backend generation, which retires and recreates the live native
    // window (re-running its auto-start flows) while its old webview races the
    // teardown — a native SendWebMessage fault path. A second click on an
    // action button (e.g. Set Up AI Tools) while the window is up must be a
    // no-op, so the existing window is left alone.
    if (tools.some((tool) => tool.id === id && tool.isOpen)) return;
    try {
      await sendCommand('tools.open', { id });
      await refreshTools();
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function closeTool(id) {
    setError('');
    try {
      await sendCommand('tools.close', { id });
      await refreshTools();
    } catch (failure) {
      setError(failure.message);
    }
  }

  // Pin changes persist immediately. The save spreads a freshly loaded settings
  // payload so only pinnedToolIds differs — other writers (theme colors, tool
  // windows) keep their state, mirroring the merge pattern in ToolSession.
  const savePinnedIds = useCallback(async (nextIds) => {
    setPinnedIds(nextIds);
    try {
      const fresh = await sendCommand('settings.load');
      await sendCommand('settings.save', { settings: { ...fresh, pinnedToolIds: nextIds } });
    } catch (failure) {
      setError(failure.message);
    }
  }, []);

  const pinTool = useCallback((id) => {
    if (pinnedIds.includes(id)) return;
    savePinnedIds([...pinnedIds, id]);
  }, [pinnedIds, savePinnedIds]);

  const unpinTool = useCallback((id) => {
    savePinnedIds(pinnedIds.filter((pin) => pin !== id));
  }, [pinnedIds, savePinnedIds]);

  // The Create Tool wizard is a built-in tool window (`tool-wizard`); the shell
  // only opens it and keeps the strip fresh on the resulting tool events.

  // Strip contents: the saved pin order wins when non-empty; otherwise the
  // manifest pinOrder defaults (empty saved list keeps defaults evolvable).
  const pinnedTools = useMemo(() => {
    const byId = new Map(tools.map((tool) => [tool.id, tool]));
    if (pinnedIds.length > 0) {
      return pinnedIds.map((id) => byId.get(id)).filter(Boolean);
    }
    return tools
      .filter((tool) => Number.isInteger(tool.pinOrder))
      .sort((a, b) => a.pinOrder - b.pinOrder);
  }, [tools, pinnedIds]);

  async function setToolDocked(id, docked, dock) {
    setError('');
    try {
      await sendCommand('tools.host.set', dock ? { id, docked, dock } : { id, docked });
      await refreshTools();
    } catch (failure) {
      setError(failure.message);
    }
  }

  const dockedToolById = useMemo(() => {
    const map = new Map();
    for (const tool of tools) {
      if (tool.isOpen && tool.isDocked) map.set(tool.id, tool);
    }
    return map;
  }, [tools]);

  // Groups that actually have a renderable docked tool. Rendering and grid
  // sizing both derive from this so a pane emptied by a move can never leave
  // a phantom slot or a reserved-but-empty dock column.
  const renderableDockGroups = useMemo(() => {
    const byEdge = { left: [], right: [], bottom: [] };
    for (const edge of DOCK_EDGES) {
      byEdge[edge] = dockLayout[edge].groups.filter((group) =>
        group.tools.some((id) => dockedToolById.has(id)));
    }
    return byEdge;
  }, [dockLayout, dockedToolById]);

  const dockGridStyle = useMemo(() => {
    const hasLeft = renderableDockGroups.left.length > 0;
    const hasRight = renderableDockGroups.right.length > 0;
    const hasBottom = renderableDockGroups.bottom.length > 0;

    const columns = [];
    let viewportColumn = 0;
    if (hasLeft) {
      columns.push(`${dockLayout.left.size}px`);
      viewportColumn = 1;
    }
    columns.push('minmax(0, 1fr)');
    if (hasRight) columns.push(`${dockLayout.right.size}px`);

    const rows = hasBottom ? ['minmax(0, 1fr)', `${dockLayout.bottom.size}px`] : ['minmax(0, 1fr)'];
    const matrix = rows.map(() => Array(columns.length).fill('.'));
    for (let row = 0; row < rows.length; row++) {
      if (hasLeft) matrix[row][0] = 'left';
      if (hasRight) matrix[row][columns.length - 1] = 'right';
    }
    matrix[0][viewportColumn] = 'viewport';
    if (hasBottom) matrix[1][viewportColumn] = 'bottom';

    return {
      gridTemplateColumns: columns.join(' '),
      gridTemplateRows: rows.join(' '),
      gridTemplateAreas: matrix.map((row) => `"${row.join(' ')}"`).join(' '),
    };
  }, [dockLayout, renderableDockGroups]);

  function startEdgeResize(event, edge) {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    const surface = event.currentTarget;
    const pointerId = event.pointerId;
    const horizontal = edge !== 'bottom';
    const sign = edge === 'left' ? 1 : -1;
    let last = horizontal ? event.clientX : event.clientY;

    const onMove = (moveEvent) => {
      const coordinate = horizontal ? moveEvent.clientX : moveEvent.clientY;
      const delta = (coordinate - last) * sign;
      last = coordinate;
      if (delta === 0) return;
      setDockLayout((current) => resizeDockEdge(current, edge, current[edge].size + delta));
    };
    const finish = () => {
      surface.removeEventListener('pointermove', onMove);
      surface.removeEventListener('pointerup', finish);
      surface.removeEventListener('pointercancel', finish);
      if (surface.hasPointerCapture?.(pointerId)) surface.releasePointerCapture(pointerId);
    };

    surface.setPointerCapture?.(pointerId);
    surface.addEventListener('pointermove', onMove);
    surface.addEventListener('pointerup', finish);
    surface.addEventListener('pointercancel', finish);
  }

  function startGroupResize(event, edge, leftGroupIndex) {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    const surface = event.currentTarget;
    const pointerId = event.pointerId;
    const container = surface.parentElement;
    const horizontal = edge === 'bottom';
    let last = horizontal ? event.clientX : event.clientY;

    const onMove = (moveEvent) => {
      const coordinate = horizontal ? moveEvent.clientX : moveEvent.clientY;
      const delta = coordinate - last;
      last = coordinate;
      if (delta === 0) return;
      const rect = container?.getBoundingClientRect();
      const total = horizontal ? rect?.width || 1 : rect?.height || 1;
      setDockLayout((current) => resizeDockGroups(current, edge, leftGroupIndex, delta, total));
    };
    const finish = () => {
      surface.removeEventListener('pointermove', onMove);
      surface.removeEventListener('pointerup', finish);
      surface.removeEventListener('pointercancel', finish);
      if (surface.hasPointerCapture?.(pointerId)) surface.releasePointerCapture(pointerId);
    };

    surface.setPointerCapture?.(pointerId);
    surface.addEventListener('pointermove', onMove);
    surface.addEventListener('pointerup', finish);
    surface.addEventListener('pointercancel', finish);
  }

  function computeDockTarget(event) {
    const element = document.elementFromPoint(event.clientX, event.clientY);
    const groupElement = element?.closest?.('[data-dock-group]');
    if (groupElement) {
      const edge = groupElement.dataset.dockEdge;
      const groupId = groupElement.dataset.dockGroup;
      const rect = groupElement.getBoundingClientRect();
      const horizontal = edge === 'bottom';
      const coordinate = horizontal ? event.clientX : event.clientY;
      const start = horizontal ? rect.left : rect.top;
      const length = horizontal ? rect.width : rect.height;
      const fraction = length > 0 ? (coordinate - start) / length : 0.5;
      if (fraction <= 0.25) {
        return {
          edge,
          groupId,
          mode: 'before',
          label: horizontal ? 'Split left' : 'Split above',
        };
      }
      if (fraction >= 0.75) {
        return {
          edge,
          groupId,
          mode: 'after',
          label: horizontal ? 'Split right' : 'Split below',
        };
      }
      return { edge, groupId, mode: 'tab', label: 'Add as tab' };
    }

    // Outside any dock panel: only the workspace's outer strips accept a
    // drop (same 15% geometry as the native floating-window drag predicate,
    // dockZoneForPoint in dockLayout.js). Everything else — including the
    // viewport center — releases the tool as a floating window.
    const rect = workspaceRef.current?.getBoundingClientRect?.() || null;
    const zone = dockZoneForPoint(event.clientX, event.clientY, rect);
    if (zone.mode === 'edge') {
      return { edge: zone.edge, mode: 'edge', label: `Dock ${zone.edge}` };
    }
    return { edge: null, mode: 'float', label: 'Release to float' };
  }

  function handleDockDrop(tool, target) {
    if (!target) return;
    if (target.mode === 'float') {
      setToolDocked(tool.id, false);
      return;
    }

    const currentEdge = tool.dock === 'left' || tool.dock === 'bottom' ? tool.dock : 'right';
    setDockLayout((current) => moveDockTool(current, tool.id, target));
    if (target.edge !== currentEdge) {
      setToolDocked(tool.id, true, target.edge);
    }
  }

  function startDockTabDrag(event, tool, edge, groupId) {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    const surface = event.currentTarget;
    const pointerId = event.pointerId;
    const startX = event.clientX;
    const startY = event.clientY;
    let moved = false;

    const onMove = (moveEvent) => {
      if (!moved && Math.hypot(moveEvent.clientX - startX, moveEvent.clientY - startY) > 4) {
        moved = true;
      }
      if (!moved) return;
      const target = computeDockTarget(moveEvent);
      setDockDrag({
        toolId: tool.id,
        label: target.label,
        // Only an edge-level drop lights a strip; group hits (tab/split) and
        // float releases leave the overlay unlit.
        edge: target.mode === 'edge' ? target.edge : null,
        x: moveEvent.clientX,
        y: moveEvent.clientY,
      });
    };

    const finish = (upEvent, cancelled) => {
      surface.removeEventListener('pointermove', onMove);
      surface.removeEventListener('pointerup', onUp);
      surface.removeEventListener('pointercancel', onCancel);
      if (surface.hasPointerCapture?.(pointerId)) {
        surface.releasePointerCapture(pointerId);
      }
      setDockDrag(null);
      if (cancelled) return;
      if (!moved) {
        setDockLayout((current) => setDockGroupActive(current, edge, groupId, tool.id));
        return;
      }
      handleDockDrop(tool, computeDockTarget(upEvent));
    };

    const onUp = (upEvent) => finish(upEvent, false);
    const onCancel = (cancelEvent) => finish(cancelEvent, true);

    surface.setPointerCapture?.(pointerId);
    surface.addEventListener('pointermove', onMove);
    surface.addEventListener('pointerup', onUp);
    surface.addEventListener('pointercancel', onCancel);
  }

  function renderDockEdge(edge) {
    const edgeLayout = dockLayout[edge];
    if (!edgeLayout || edgeLayout.groups.length === 0) return null;
    let lastRenderedIndex = -1;
    return (
      <aside
        key={edge}
        className={`dock-panel dock-${edge} panel-edge`}
        style={{ gridArea: edge }}
        aria-label={`Docked tools (${edge})`}
      >
        {edgeLayout.groups.map((group, groupIndex) => {
          const groupTools = group.tools
            .map((id) => dockedToolById.get(id))
            .filter(Boolean);
          if (groupTools.length === 0) return null;
          // The resizer sits between the previous *rendered* pane and this one;
          // its index must point at the previous rendered model group so the
          // resize weights hit the panes the user actually sees.
          const resizerLeftIndex = lastRenderedIndex;
          lastRenderedIndex = groupIndex;
          const showResizer = resizerLeftIndex >= 0;
          const activeTool = groupTools.find((tool) => tool.id === group.active) || groupTools[0];
          const ToolBody = REAL_TOOL_BODIES[activeTool.id];
          return (
            <Fragment key={group.id}>
              {showResizer && (
                <div
                  className={`dock-group-resizer ${edge === 'bottom' ? 'vertical' : 'horizontal'}`}
                  title="Drag to resize split panes"
                  onPointerDown={(event) => startGroupResize(event, edge, resizerLeftIndex)}
                />
              )}
              <div
                className="dock-group"
                data-dock-group={group.id}
                data-dock-edge={edge}
                style={{ flexGrow: group.weight, flexBasis: 0 }}
              >
                <div className="dock-tabs" role="tablist">
                  {groupTools.map((tool) => (
                    <button
                      key={tool.id}
                      type="button"
                      role="tab"
                      aria-selected={tool.id === activeTool.id}
                      className={`dock-tab${tool.id === activeTool.id ? ' is-active' : ''}`}
                      title={`${tool.title || tool.id} — drag onto a pane to tab/split, or outside to float`}
                      onPointerDown={(event) => startDockTabDrag(event, tool, edge, group.id)}
                    >
                      {tool.title || tool.id}
                    </button>
                  ))}
                  <div className="dock-tab-actions">
                    <button
                      type="button"
                      className="dock-tab-action"
                      disabled={groupTools.length < 2}
                      title={groupTools.length < 2
                        ? 'Open another tool in this dock to split it'
                        : 'Split the active tool into a new pane'}
                      onClick={() => setDockLayout((current) => splitDockGroup(current, edge, group.id))}
                    >
                      Split
                    </button>
                    <button
                      type="button"
                      className="dock-tab-action"
                      title="Pop this tool out into its own window"
                      onClick={() => setToolDocked(activeTool.id, false)}
                    >
                      Pop out
                    </button>
                    <button
                      type="button"
                      className="dock-tab-action"
                      title="Close this tool"
                      aria-label="Close docked tool"
                      onClick={() => closeTool(activeTool.id)}
                    >
                      ×
                    </button>
                  </div>
                </div>
                <div className="dock-content tool-window">
                  <ErrorBoundary key={activeTool.id}>
                    {ToolBody ? (
                      <ToolBody />
                    ) : (
                      <div className="panel tool-content">
                        <p className="muted">
                          {`No docked view is available for ${activeTool.title || activeTool.id}. Pop it out to use its window.`}
                        </p>
                      </div>
                    )}
                  </ErrorBoundary>
                </div>
              </div>
            </Fragment>
          );
        })}
        <div
          className={`dock-resize-handle dock-resize-${edge}`}
          title="Drag to resize dock"
          onPointerDown={(event) => startEdgeResize(event, edge)}
        />
      </aside>
    );
  }

  const openToolCount = tools.filter((tool) => tool.isOpen).length;

  // The command responses carry the authoritative SimulationStateDto — trust
  // them alongside the SimulationStateChanged event. A missed event (shell
  // reload/reconnect while the backend is mid-play) would otherwise strand
  // the buttons: Play re-invoked no-ops (already playing) and Stop renders
  // disabled, with no way out of the desynced UI state.
  async function playSimulation() {
    setError('');
    try {
      const state = await sendCommand('simulation.play');
      setSimulationMode(normalizeSimulationMode(state?.mode));
      // Unity "Play Focused": entering play shifts keyboard focus to the
      // viewport so game input works without an extra click. In native view
      // the bridge focuses the child HWND instead.
      if (composited) {
        slotRef.current?.focus?.();
      } else {
        sendMessage({ type: 'viewport-focus' });
      }
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function pauseSimulation() {
    setError('');
    try {
      const state = await sendCommand('simulation.pause');
      setSimulationMode(normalizeSimulationMode(state?.mode));
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function stopSimulation() {
    setError('');
    try {
      const state = await sendCommand('simulation.stop');
      setSimulationMode(normalizeSimulationMode(state?.mode));
      // Leaving play releases the cursor lock (if held); the lock-change
      // handler clears any held game input.
      if (document.pointerLockElement) document.exitPointerLock?.();
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function selectViewportMode(mode) {
    setError('');
    try {
      await sendCommand('viewport.mode.set', { mode });
    } catch (failure) {
      setError(failure.message);
    }
  }

  // Editor actions: the shell is the menu strip — scene/project writes and the
  // authored viewport target resolution (the aspect the letterbox keeps).
  async function saveScene() {
    setError('');
    try {
      await sendCommand('scene.save');
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function saveProject() {
    setError('');
    try {
      await sendCommand('project.save');
    } catch (failure) {
      setError(failure.message);
    }
  }

  // Back to Launcher: after project.close tears the session down, the host
  // window navigates this shared webview back to the launcher page, so this
  // component unmounts with the navigation.
  async function performReturnToLauncher() {
    try {
      await sendCommand('project.close');
    } catch (failure) {
      setError(failure.message);
      setExitPrompt(false);
      return;
    }

    setExitPrompt(false);
    sendMessage({ type: 'return-to-launcher' });
  }

  function returnToLauncher() {
    setError('');
    if (dirty) {
      setExitPrompt(true);
      return;
    }

    void performReturnToLauncher();
  }

  async function saveAndReturnToLauncher() {
    setError('');
    try {
      await sendCommand('scene.save');
      await sendCommand('project.save');
      await performReturnToLauncher();
    } catch (failure) {
      // Keep the dialog open so Save can be retried or the return cancelled.
      setError(failure.message);
    }
  }

  // Enter in a resolution field applies both dimensions immediately: persist to
  // the manifest and drive the live viewport letterbox without an Apply button.
  async function applyTargetResolution() {
    const width = Number(targetWidth);
    const height = Number(targetHeight);
    if (!Number.isInteger(width) || !Number.isInteger(height) || width < 1 || height < 1) {
      setError('Target width and height must be positive whole numbers.');
      return;
    }

    setError('');
    try {
      const applied = await sendCommand('project.rendering.set', {
        targetWidth: width,
        targetHeight: height,
      });
      setTargetWidth(String(applied?.targetWidth ?? width));
      setTargetHeight(String(applied?.targetHeight ?? height));
    } catch (failure) {
      setError(failure.message);
    }
  }

  return (
    <>
      <WindowResizeGrips />
      <div className="window-compact-chrome">
        <WindowControls />
      </div>
      <div className="app-shell">
      <header className="header-bar panel-edge" onPointerDown={beginWindowDrag}>
        <div className="brand-lockup">
          <span className="brand-mark" aria-hidden="true" />
          <div>
            <div className="brand-title">TESSERACT<span>2D</span></div>
            <div className="brand-subtitle">ALPHA V1.0</div>
          </div>
        </div>
        <div className="project-context">
          <span className="micro-label">PROJECT</span>
          <strong>{project?.name || 'No project context'}</strong>
        </div>
        <WindowControls />
      </header>

      <div className="filebar panel-edge">
        <div className="filebar-row filebar-main-row">
          <span className="micro-label cyan">TOOLS</span>
          <ToolsStrip
            pinnedTools={pinnedTools}
            allTools={tools}
            openCount={openToolCount}
            paletteOpen={paletteOpen}
            onTogglePalette={() => setPaletteOpen((open) => !open)}
            onClosePalette={() => setPaletteOpen(false)}
            openTool={openTool}
            closeTool={closeTool}
            onPin={pinTool}
            onUnpin={unpinTool}
          />
          <button
            type="button"
            className="tools-new-button"
            aria-label="Create a new project tool"
            title="Create a new project tool"
            disabled={simulationMode !== 'Editor'}
            onClick={() => {
              setError('');
              sendCommand('tools.open', { id: 'tool-wizard' })
                .catch((failure) => setError(failure.message));
            }}
          >
            New Tool…
          </button>
        </div>
        <div className="filebar-row viewport-tools-row" role="toolbar" aria-label="Viewport tools">
          <span className="micro-label cyan">VIEWPORT</span>
          <ViewportModeButton
            mode="Translate"
            label="Translate"
            simulationMode={simulationMode}
            tilemapOpen={tilemapOpen}
            onSelect={selectViewportMode}
            aria-pressed={viewportMode === 'Translate'}
          />
          <ViewportModeButton
            mode="Scale"
            label="Scale"
            simulationMode={simulationMode}
            tilemapOpen={tilemapOpen}
            onSelect={selectViewportMode}
            aria-pressed={viewportMode === 'Scale'}
          />
          <ViewportModeButton
            mode="Size"
            label="Size"
            simulationMode={simulationMode}
            tilemapOpen={tilemapOpen}
            onSelect={selectViewportMode}
            aria-pressed={viewportMode === 'Size'}
          />
          <ViewportModeButton
            mode="TilePaint"
            label="Tile Paint"
            simulationMode={simulationMode}
            tilemapOpen={tilemapOpen}
            onSelect={selectViewportMode}
            aria-pressed={viewportMode === 'TilePaint'}
          />
          <div className="filebar-actions editor-actions" role="group" aria-label="Editor actions">
            <span className="micro-label cyan">EDITOR</span>
            <button
              type="button"
              className={`simulation-button${composited ? ' is-active' : ''}`}
              title="Render the MonoGame viewport inside the editor webview so DOM overlays and modals can cover it"
              aria-pressed={composited}
              onClick={toggleComposited}
            >
              {composited ? 'Native View' : 'Composite View'}
            </button>
            <button
              type="button"
              className="simulation-button"
              aria-label="Save Scene"
              onClick={saveScene}
            >
              Save Scene
            </button>
            <button
              type="button"
              className="simulation-button"
              aria-label="Save Project"
              onClick={saveProject}
            >
              Save Project
            </button>
            <button
              type="button"
              className="simulation-button launcher-return-button"
              data-testid="launcher-return"
              title="Return to the project launcher"
              onClick={returnToLauncher}
            >
              Back to Launcher
            </button>
          </div>
          <div className="filebar-actions resolution-group" role="group" aria-label="Viewport resolution">
            <span className="micro-label cyan">RES</span>
            <input
              type="number"
              min="1"
              className="resolution-input"
              aria-label="Viewport target width"
              title="Target width — Enter applies"
              value={targetWidth}
              onChange={(event) => setTargetWidth(event.target.value)}
              onKeyDown={(event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                applyTargetResolution();
              }}
            />
            <input
              type="number"
              min="1"
              className="resolution-input"
              aria-label="Viewport target height"
              title="Target height — Enter applies"
              value={targetHeight}
              onChange={(event) => setTargetHeight(event.target.value)}
              onKeyDown={(event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                applyTargetResolution();
              }}
            />
          </div>
          <div className="simulation-controls" role="group" aria-label="Simulation controls">
            <span className="micro-label cyan">SIMULATION</span>
            <button
              type="button"
              className={`simulation-button simulation-play${simulationMode === 'Playing' ? ' is-active' : ''}`}
              aria-label="Play simulation"
              disabled={!canPlay}
              onClick={playSimulation}>Play</button>
            <button
              type="button"
              className={`simulation-button simulation-pause${simulationMode === 'Paused' ? ' is-active' : ''}`}
              aria-label="Pause simulation"
              disabled={!canPause}
              onClick={pauseSimulation}>Pause</button>
            <button
              type="button"
              className={`simulation-button simulation-stop${simulationMode !== 'Editor' ? ' is-active' : ''}`}
              aria-label="Stop simulation"
              disabled={!canStop}
              onClick={stopSimulation}>Stop</button>
            <span className="simulation-mode" aria-live="polite">
              MODE <strong>{simulationMode}</strong>
            </span>
          </div>
        </div>
      </div>

      <main className="workspace editor-workspace" style={dockGridStyle} ref={workspaceRef}>
        {renderDockEdge('left')}
        <section
          style={{ gridArea: 'viewport' }}
          className={`viewport-slot panel-edge${composited || (overlayOpen && !composited) ? ' has-media' : ''}`}
          ref={slotRef}
          id="viewport-slot"
          tabIndex={composited ? 0 : undefined}
          onPointerDown={(event) => {
            if (!composited) return;
            // Forward the click before any capture/lock side effects: those
            // can throw or complete asynchronously, and a skipped forward
            // would lose the press edge for the engine.
            forwardPointer(event);
            event.currentTarget.focus();
            // While pointer-locked, capture is implicit and setPointerCapture
            // is pointless; skip the whole lock/capture path.
            if (!pointerLockedRef.current) {
              try {
                event.currentTarget.setPointerCapture?.(event.pointerId);
              } catch {
                // Capture is best-effort.
              }
              // Unity-style re-lock: clicking into the playing viewport captures
              // the cursor again after an Esc release (requestPointerLock needs
              // a user gesture, which pointerdown provides). Projects with
              // "show cursor in play" keep the cursor visible instead: no lock,
              // so absolute mouse position keeps streaming to the engine.
              if (simulationMode === 'Playing' && !showCursorInPlay) {
                try {
                  const lock = event.currentTarget.requestPointerLock?.();
                  if (lock?.catch) lock.catch(() => {});
                } catch {
                  // Lock can be rejected (gesture timing/permissions/blocked
                  // shortly after an Esc release); plain forwarded input keeps
                  // working either way.
                }
              }
            }
          }}
          onPointerMove={(event) => {
            if (composited) forwardPointer(event);
          }}
          onPointerUp={(event) => {
            if (!composited) return;
            forwardPointer(event);
            if (pointerLockedRef.current) return;
            try {
              if (event.currentTarget.hasPointerCapture?.(event.pointerId)) {
                event.currentTarget.releasePointerCapture(event.pointerId);
              }
            } catch {
              // Best-effort release; the capture dies with the gesture anyway.
            }
          }}
          onWheel={(event) => {
            if (!composited) return;
            event.preventDefault();
            sendMessage({ type: 'viewport-input', kind: 'wheel', delta: Math.round(-event.deltaY) });
          }}
          onKeyDown={(event) => forwardKey(event, true)}
          onKeyUp={(event) => forwardKey(event, false)}
          onPaste={handleViewportPaste}
          onBlur={() => {
            if (composited) sendMessage({ type: 'viewport-input', kind: 'clear' });
          }}
          onContextMenu={(event) => {
            if (composited) event.preventDefault();
          }}
        >
          {composited && (
            <img
              ref={streamImgRef}
              className="viewport-stream"
              alt=""
              draggable={false}
            />
          )}
          {overlayOpen && !composited && (
            <img
              ref={snapshotImgRef}
              className="viewport-snapshot"
              alt=""
              draggable={false}
            />
          )}
          <div className="viewport-crosshair" aria-hidden="true" />
          <div className="viewport-placeholder">
            <span className="micro-label cyan">NATIVE VIEWPORT SLOT</span>
            <strong>MONOGAME DESKTOPGL</strong>
            <span className="muted">Native child window follows this panel</span>
          </div>
          <div className="viewport-corner top-left" />
          <div className="viewport-corner top-right" />
          <div className="viewport-corner bottom-left" />
          <div className="viewport-corner bottom-right" />
        </section>
        {renderDockEdge('right')}
        {renderDockEdge('bottom')}
        {(dockDrag || floatDragZone) && (
          // Visual-only drop zones over the workspace (pointer-events: none —
          // hit testing is coordinate-based via dockZoneForPoint). A strip
          // lights up when the live drag point sits inside it.
          <div className="dock-zones" aria-hidden="true">
            {['left', 'right', 'bottom'].map((edge) => {
              const lit = (dockDrag?.edge || floatDragZone) === edge;
              return (
                <div
                  key={edge}
                  className={`dock-zone dock-zone-${edge}${lit ? ' dock-zone-lit' : ''}`}
                />
              );
            })}
          </div>
        )}
        {dockDrag && (
          <div
            className="dock-drag-badge"
            style={{ left: Math.min(dockDrag.x + 14, (window.innerWidth || 0) - 150), top: dockDrag.y + 14 }}
            aria-hidden="true"
          >
            {dockDrag.label}
          </div>
        )}
      </main>

      <footer className="shell-status">
        <span className="cyan">EDITOR SHELL READY</span>
        {error && <span className="launcher-error">{error}</span>}
      </footer>

      {exitPrompt && (
        <div className="hierarchy-modal-overlay" role="dialog" aria-modal="true" aria-label="Unsaved changes">
          <div className="hierarchy-modal">
            <div className="hierarchy-modal-header">
              <span className="panel-kicker">UNSAVED CHANGES</span>
            </div>
            <p className="hierarchy-modal-hint">
              The project has unsaved changes. Save them before returning to the launcher, or discard them.
            </p>
            <div className="hierarchy-modal-actions">
              <button type="button" onClick={saveAndReturnToLauncher}>Save</button>
              <button type="button" className="danger-button" onClick={() => void performReturnToLauncher()}>
                Discard
              </button>
              <button type="button" onClick={() => setExitPrompt(false)}>Cancel</button>
            </div>
          </div>
        </div>
      )}
      </div>
    </>
  );
}