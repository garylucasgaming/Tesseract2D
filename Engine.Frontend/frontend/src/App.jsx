import EditorShell from './components/EditorShell.jsx';
import Launcher from './components/Launcher.jsx';
import ToolHost from './components/ToolHost.jsx';

function UnknownMode({ mode }) {
  return (
    <div className="route-fallback panel">
      <span className="panel-kicker">UNKNOWN MODE</span>
      <h2>No route for “{mode || '(none)'}”</h2>
      <p className="muted">Load this page with ?mode=launcher, ?mode=editor, or ?mode=tool&amp;id=&lt;tool&gt;.</p>
    </div>
  );
}

export default function App() {
  const mode = new URLSearchParams(window.location.search).get('mode');

  if (mode === 'launcher') return <Launcher />;
  if (mode === 'editor') return <EditorShell />;
  if (mode === 'tool') return <ToolHost />;
  return <UnknownMode mode={mode} />;
}
