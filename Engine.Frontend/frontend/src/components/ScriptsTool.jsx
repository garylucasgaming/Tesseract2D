import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const SCRIPT_KINDS = [
  { value: 'Script', label: 'Script' },
  { value: 'Component', label: 'Component' },
  { value: 'DataComponent', label: 'Data Component' },
  { value: 'SystemComponent', label: 'System' },
  { value: 'Manager', label: 'Manager' },
  { value: 'Font', label: 'Font (.spritefont)' },
];

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

function normalizeFolder(value) {
  return String(value || '').trim().replace(/^\/+|\/+$/g, '');
}

export default function ScriptsTool() {
  const [kind, setKind] = useState('Script');
  const [className, setClassName] = useState('');
  const [folder, setFolder] = useState('Content/Assets/Scripts');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [createdPaths, setCreatedPaths] = useState([]);
  const [codeStatus, setCodeStatus] = useState('');
  const [folderInfo, setFolderInfo] = useState(null);
  const folderRef = useRef(folder);

  const checkFolder = useCallback((target) => {
    const relative = normalizeFolder(target);
    if (!relative) {
      setFolderInfo({ ok: false, message: 'Enter a project folder path.' });
      return;
    }
    sendCommand('files.list', { relativePath: relative })
      .then((listing) => {
        setFolderInfo({
          ok: true,
          message: `${Array.isArray(listing?.entries) ? listing.entries.length : 0} entries`,
        });
      })
      .catch(() => {
        setFolderInfo({ ok: false, message: 'Folder does not exist yet.' });
      });
  }, []);

  useEffect(() => {
    folderRef.current = folder;
  }, [folder]);

  useEffect(() => {
    const stop = subscribe((envelope) => {
      if (envelope?.name === 'ProjectFilesChanged') {
        if (folderRef.current) checkFolder(folderRef.current);
      }
    });
    return stop;
  }, [checkFolder]);

  useEffect(() => {
    checkFolder(folder);
  }, [checkFolder, folder]);

  const create = useCallback(async () => {
    const name = className.trim();
    const relative = normalizeFolder(folder);
    if (!name) {
      setError('Enter a class or asset name.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      const dto = await sendCommand('files.createScript', {
        relativePath: relative,
        kind,
        className: name,
      });
      const createdPath = dto?.path || '';
      if (createdPath) {
        // The Assets browser reacts to the same event; this call also carries the
        // navigate payload that makes it jump to the folder and select the file.
        await sendCommand('assets.navigate', { relativePath: createdPath }).catch(() => {});
        setCreatedPaths((previous) => [createdPath, ...previous].slice(0, 8));
      }
      setClassName('');
      checkFolder(relative);
    } catch (failure) {
      setError(failureMessage(failure, `Failed to create the ${kind} file.`));
    } finally {
      setBusy(false);
    }
  }, [checkFolder, className, folder, kind]);

  // A27/A28: the "Created at" entry is a button that raises the Assets tool and
  // navigates it to the file (auto-navigation also happens through the event).
  const revealInAssets = useCallback(async (createdPath) => {
    try {
      await sendCommand('tools.open', { id: 'assets' });
    } catch {
      // A closed/hidden Assets window may refuse to open while playing; the
      // navigate event still reaches any open instance.
    }
    try {
      await sendCommand('assets.navigate', { relativePath: createdPath });
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, `Failed to locate '${createdPath}' in the Assets browser.`));
    }
  }, []);

  const openCodeProject = useCallback(async () => {
    setBusy(true);
    try {
      const dto = await sendCommand('project.openCode', {});
      setCodeStatus(dto?.message || 'Code project opened with the operating system shell.');
      setError('');
    } catch (failure) {
      setCodeStatus('');
      setError(failureMessage(failure, 'Failed to open the code project.'));
    } finally {
      setBusy(false);
    }
  }, []);

  return (
    <section className="panel scripts-tool" aria-label="Scripts tool">
      <span className="micro-label cyan">NEW PROJECT SCRIPT</span>
      <div className="scripts-body">
        <div className="scripts-form-column">
          <div className="scripts-form">
            <label className="inspector-field">
              <span className="inspector-label">Kind</span>
              <select
                aria-label="Script kind"
                value={kind}
                disabled={busy}
                onChange={(event) => setKind(event.target.value)}
              >
                {SCRIPT_KINDS.map((entry) => (
                  <option key={entry.value} value={entry.value}>{entry.label}</option>
                ))}
              </select>
            </label>

            <label className="inspector-field">
              <span className="inspector-label">
                {kind === 'Font' ? 'Font asset name' : 'Class name'}
              </span>
              <input
                type="text"
                aria-label="Script class name"
                value={className}
                disabled={busy}
                placeholder={kind === 'Font' ? 'HudFont' : 'NewBehaviour'}
                onChange={(event) => setClassName(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key !== 'Enter') return;
                  event.preventDefault();
                  void create();
                }}
              />
            </label>

            <label className="inspector-field">
              <span className="inspector-label">Target folder</span>
              <input
                type="text"
                aria-label="Script target folder"
                value={folder}
                disabled={busy}
                onChange={(event) => setFolder(event.target.value)}
              />
              <span className="muted" role="status" aria-label="Target folder status">
                {folderInfo?.message || ''}
              </span>
            </label>

            <button
              type="button"
              className="inspector-add"
              aria-label="Create script"
              disabled={busy || !className.trim()}
              onClick={() => void create()}
            >
              {busy ? 'CREATING…' : 'Create'}
            </button>
          </div>

          {error && <p className="inspector-error">{error}</p>}
        </div>

        <div className="scripts-side-column">
          <button
            type="button"
            className="scripts-open-code"
            aria-label="Open code project"
            disabled={busy}
            onClick={() => void openCodeProject()}
          >
            Open code project
          </button>
          <p className="muted" role="status" aria-label="Code project status">
            {codeStatus || 'Opens the project .sln (or gameplay .csproj) in your associated IDE.'}
          </p>

          <span className="micro-label cyan">CREATED</span>
          {createdPaths.length === 0 ? (
            <p className="muted">Nothing created yet this session.</p>
          ) : (
            <ul className="scripts-created-list">
              {createdPaths.map((path) => (
                <li key={path}>
                  <button
                    type="button"
                    className="scripts-created-path"
                    aria-label={`Show ${path} in the Assets browser`}
                    onClick={() => void revealInAssets(path)}
                  >
                    {path}
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </section>
  );
}
