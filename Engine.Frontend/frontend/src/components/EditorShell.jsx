import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, sendMessage, subscribe, subscribeMessages } from '../bridge.js';
import { applyThemeFx, applyThemeOverrides, applyUserCss, loadUserCss, readThemeOverrides, readUserCssPayload, themePayloadObject } from '../theme.js';
import { beginWindowDrag } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';
import ToolsStrip from './ToolsStrip.jsx';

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

const VIEWPORT_MODES = [
  { mode: 'Translate', label: 'Translate' },
  { mode: 'Scale', label: 'Scale' },
  { mode: 'Size', label: 'Size' },
  { mode: 'TilePaint', label: 'Tile Paint' },
];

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
  const refreshRequestRef = useRef(0);
  const [project, setProject] = useState(null);
  const [tools, setTools] = useState([]);
  const [pinnedIds, setPinnedIds] = useState([]);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [error, setError] = useState('');
  const [simulationMode, setSimulationMode] = useState('Editor');
  const [viewportMode, setViewportMode] = useState('Translate');
  const [targetWidth, setTargetWidth] = useState('');
  const [targetHeight, setTargetHeight] = useState('');
  // Unsaved-changes guard for returning to the launcher: DirtyStateChanged is
  // the backend's single dirty signal (scene/project writes and saves).
  const [dirty, setDirty] = useState(false);
  const [exitPrompt, setExitPrompt] = useState(false);
  // One-click AI setup: the shell has no dedicated button; the `ai-setup` tool
  // window opens from the ALL TOOLS palette / pinned strip via the same
  // openTool path, and the tool body dispatches `ai.setup` itself and renders
  // the result, so the viewport is never covered by a modal.
  const tilemapOpen = tools.some((tool) => tool.id === 'tilemap' && tool.isOpen);
  const { canPlay, canPause, canStop } = simulationAvailability(simulationMode);

  // The native viewport is an owned top-level window that covers the slot, so
  // the ALL TOOLS palette cannot overlay it with CSS. While the palette is open
  // the shell asks the host to hide the viewport HWND; every close path (Esc,
  // outside click, tool opened) flips the state and restores it.
  useEffect(() => {
    sendMessage({ type: 'viewport-occlusion', occluded: paletteOpen });
    return () => {
      if (paletteOpen) sendMessage({ type: 'viewport-occlusion', occluded: false });
    };
  }, [paletteOpen]);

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
        setTools(Array.isArray(list) ? list : []);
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
    }
    if (envelope.name === 'ToolsReloaded' || envelope.name === 'ToolClosed') {
      refreshTools().catch((failure) => setError(failure.message));
    }
    // The Create Tool wizard runs entirely inside its own tool window: opening
    // it and the tools.create it performs (ToolManifestsChanged) must refresh
    // the strip here instead of the removed onCreated callback plumbing.
    if (envelope.name === 'ToolOpened' || envelope.name === 'ToolManifestsChanged') {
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

      <main className="workspace editor-workspace">
        <section className="viewport-slot panel-edge" ref={slotRef} id="viewport-slot">
          <div className="viewport-crosshair" aria-hidden="true" />
          <div className="viewport-placeholder">
            <span className="micro-label cyan">NATIVE VIEWPORT SLOT</span>
            <strong>MONOGAME DESKTOPGL</strong>
            <span className="muted">Owned window follows this panel</span>
          </div>
          <div className="viewport-corner top-left" />
          <div className="viewport-corner top-right" />
          <div className="viewport-corner bottom-left" />
          <div className="viewport-corner bottom-right" />
        </section>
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