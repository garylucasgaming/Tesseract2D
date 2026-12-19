import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);

// Alpha import cap, mirrored from the backend's files.import limit.
const MAX_IMPORT_BYTES = 64 * 1024 * 1024;

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function bufferToBase64(buffer) {
  const bytes = new Uint8Array(buffer);
  let binary = '';
  const chunkSize = 0x8000;
  for (let index = 0; index < bytes.length; index += chunkSize) {
    binary += String.fromCharCode.apply(null, bytes.subarray(index, index + chunkSize));
  }
  return btoa(binary);
}

function parentPath(path) {
  const normalized = String(path || '').replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
  const segments = normalized.split('/').filter(Boolean);
  if (segments.length <= 1) return '';
  segments.pop();
  return segments.join('/');
}

function joinPath(parent, name) {
  const segment = String(name || '').trim().replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
  if (!segment || segment === '.' || segment === '..' || segment.includes('/')) return '';
  return parent ? `${parent}/${segment}` : segment;
}

function pathLabel(path) {
  return path ? `${path}/` : 'project root';
}

function isScene(entry) {
  return /\.scene$/i.test(String(entry?.name || ''));
}

function menuDirectory(entry) {
  if (!entry) return '';
  return entry.kind === 'folder' ? entry.path : parentPath(entry.path);
}

function assetIcon(entry) {
  const kind = String(entry?.kind || '').toLowerCase();
  const name = String(entry?.name || '');
  // Stroke color per icon kind lives in styles.css (theme tokens), keyed by
  // these modifier classes.
  let iconClass = 'asset-tree-icon--generic';
  let shape = 'M3 2h10v12H3z';

  if (kind === 'folder') {
    iconClass = 'asset-tree-icon--folder';
    shape = 'M2 4h5l2 2h5v8H2z';
  } else if (isScene(entry)) {
    iconClass = 'asset-tree-icon--scene';
    shape = 'M3 2l9 6-9 6z';
  } else if (/\.(cs|csproj|sln)$/i.test(name)) {
    iconClass = 'asset-tree-icon--script';
    shape = 'M4 2h6l3 3v9H4zM10 2v3h3';
  } else if (/\.(db|json|yaml|yml|xml)$/i.test(name)) {
    iconClass = 'asset-tree-icon--data';
    shape = 'M3 3c0-1 10-1 10 0v10c0 1-10 1-10 0zM3 8c0-1 10-1 10 0';
  } else if (/\.(png|jpg|jpeg|bmp|tga)$/i.test(name)) {
    iconClass = 'asset-tree-icon--image';
    shape = 'M2 3h12v10H2zM2 10l3-3 3 3 3-4 3 4';
  }

  return (
    <svg className={`asset-tree-icon ${iconClass}`} viewBox="0 0 16 16" aria-hidden="true" focusable="false">
      <path d={shape} fill="none" strokeWidth="1.4" strokeLinejoin="round" />
    </svg>
  );
}

function dropHasFiles(event) {
  return Array.from(event.dataTransfer?.types || []).includes('Files');
}

export default function AssetsBrowserTool() {
  const [relativePath, setRelativePath] = useState('');
  const [entries, setEntries] = useState([]);
  const [treeCache, setTreeCache] = useState({});
  // Mirror for callbacks that must read the cache without re-subscribing the
  // event pump on every refresh write.
  const treeCacheRef = useRef(treeCache);

  useEffect(() => {
    treeCacheRef.current = treeCache;
  }, [treeCache]);
  const [expanded, setExpanded] = useState(() => new Set());
  const [selectedPath, setSelectedPath] = useState('');
  const [selectedEntry, setSelectedEntry] = useState(null);
  const [preview, setPreview] = useState(null);
  const [menu, setMenu] = useState(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [importing, setImporting] = useState(0);
  const mountedRef = useRef(true);
  const requestRef = useRef(0);
  const relativePathRef = useRef('');
  const selectedPathRef = useRef('');

  const refresh = useCallback(async (preferredPath, preferredSelection) => {
    const request = ++requestRef.current;
    setBusy(true);
    try {
      const target = preferredPath === undefined ? relativePathRef.current : preferredPath;
      const wantedSelection = preferredSelection === undefined
        ? selectedPathRef.current
        : preferredSelection;
      const listing = await sendCommand('files.list', { relativePath: target });
      if (!mountedRef.current || request !== requestRef.current) return;

      const resolved = listing?.relativePath ?? target ?? '';
      const nextEntries = Array.isArray(listing?.entries) ? listing.entries : [];
      relativePathRef.current = resolved;
      setRelativePath(resolved);
      setEntries(nextEntries);
      setTreeCache((previous) => ({ ...previous, [resolved]: nextEntries }));

      const selected = nextEntries.find((entry) => entry.path === wantedSelection) || null;
      if (selected) {
        selectedPathRef.current = selected.path;
        setSelectedPath(selected.path);
        setSelectedEntry(selected);
        if (selected.kind !== 'folder') {
          const previewTarget = selected.path;
          sendCommand('files.preview', { relativePath: previewTarget })
            .then((dto) => {
              if (!mountedRef.current || selectedPathRef.current !== previewTarget) return;
              setPreview(dto ?? null);
            })
            .catch(() => {
              if (!mountedRef.current || selectedPathRef.current !== previewTarget) return;
              setPreview(null);
            });
        } else {
          setPreview(null);
        }
      } else {
        selectedPathRef.current = '';
        setSelectedPath('');
        setSelectedEntry(null);
        setPreview(null);
      }
      setError('');
      return true;
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, 'Failed to list project assets.'));
      }
      return false;
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, []);

  const breadcrumbs = useMemo(() => {
    const result = [{ label: 'project root', path: '' }];
    let current = '';
    for (const segment of String(relativePath || '').split('/').filter(Boolean)) {
      current = current ? `${current}/${segment}` : segment;
      result.push({ label: segment, path: current });
    }
    return result;
  }, [relativePath]);

  const selectEntry = useCallback((entry) => {
    selectedPathRef.current = entry.path;
    setSelectedPath(entry.path);
    setSelectedEntry(entry);
    setError('');
    if (entry.kind === 'folder') {
      setPreview(null);
      return;
    }

    const requested = entry.path;
    sendCommand('files.preview', { relativePath: requested })
      .then((dto) => {
        if (!mountedRef.current || selectedPathRef.current !== requested) return;
        setPreview(dto ?? null);
      })
      .catch((failure) => {
        if (!mountedRef.current || selectedPathRef.current !== requested) return;
        setPreview(null);
        setError(failureMessage(failure, `Failed to preview '${entry.name}'.`));
      });
  }, []);

  const navigate = useCallback(async (path, selection = '') => {
    setMenu(null);
    setPreview(null);
    setError('');
    await refresh(path, selection);
  }, [refresh]);

  const loadChildren = useCallback(async (path) => {
    const listing = await sendCommand('files.list', { relativePath: path });
    const children = Array.isArray(listing?.entries) ? listing.entries : [];
    setTreeCache((previous) => ({ ...previous, [path]: children }));
    return children;
  }, []);

  // Backend event pump: refreshes the tree on project-file changes and honors
  // assets.navigate payloads so other tools (Scripts) can jump here.
  const navigateToEntry = useCallback(async (entryPath) => {
    if (!entryPath) return;
    const separator = entryPath.lastIndexOf('/');
    const folder = separator > 0 ? entryPath.slice(0, separator) : '';

    // Two things must hold for the target to be VISIBLE in the tree: every
    // ancestor is in `expanded` (renderTreeRows recurses only through expanded
    // folders) and every ancestor has a treeCache listing (rows render strictly
    // from cached listings, which normally only toggleFolder populates).
    // Load missing listings first — loadChildren writes treeCache directly,
    // without the request-sequence guard, so these survive the root refresh
    // being superseded on a fresh mount.
    const ancestors = [''];
    let current = '';
    for (const segment of folder.split('/').filter(Boolean)) {
      current = current ? `${current}/${segment}` : segment;
      if (current !== folder) ancestors.push(current);
    }
    for (const ancestor of ancestors) {
      if (Array.isArray(treeCacheRef.current[ancestor])) {
        continue;
      }

      try {
        await loadChildren(ancestor);
      } catch (failure) {
        // A failed ancestor listing (transient IO, window closing mid-mount)
        // must not abort the whole navigation: continue with what loaded,
        // surface the error, and still jump — breadcrumbs/preview remain
        // correct even if a row is missing.
        setError(failureMessage(failure, 'Failed to load the folder tree for navigation.'));
        break;
      }
    }

    setExpanded((previous) => {
      const next = new Set(previous);
      for (const ancestor of ancestors) {
        if (ancestor) next.add(ancestor);
      }
      next.add(folder);
      return next;
    });
    void navigate(folder, entryPath);
  }, [loadChildren, navigate]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      // A27: cross-tool navigation — a payload with { path, action: 'navigate' }
      // jumps to the containing folder and selects the entry.
      const navigatePath = envelope?.payload?.action === 'navigate'
        ? String(envelope.payload?.path || '')
        : '';
      if (navigatePath) {
        void navigateToEntry(navigatePath);
        return;
      }
      refresh();
    });

    // Open inside the project's Assets folder by default — every new project
    // and template seeds Content/Assets as the assets root, and there is rarely
    // a reason to browse elsewhere (the breadcrumbs and "open containing
    // folder" still reach the rest). Older projects without it fall back to
    // the content root, then the project root.
    void refresh('Content/Assets').then((listed) => {
      if (!listed && mountedRef.current) {
        void refresh('Content').then((contentListed) => {
          if (!contentListed && mountedRef.current) void refresh('');
        });
      }
    });

    // The tool window may have been opened BY a navigation request; that event
    // was published before this webview mounted, so it was missed. Consume any
    // pending target the backend kept for exactly this case.
    sendCommand('assets.pendingNavigate', {})
      .then((dto) => {
        const pendingPath = String(dto?.relativePath || '');
        if (!mountedRef.current || !pendingPath) return;
        void navigateToEntry(pendingPath);
      })
      .catch(() => { });

    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [navigateToEntry, refresh]);

  const toggleFolder = useCallback(async (entry) => {
    if (expanded.has(entry.path)) {
      setExpanded((previous) => {
        const next = new Set(previous);
        next.delete(entry.path);
        return next;
      });
      return;
    }

    if (!Object.prototype.hasOwnProperty.call(treeCache, entry.path)) {
      try {
        await loadChildren(entry.path);
      } catch (failure) {
        setError(failureMessage(failure, 'Failed to load child folders.'));
        return;
      }
    }

    setExpanded((previous) => new Set(previous).add(entry.path));
  }, [expanded, loadChildren, treeCache]);

  const runEntryCommand = useCallback(async (id, payload, fallback) => {
    setMenu(null);
    try {
      await sendCommand(id, payload);
      setError('');
      await refresh(relativePathRef.current, '');
    } catch (failure) {
      setError(failureMessage(failure, fallback));
    }
  }, [refresh]);

  const openEntry = useCallback(async (entry) => {
    if (!entry) return;
    setMenu(null);
    if (entry.kind === 'folder') {
      await navigate(entry.path, '');
      return;
    }

    try {
      if (isScene(entry)) {
        await sendCommand('scene.activate', { scenePath: entry.path });
        setError('');
      } else {
        await sendCommand('files.open', { relativePath: entry.path });
        setError('');
      }
    } catch (failure) {
      setError(failureMessage(failure, `Failed to open '${entry.name}'.`));
    }
  }, [navigate]);

  const openContextMenu = useCallback((event, entry) => {
    event.preventDefault();
    event.stopPropagation();
    selectEntry(entry);
    setMenu({ x: event.clientX, y: event.clientY, entry });
  }, [selectEntry]);

  const createNamedEntry = useCallback(async (id, promptLabel, fallback) => {
    if (!menu) return;
    const name = window.prompt(promptLabel, 'NewName');
    if (!name || !name.trim()) {
      setMenu(null);
      return;
    }
    const relative = joinPath(menuDirectory(menu.entry), name);
    if (!relative) {
      setMenu(null);
      setError('Enter a single file or folder name without path separators.');
      return;
    }
    await runEntryCommand(id, { relativePath: relative }, fallback);
  }, [menu, runEntryCommand]);

  // WinForms project-explorer parity (A25): the "C#" submenu and New Font item
  // create one file from the repository template via files.createScript. The
  // className becomes the file name; the backend validates and substitutes it
  // into the template.
  const createScriptEntry = useCallback(async (kind, promptLabel) => {
    if (!menu) return;
    const name = window.prompt(promptLabel, 'NewName');
    if (!name || !name.trim()) {
      setMenu(null);
      return;
    }
    await runEntryCommand(
      'files.createScript',
      { relativePath: menuDirectory(menu.entry), kind, className: name.trim() },
      `Failed to create the ${kind} file.`);
  }, [menu, runEntryCommand]);

  const renameEntry = useCallback(async () => {
    if (!menu?.entry) return;
    const name = window.prompt('New name', menu.entry.name);
    if (!name || !name.trim()) {
      setMenu(null);
      return;
    }
    await runEntryCommand(
      'files.rename',
      { relativePath: menu.entry.path, newName: name.trim() },
      'Failed to rename the project entry.');
  }, [menu, runEntryCommand]);

  const deleteEntry = useCallback(async () => {
    if (!menu?.entry) return;
    const accepted = window.confirm(`Send '${menu.entry.name}' to the recycle bin?`);
    if (!accepted) {
      setMenu(null);
      return;
    }
    await runEntryCommand(
      'files.delete',
      { relativePath: menu.entry.path },
      'Failed to delete the project entry.');
  }, [menu, runEntryCommand]);

  const revealEntry = useCallback(async () => {
    if (!menu?.entry) return;
    await runEntryCommand(
      'files.reveal',
      { relativePath: menu.entry.path },
      'Failed to reveal the project entry.');
  }, [menu, runEntryCommand]);

  // Explorer drag-and-drop import (A19): files dropped anywhere in the browser
  // import into the browsed folder; folder rows import into that folder. Content
  // is read in the webview and sent as base64 because WebView2 File objects do
  // not expose source paths. The backend auto-renames collisions and reports the
  // final path, which becomes the selection.
  const importFiles = useCallback(async (fileList, targetFolder) => {
    const files = Array.from(fileList || []);
    if (files.length === 0) return;
    setMenu(null);
    setError('');
    setImporting(files.length);
    try {
      let lastPath = '';
      for (const file of files) {
        if (file.size > MAX_IMPORT_BYTES) {
          throw new Error(`'${file.name}' exceeds the 64 MB Alpha import limit.`);
        }

        const target = joinPath(targetFolder, file.name);
        if (!target) {
          throw new Error(`'${file.name}' is not a valid single file name.`);
        }

        const contentBase64 = bufferToBase64(await file.arrayBuffer());
        const result = await sendCommand('files.import', { relativePath: target, contentBase64 });
        lastPath = result?.relativePath || lastPath;
      }

      setError('');
      await refresh(targetFolder, lastPath);
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to import the dropped files.'));
    } finally {
      if (mountedRef.current) setImporting(0);
    }
  }, [refresh]);

  const handleBrowserDragOver = useCallback((event) => {
    if (!dropHasFiles(event)) return;
    event.preventDefault();
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy';
  }, []);

  const handleBrowserDrop = useCallback((event) => {
    if (!dropHasFiles(event) || !event.dataTransfer.files?.length) return;
    event.preventDefault();
    void importFiles(event.dataTransfer.files, relativePathRef.current);
  }, [importFiles]);

  const renderTreeRows = useCallback((parent, depth) => {
    const cached = Array.isArray(treeCache[parent]) ? treeCache[parent] : [];

    return cached.map((entry) => {
      const isFolder = entry.kind === 'folder';
      const isExpanded = isFolder && expanded.has(entry.path);
      const classes = ['asset-tree-row'];
      if (entry.path === selectedPath) classes.push('asset-selected');

      return (
        <Fragment key={entry.path}>
          <li
            className={classes.join(' ')}
            style={{ paddingLeft: `${depth * 12}px` }}
            onContextMenu={(event) => openContextMenu(event, entry)}
            onDoubleClick={() => openEntry(entry)}
            onDragOver={isFolder ? (event) => {
              if (!dropHasFiles(event)) return;
              event.preventDefault();
              event.stopPropagation();
              if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy';
            } : undefined}
            onDrop={isFolder ? (event) => {
              if (!dropHasFiles(event) || !event.dataTransfer.files?.length) return;
              event.preventDefault();
              event.stopPropagation();
              void importFiles(event.dataTransfer.files, entry.path);
            } : undefined}
          >
            {isFolder ? (
              <button
                type="button"
                className="asset-tree-chevron"
                aria-label={`${isExpanded ? 'Collapse' : 'Expand'} ${entry.name}`}
                disabled={busy}
                onClick={() => toggleFolder(entry)}
              >
                {isExpanded ? '▾' : '▸'}
              </button>
            ) : (
              <span className="asset-tree-chevron-spacer" aria-hidden="true" />
            )}
            <button
              type="button"
              className="asset-tree-select"
              aria-label={`Select ${entry.name}`}
              onClick={() => selectEntry(entry)}
            >
              {assetIcon(entry)}
              <span className="asset-name">{entry.name}</span>
              <span className="asset-content-root">{entry.contentRoot}</span>
            </button>
          </li>
          {isFolder && isExpanded && renderTreeRows(entry.path, depth + 1)}
        </Fragment>
      );
    });
  }, [busy, dropHasFiles, expanded, importFiles, openContextMenu, openEntry, selectEntry, selectedPath, toggleFolder, treeCache]);

  return (
    <section
      className="panel assets-browser-tool"
      aria-label="Assets browser"
      onDragOver={handleBrowserDragOver}
      onDrop={handleBrowserDrop}
    >
      <div className="assets-browser-controls">
        <span className="muted">{importing > 0 ? `IMPORTING ${importing}` : busy ? 'LOADING' : 'LIVE'} · {pathLabel(relativePath)}</span>
      </div>

      <nav className="assets-breadcrumbs" aria-label="Breadcrumbs">
        {breadcrumbs.map((crumb, index) => (
          <Fragment key={crumb.path || 'root'}>
            {index > 0 && <span className="breadcrumb-divider">/</span>}
            <button
              type="button"
              className="assets-breadcrumb"
              aria-label={`Navigate ${crumb.label}`}
              disabled={busy}
              onClick={() => navigate(crumb.path, '')}
            >
              {crumb.label}
            </button>
          </Fragment>
        ))}
      </nav>

      {error && (
        <div className="assets-error" role="alert">
          {error}
        </div>
      )}

      <div className="assets-browser-body">
        <aside className="assets-folder-tree" aria-label="Assets folder tree">
          <span className="console-filter">PROJECT FILES</span>
          <ul className="asset-tree">
            <li className="asset-tree-root">
              <button type="button" aria-label="Navigate project root" disabled={busy} onClick={() => navigate('', '')}>
                project root
              </button>
            </li>
            {renderTreeRows('', 0)}
          </ul>
        </aside>

        <aside className="preview-pane" aria-label="Preview pane">
          <span className="console-filter">PREVIEW</span>
          {selectedEntry ? (
            preview ? (
              preview.kind === 'image' && preview.content ? (
                <span className="asset-preview-image-wrap">
                  <img
                    className="asset-preview-image"
                    src={preview.content}
                    alt={`Preview of ${selectedEntry.name}`}
                  />
                </span>
              ) : preview.kind === 'text' && preview.content !== null && preview.content !== undefined ? (
                <pre className="asset-preview-text">{preview.content}</pre>
              ) : (
                <p className="muted">{preview.note || preview.issue || 'No preview available.'}</p>
              )
            ) : (
              <p className="muted">Loading preview…</p>
            )
          ) : (
            <p className="muted">Select an entry to inspect its metadata.</p>
          )}
          {selectedEntry && (
            <dl className="asset-preview-meta">
              <dt>Name</dt>
              <dd>{selectedEntry.name}</dd>
              <dt>Path</dt>
              <dd>{selectedEntry.path}</dd>
              <dt>Kind</dt>
              <dd>{selectedEntry.kind}</dd>
              <dt>ContentRoot</dt>
              <dd>{selectedEntry.contentRoot}</dd>
            </dl>
          )}
        </aside>
      </div>

      {menu && (
        <div
          className="assets-context-menu hierarchy-context-menu"
          style={{ left: menu.x, top: menu.y }}
          role="menu"
          aria-label="Assets entry actions"
          onMouseLeave={() => setMenu(null)}
        >
          <button type="button" role="menuitem" aria-label="New Folder" onClick={() => createNamedEntry('files.createFolder', 'New folder name', 'Failed to create the folder.')}>New Folder</button>
          <button type="button" role="menuitem" aria-label="Open folder location" onClick={() => runEntryCommand(
            'files.reveal',
            { relativePath: menuDirectory(menu.entry) },
            'Failed to open the folder location.')}>Open folder location</button>
          <span className="context-menu-divider" />
          <span className="context-menu-heading" aria-label="C# templates">New C#</span>
          <button type="button" role="menuitem" aria-label="New Script" onClick={() => createScriptEntry('Script', 'Script class name')}>New Script</button>
          <button type="button" role="menuitem" aria-label="New Component" onClick={() => createScriptEntry('Component', 'Component class name')}>New Component</button>
          <button type="button" role="menuitem" aria-label="New Data Component" onClick={() => createScriptEntry('DataComponent', 'Data component class name')}>New Data Component</button>
          <button type="button" role="menuitem" aria-label="New System" onClick={() => createScriptEntry('SystemComponent', 'System class name')}>New System</button>
          <button type="button" role="menuitem" aria-label="New Manager" onClick={() => createScriptEntry('Manager', 'Manager class name')}>New Manager</button>
          <button type="button" role="menuitem" aria-label="New Font" onClick={() => createScriptEntry('Font', 'Font asset name')}>New Font</button>
          <span className="context-menu-divider" />
          <button type="button" role="menuitem" aria-label="Rename" onClick={renameEntry}>Rename</button>
          <button type="button" role="menuitem" aria-label="Delete" onClick={deleteEntry}>Delete</button>
          <button type="button" role="menuitem" aria-label="Open" onClick={() => openEntry(menu.entry)}>Open</button>
          <button type="button" role="menuitem" aria-label="Reveal in Explorer" onClick={revealEntry}>Reveal in Explorer</button>
          <span className="context-menu-divider" />
          <span className="context-menu-heading" aria-label="Import hint">Import files by dragging them from Explorer</span>
        </div>
      )}
    </section>
  );
}
