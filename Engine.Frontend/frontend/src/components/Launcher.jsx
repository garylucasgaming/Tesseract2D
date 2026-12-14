import { useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';
import { beginWindowDrag } from '../windowControls.js';
import WindowControls from './WindowControls.jsx';
import WindowResizeGrips from './WindowResizeGrips.jsx';

const EMPTY_FORM = { parentDirectory: '', projectName: '', platforms: [], aiSetup: false };

export default function Launcher() {
  const [recent, setRecent] = useState([]);
  const [settingsVersion, setSettingsVersion] = useState(null);
  const [form, setForm] = useState(EMPTY_FORM);
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');
  // Canonical build targets from the backend; null until the list arrives so the
  // form can show a loading state instead of assuming the Desktop default.
  const [buildTargets, setBuildTargets] = useState(null);
  const [targetsError, setTargetsError] = useState('');

  useEffect(() => {
    let active = true;
    // The request/response round trip can get lost while the window opens, so
    // the load runs under a watchdog: if nothing settles within 10 seconds the
    // form surfaces a recoverable error instead of "Loading build targets…".
    let timer = 0;
    const settle = () => {
      active = false;
      clearTimeout(timer);
    };
    timer = setTimeout(() => {
      if (active) {
        active = false;
        setTargetsError('The build target list did not load. The editor may be busy.');
      }
    }, 10000);
    sendCommand('build.targets.list')
      .then((dto) => {
        const wasActive = active;
        settle();
        if (!wasActive) return;
        setBuildTargets(Array.isArray(dto?.targets) ? dto.targets : []);
      })
      .catch((failure) => {
        const wasActive = active;
        settle();
        if (!wasActive) return;
        setTargetsError(failure.message || 'Could not load build targets.');
      });
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, []);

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
    const trimmed = path.trim();
    if (!trimmed) return;

    await run(
      () => sendCommand('project.open', { rootPath: trimmed }),
      () => `Opened ${trimmed}`,
    );
  }

  // Native folder picker via the backend shell seam; null/empty means the
  // user cancelled the dialog, which is a silent no-op.
  async function pickFolderPath() {
    try {
      const result = await sendCommand('project.pickFolder');
      return typeof result?.path === 'string' && result.path ? result.path : null;
    } catch (failure) {
      setError(failure.message || 'Could not open the folder picker.');
      return null;
    }
  }

  async function browseForOpen() {
    const path = await pickFolderPath();
    if (path) await openProject(path);
  }

  async function browseForParentDirectory() {
    const path = await pickFolderPath();
    if (path) setForm((current) => ({ ...current, parentDirectory: path }));
  }

  async function createProject(event) {
    event.preventDefault();
    if (!form.parentDirectory.trim() || !form.projectName.trim()) {
      setError('A parent directory and project name are required.');
      return;
    }

    if (buildTargets === null) {
      setError(targetsError || 'Build targets are still loading.');
      return;
    }
    const knownIds = new Set(buildTargets.map((target) => target.id));
    const targetPlatforms = form.platforms.filter((id) => knownIds.has(id));
    if (!targetPlatforms.length) {
      setError('Select at least one build target.');
      return;
    }
    // The AI setup opt-in is only sent when checked; the backend defaults to off.
    const input = {
      parentDirectory: form.parentDirectory.trim(),
      projectName: form.projectName.trim(),
      targetPlatforms,
    };
    if (form.aiSetup) input.aiSetup = true;
    const result = await run(
      () => sendCommand('project.create', input),
      (info) => `Created ${info?.name || form.projectName.trim()}`,
    );
    if (result) {
      // A hard setup failure throws and surfaces through run(); a soft one
      // rides the DTO as an aiSetup result object.
      const setup = result.aiSetup;
      if (setup && setup.success === false) {
        setError(setup.message || 'AI tools setup failed. You can retry from the editor toolbar.');
      }
      setForm(EMPTY_FORM);
    }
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

  function togglePlatform(targetId) {
    setForm((current) => ({
      ...current,
      platforms: current.platforms.includes(targetId)
        ? current.platforms.filter((id) => id !== targetId)
        : [...current.platforms, targetId],
    }));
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
                    {Array.isArray(project.targetPlatforms) && project.targetPlatforms.length > 0 && (
                      <div className="recent-targets">
                        {project.targetPlatforms.map((platform, index) => (
                          <span className="recent-target-badge" key={`${platform}-${index}`}>
                            {platform}
                          </span>
                        ))}
                      </div>
                    )}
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
              <h2>OPEN PROJECT</h2>
            </div>
            <button type="button" className="primary-button" onClick={browseForOpen}>
              Open Project…
            </button>
            <p className="micro-label muted">Opens a native folder picker; the chosen folder must contain a Tesseract2D project.</p>
          </section>

          <section className="panel">
            <div className="panel-header">
              <span className="panel-kicker">NEW</span>
              <h2>CREATE PROJECT</h2>
            </div>
            <form onSubmit={createProject} className="launcher-form">
              <label className="launcher-field">
                <span className="micro-label">PARENT DIRECTORY</span>
                <div className="launcher-browse-row">
                  <input
                    type="text"
                    value={form.parentDirectory}
                    placeholder="C:\\Projects"
                    onChange={(event) => setForm({ ...form, parentDirectory: event.target.value })}
                  />
                  <button type="button" onClick={browseForParentDirectory}>
                    Browse…
                  </button>
                </div>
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
              <div className="launcher-field">
                <span className="micro-label">BUILD TARGETS</span>
                {buildTargets === null ? (
                  <span className="muted">Loading build targets…</span>
                ) : (
                  <div className="launcher-targets" role="group" aria-label="Build targets">
                    {buildTargets.map((target) => (
                      <label
                        className={`launcher-target${form.platforms.includes(target.id) ? ' is-selected' : ''}`}
                        key={target.id}
                      >
                        <input
                          type="checkbox"
                          value={target.id}
                          checked={form.platforms.includes(target.id)}
                          aria-label={`Build target ${target.title}`}
                          onChange={() => togglePlatform(target.id)}
                        />
                        <span className="launcher-target-copy">
                          <span className="launcher-target-title">{target.title}</span>
                          {!target.available && (
                            <span className="launcher-target-reason">
                              {target.unavailableReason || 'Unavailable for this setup.'}
                            </span>
                          )}
                        </span>
                      </label>
                    ))}
                  </div>
                )}
                {targetsError && <span className="launcher-target-error">{targetsError}</span>}
              </div>
              <div className="launcher-field">
                <span className="micro-label">AI TOOLS</span>
                <label className={`launcher-target${form.aiSetup ? ' is-selected' : ''}`}>
                  <input
                    type="checkbox"
                    checked={form.aiSetup}
                    aria-label="Set up AI tools (MCP/CLI)"
                    onChange={(event) => setForm({ ...form, aiSetup: event.target.checked })}
                  />
                  <span className="launcher-target-copy">
                    <span className="launcher-target-title">Set Up AI Tools (MCP/CLI)</span>
                  </span>
                </label>
              </div>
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
