import EditorShell from './components/EditorShell.jsx';
import ErrorBoundary from './components/ErrorBoundary.jsx';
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

  // Every route gets a boundary: a render crash in one webview must show a
  // message and reach the session log instead of a blank, silent window.
  if (mode === 'launcher') return <ErrorBoundary><Launcher /></ErrorBoundary>;
  if (mode === 'editor') return <ErrorBoundary><EditorShell /></ErrorBoundary>;
  if (mode === 'tool') return <ErrorBoundary><ToolHost /></ErrorBoundary>;
  return <UnknownMode mode={mode} />;
}
