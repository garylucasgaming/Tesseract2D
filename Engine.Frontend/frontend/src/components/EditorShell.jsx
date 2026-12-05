import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, sendMessage, subscribe, subscribeMessages } from '../bridge.js';
import { applyThemeOverrides, readThemeOverrides, themePayloadObject } from '../theme.js';
import { beginWindowDrag } from '../windowControls.js';
import FpsCounter from './FpsCounter.jsx';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';

function simulationAvailability(mode) {
  return {
    canPlay: mode === 'Editor' || mode === 'Paused',
    canPause: mode === 'Playing',
    canStop: mode === 'Playing' || mode === 'Paused',
  };
}

// Tools that open from the EDITOR actions strip instead of the TOOLS strip.
const TOOLS_STRIP_EXCLUDED = new Set(['preferences', 'build']);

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
  const [error, setError] = useState('');
  const [simulationMode, setSimulationMode] = useState('Editor');
  const [viewportMode, setViewportMode] = useState('Translate');
  const [targetWidth, setTargetWidth] = useState('');
  const [targetHeight, setTargetHeight] = useState('');
  const tilemapOpen = tools.some((tool) => tool.id === 'tilemap' && tool.isOpen);
  const { canPlay, canPause, canStop } = simulationAvailability(simulationMode);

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
        applyThemeOverrides(readThemeOverrides(settings?.themeColors));
        const recent = settings?.recentProjects ?? [];
        if (recent.length > 0) {
          setProject({ name: recent[0].name, rootPath: recent[0].path });
        }
      })
      .catch((failure) => setError(failure.message));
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
    if (envelope.name === 'SimulationStateChanged') {
      const mode = envelope.payload?.mode;
      setSimulationMode(mode === 'Playing' || mode === 'Paused' ? mode : 'Editor');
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

  async function playSimulation() {
    setError('');
    try {
      await sendCommand('simulation.play');
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function pauseSimulation() {
    setError('');
    try {
      await sendCommand('simulation.pause');
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function stopSimulation() {
    setError('');
    try {
      await sendCommand('simulation.stop');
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
            <div className="brand-subtitle">PHOTINO EDITOR</div>
          </div>
        </div>
        <div className="project-context">
          <span className="micro-label">PROJECT</span>
          <strong>{project?.name || 'No project context'}</strong>
          <span className="muted">{project?.rootPath || 'Open a project from the launcher'}</span>
        </div>
        <div className="header-status">
          <span className="status-dot" />
          <span>NATIVE VIEWPORT ONLINE</span>
          <FpsCounter />
        </div>
        <WindowControls />
      </header>

      <div className="filebar panel-edge">
        <div className="filebar-row filebar-main-row">
          <span className="micro-label cyan">TOOLS</span>
          <div className="tool-buttons">
            {tools.filter((tool) => !TOOLS_STRIP_EXCLUDED.has(tool.id)).map((tool) => (
              <span className="tool-chip" key={tool.id}>
                <button
                  type="button"
                  className={tool.isOpen ? 'is-open' : undefined}
                  aria-pressed={Boolean(tool.isOpen)}
                  aria-label={`${tool.title || tool.id}${tool.isOpen ? ' (open, click to close)' : ''}`}
                  onClick={() => (tool.isOpen ? closeTool(tool.id) : openTool(tool.id))}
                >
                  {tool.title || tool.id}
                </button>
              </span>
            ))}
          </div>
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
              className="simulation-button preferences-button"
              data-testid="preferences-open"
              onClick={() => openTool('preferences')}
            >
              Preferences
            </button>
            <button
              type="button"
              className="simulation-button build-button"
              data-testid="build-open"
              onClick={() => openTool('build')}
            >
              Build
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
      </div>
    </>
  );
}