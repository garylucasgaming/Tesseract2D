import { useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';
import { beginWindowDrag } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';

const EMPTY_FORM = { parentDirectory: '', projectName: '', platforms: 'Desktop' };

export default function Launcher() {
  const [recent, setRecent] = useState([]);
  const [settingsVersion, setSettingsVersion] = useState(null);
  const [openPath, setOpenPath] = useState('');
  const [form, setForm] = useState(EMPTY_FORM);
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  const refresh = useCallback(async () => {
    const [settings, projects] = await Promise.all([
      sendCommand('settings.load'),
      sendCommand('project.recent'),
    ]);
    setSettingsVersion(settings?.schemaVersion ?? null);
    setRecent(Array.isArray(projects) ? projects : []);
  }, []);

  useEffect(() => {
    refresh().catch((failure) => setError(failure.message));
  }, [refresh]);

  async function run(action, successMessage) {
    setError('');
    setStatus('');
    try {
      const result = await action();
      if (successMessage) setStatus(successMessage(result));
      await refresh();
      return result;
    } catch (failure) {
      setError(failure.message);
      return null;
    }
  }

  async function openProject(path) {
    if (!path.trim()) {
      setError('Enter a project root path.');
      return;
    }

    const result = await run(
      () => sendCommand('project.open', { rootPath: path.trim() }),
      () => `Opened ${path.trim()}`,
    );
    if (result) setOpenPath('');
  }

  async function createProject(event) {
    event.preventDefault();
    if (!form.parentDirectory.trim() || !form.projectName.trim()) {
      setError('A parent directory and project name are required.');
      return;
    }

    const targetPlatforms = form.platforms
      .split(',')
      .map((platform) => platform.trim())
      .filter(Boolean);
    const result = await run(
      () => sendCommand('project.create', {
        parentDirectory: form.parentDirectory.trim(),
        projectName: form.projectName.trim(),
        targetPlatforms,
      }),
      (info) => `Created ${info?.name || form.projectName.trim()}`,
    );
    if (result) setForm(EMPTY_FORM);
  }

  async function deleteProject(path) {
    const confirmed = window.confirm(
      `Move "${path}" to the Recycle Bin?\nRecovery is not guaranteed once the Recycle Bin is emptied.`,
    );
    if (!confirmed) return;

    await run(
      () => sendCommand('project.delete', { rootPath: path }),
      () => `Moved to Recycle Bin: ${path}`,
    );
  }

  return (
    <>
      <WindowResizeGrips />
      <div className="launcher">
      <header className="header-bar panel-edge" onPointerDown={beginWindowDrag}>
        <div className="brand-lockup">
          <span className="brand-mark" aria-hidden="true" />
          <div>
            <div className="brand-title">TESSERACT<span>2D</span></div>
            <div className="brand-subtitle">PROJECT LAUNCHER</div>
          </div>
        </div>
        <div className="header-status">
          <span className="status-dot" />
          <span>{settingsVersion === null ? 'SETTINGS LOADING' : `SETTINGS v${settingsVersion}`}</span>
        </div>
        <WindowControls />
      </header>

      <main className="launcher-grid">
        <section className="panel launcher-recent">
          <div className="panel-header inline">
            <div>
              <span className="panel-kicker">RECENT</span>
              <h2>PROJECTS</h2>
            </div>
            <button className="menu-button" type="button" onClick={() => refresh().catch((failure) => setError(failure.message))}>
              Refresh
            </button>
          </div>

          {recent.length === 0 ? (
            <p className="muted empty-note">No recent projects yet. Open one below or create a new project.</p>
          ) : (
            <div className="recent-list">
              {recent.map((project) => (
                <div className="recent-row" key={project.path}>
                  <div>
                    <strong>{project.name || project.path}</strong>
                    <span className="muted recent-path">{project.path}</span>
                  </div>
                  <div className="recent-actions">
                    <button type="button" onClick={() => openProject(project.path)}>Open</button>
                    <button type="button" className="danger-button" onClick={() => deleteProject(project.path)}>
                      Recycle
                    </button>
                  </div>
                </div>
              ))}
            </div>
          )}

          <p className="micro-label disposal-note">
            Recycle moves the folder to the Windows Recycle Bin when available; recovery is not guaranteed.
          </p>
        </section>

        <div className="launcher-forms">
          <section className="panel">
            <div className="panel-header">
              <span className="panel-kicker">EXISTING</span>
              <h2>OPEN BY PATH</h2>
            </div>
            <label className="launcher-field">
              <span className="micro-label">PROJECT ROOT</span>
              <input
                type="text"
                value={openPath}
                placeholder="C:\\Projects\\MyGame"
                onChange={(event) => setOpenPath(event.target.value)}
              />
            </label>
            <button type="button" className="primary-button" onClick={() => openProject(openPath)}>
              Open Project
            </button>
          </section>

          <section className="panel">
            <div className="panel-header">
              <span className="panel-kicker">NEW</span>
              <h2>CREATE PROJECT</h2>
            </div>
            <form onSubmit={createProject} className="launcher-form">
              <label className="launcher-field">
                <span className="micro-label">PARENT DIRECTORY</span>
                <input
                  type="text"
                  value={form.parentDirectory}
                  placeholder="C:\\Projects"
                  onChange={(event) => setForm({ ...form, parentDirectory: event.target.value })}
                />
              </label>
              <label className="launcher-field">
                <span className="micro-label">PROJECT NAME</span>
                <input
                  type="text"
                  value={form.projectName}
                  placeholder="MyGame"
                  onChange={(event) => setForm({ ...form, projectName: event.target.value })}
                />
              </label>
              <label className="launcher-field">
                <span className="micro-label">TARGET PLATFORMS</span>
                <input
                  type="text"
                  value={form.platforms}
                  onChange={(event) => setForm({ ...form, platforms: event.target.value })}
                />
              </label>
              <button type="submit" className="primary-button">Create Project</button>
            </form>
          </section>
        </div>
      </main>

      <footer className="launcher-status">
        <span className="cyan">{status || 'READY'}</span>
        {error && <span className="launcher-error">{error}</span>}
      </footer>
      </div>
    </>
  );
}
