import { useEffect, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import { applyUserCss, loadUserCss, readUserCssPayload, themePayloadObject } from '../theme.js';
import { beginWindowDrag } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';
import AssetsBrowserTool from './AssetsBrowserTool.jsx';
import AnimationTreeTool from './AnimationTreeTool.jsx';
import BuildTool from './BuildTool.jsx';
import ConsoleTool from './ConsoleTool.jsx';
import CreateToolWizard from './CreateToolWizard.jsx';
import CurveEditorTool from './CurveEditorTool.jsx';
import DatabaseTool from './DatabaseTool.jsx';
import DialogueEditorTool from './DialogueEditorTool.jsx';
import GraphEditorTool from './GraphEditorTool.jsx';
import NoiseEditorTool from './NoiseEditorTool.jsx';
import HierarchyTool from './HierarchyTool.jsx';
import InputActionsTool from './InputActionsTool.jsx';
import InspectorTool from './InspectorTool.jsx';
import ManagersSystemsTool from './ManagersSystemsTool.jsx';
import PreferencesTool from './PreferencesTool.jsx';
import ScriptsTool from './ScriptsTool.jsx';
import SceneGraphTool from './SceneGraphTool.jsx';
import ShaderFxTool from './ShaderFxTool.jsx';
import ShaderPreviewTool from './ShaderPreviewTool.jsx';
import SpriteEditorTool from './SpriteEditorTool.jsx';
import TilemapTool from './TilemapTool.jsx';
import TimelineEditorTool from './TimelineEditorTool.jsx';
import ToolPlaceholder from './ToolPlaceholder.jsx';

const REAL_TOOL_BODIES = {
  assets: AssetsBrowserTool,
  'animation-tree': AnimationTreeTool,
  build: BuildTool,
  console: ConsoleTool,
  'curve-editor': CurveEditorTool,
  database: DatabaseTool,
  'dialogue-editor': DialogueEditorTool,
  'graph-editor': GraphEditorTool,
  'noise-editor': NoiseEditorTool,
  hierarchy: HierarchyTool,
  'input-actions': InputActionsTool,
  inspector: InspectorTool,
  'managers-systems': ManagersSystemsTool,
  'scene-graph': SceneGraphTool,
  preferences: PreferencesTool,
  scripts: ScriptsTool,
  juicefx: ShaderFxTool,
  'shader-preview': ShaderPreviewTool,
  'sprite-editor': SpriteEditorTool,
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
      <header className="tool-header panel-edge">
        <div className="window-drag-region" onPointerDown={beginWindowDrag} aria-hidden="true" />
        <span className="brand-mark" aria-hidden="true" />
        <div>
          <span className="micro-label cyan">TOOL WINDOW</span>
          <h2>{manifest?.title || toolId || 'Unknown tool'}</h2>
        </div>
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
