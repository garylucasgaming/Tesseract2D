import { useEffect, useState } from 'react';
import { sendCommand, subscribe, subscribeMessages } from '../bridge.js';
import { applyUserCss, loadUserCss, readUserCssPayload, themePayloadObject } from '../theme.js';
import { beginToolWindowDrag, raiseWindow } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';
import AssetsBrowserTool from './AssetsBrowserTool.jsx';
import AiSetupTool from './AiSetupTool.jsx';
import AnimationTreeTool from './AnimationTreeTool.jsx';
import BuildTool from './BuildTool.jsx';
import ChiptuneTool from './ChiptuneTool.jsx';
import ConsoleTool from './ConsoleTool.jsx';
import CreateToolWizard from './CreateToolWizard.jsx';
import CurveEditorTool from './CurveEditorTool.jsx';
import DatabaseTool from './DatabaseTool.jsx';
import DialogueEditorTool from './DialogueEditorTool.jsx';
import NoiseEditorTool from './NoiseEditorTool.jsx';
import ParticleTool from './ParticleTool.jsx';
import HierarchyTool from './HierarchyTool.jsx';
import InputActionsTool from './InputActionsTool.jsx';
import PixelArtTool from './PixelArtTool.jsx';
import InspectorTool from './InspectorTool.jsx';
import ManagersSystemsTool from './ManagersSystemsTool.jsx';
import MixerTool from './MixerTool.jsx';
import MultiplayerTestTool from './MultiplayerTestTool.jsx';
import MultiplayerSettingsTool from './MultiplayerSettingsTool.jsx';
import PreferencesTool from './PreferencesTool.jsx';
import ProfilerTool from './ProfilerTool.jsx';
import ProjectSettingsTool from './ProjectSettingsTool.jsx';
import ScriptsTool from './ScriptsTool.jsx';
import SceneGraphTool from './SceneGraphTool.jsx';
import ShaderFxTool from './ShaderFxTool.jsx';
import SpriteEditorTool from './SpriteEditorTool.jsx';
import TestRunnerTool from './TestRunnerTool.jsx';
import TilemapTool from './TilemapTool.jsx';
import TimelineEditorTool from './TimelineEditorTool.jsx';
import ToolPlaceholder from './ToolPlaceholder.jsx';

export const REAL_TOOL_BODIES = {
  assets: AssetsBrowserTool,
  'ai-setup': AiSetupTool,
  'animation-tree': AnimationTreeTool,
  build: BuildTool,
  chiptune: ChiptuneTool,
  console: ConsoleTool,
  'curve-editor': CurveEditorTool,
  database: DatabaseTool,
  'dialogue-editor': DialogueEditorTool,
  'noise-editor': NoiseEditorTool,
  particles: ParticleTool,
  hierarchy: HierarchyTool,
  'input-actions': InputActionsTool,
  inspector: InspectorTool,
  'managers-systems': ManagersSystemsTool,
  mixer: MixerTool,
  'multiplayer-test': MultiplayerTestTool,
  'multiplayer-settings': MultiplayerSettingsTool,
  'pixel-art': PixelArtTool,
  'scene-graph': SceneGraphTool,
  preferences: PreferencesTool,
  profiler: ProfilerTool,
  'project-settings': ProjectSettingsTool,
  scripts: ScriptsTool,
  juicefx: ShaderFxTool,
  'sprite-editor': SpriteEditorTool,
  'test-runner': TestRunnerTool,
  tilemap: TilemapTool,
  'timeline-editor': TimelineEditorTool,
  'tool-wizard': CreateToolWizard,
};

function DeclarativeViews({ manifest, onError }) {
  const views = Array.isArray(manifest?.views) ? manifest.views : [];
  if (views.length === 0) {
    return (
      <ToolPlaceholder
        id={manifest?.id || ''}
        title={manifest?.title || 'No views'}
        reason="This declarative manifest does not declare any views."
      />
    );
  }

  return (
    <section className="panel declarative-views">
      {views.map((view, index) => {
        const key = `${view.kind || 'view'}-${index}`;
        if (view.kind === 'button') {
          return (
            <div className="tool-buttons" key={key}>
              <button
                type="button"
                disabled={!view.command}
                onClick={() => sendCommand(view.command, {})
                  .catch((failure) => onError(failure?.message || `Command '${view.command}' failed.`))}
              >
                {view.label || view.command || 'Unbound button'}
              </button>
            </div>
          );
        }

        if (view.kind === 'status') {
          return <p className="muted" key={key}>{view.label || 'Ready'}</p>;
        }

        return (
          <p className="muted" key={key}>
            {`${view.kind}: ${view.label || view.source || 'No source declared'}`}
          </p>
        );
      })}
    </section>
  );
}

export default function ToolHost() {
  const toolId = new URLSearchParams(window.location.search).get('id') || '';
  const [manifest, setManifest] = useState(null);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState('');

  // Tool windows are separate documents: inject persisted user css here the
  // same way the shell does, and re-apply when the usercss commands emit a
  // SettingsChanged payload carrying userCss/userCssEnabled.
  useEffect(() => {
    loadUserCss();
    return subscribe((envelope) => {
      if (envelope?.name !== 'SettingsChanged') return;
      const userCss = readUserCssPayload(themePayloadObject(envelope.payload));
      if (userCss) applyUserCss(userCss.css, userCss.enabled);
    });
  }, []);

  useEffect(() => {
    if (!toolId) return undefined;

    // The native drag reports where it was released. When the drop landed on
    // the editor shell, move this tool to the docked DOM host there.
    return subscribeMessages((envelope) => {
      if (envelope?.type !== 'window-drag-end' || !envelope.dock) return;
      if (manifest?.dockable === false) return;
      sendCommand('tools.host.set', { id: toolId, docked: true, dock: envelope.dock })
        .catch((failure) => setError(failure?.message || 'Dock failed.'));
    });
  }, [toolId, manifest]);

  useEffect(() => {
    if (!toolId) return;

    sendCommand('tools.list')
      .then((tools) => {
        const match = Array.isArray(tools)
          ? tools.find((tool) => tool.id === toolId)
          : null;
        setManifest(match || null);
        setLoaded(true);
      })
      .catch((failure) => setError(failure.message));
  }, [toolId]);

  const ToolBody = REAL_TOOL_BODIES[toolId];

  return (
    <>
      <WindowResizeGrips />
      <div className="tool-window">
      <header className="tool-header panel-edge" onPointerDown={raiseWindow}>
        <div className="window-drag-region" onPointerDown={beginToolWindowDrag} aria-hidden="true" />
        <span className="brand-mark" aria-hidden="true" />
        <div>
          <span className="micro-label cyan">TOOL WINDOW</span>
          <h2>{manifest?.title || toolId || 'Unknown tool'}</h2>
        </div>
        {manifest?.dockable !== false && (
        <button
          type="button"
          className="tool-header-action"
          data-window-no-drag
          title="Dock this tool into the editor shell"
          onPointerDown={(event) => event.stopPropagation()}
          onClick={() => {
            if (!toolId) return;
            sendCommand('tools.host.set', { id: toolId, docked: true })
              .catch((failure) => setError(failure?.message || 'Dock failed.'));
          }}
        >
          Dock
        </button>
        )}
        <WindowControls />
      </header>
      <main className="tool-content">
        {!toolId ? (
          <ToolPlaceholder id="" title="No tool selected" reason="Launch a tool from the editor shell." />
        ) : ToolBody ? (
          <ToolBody />
        ) : !loaded ? (
          <ToolPlaceholder id={toolId} title={toolId} reason="Loading tool manifest…" />
        ) : !manifest ? (
          <ToolPlaceholder id={toolId} title={toolId} reason="No manifest was listed for this tool id." />
        ) : manifest.surface === 'react' ? (
          <ToolPlaceholder
            id={toolId}
            title={manifest.title || toolId}
            reason="This tool declares a React surface; its custom body lands in a later Alpha task."
          />
        ) : (
          <DeclarativeViews manifest={manifest} onError={setError} />
        )}
      </main>
      {error && <footer className="launcher-error">{error}</footer>}
      </div>
    </>
  );
}
