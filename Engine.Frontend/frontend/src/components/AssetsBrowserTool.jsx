import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['ProjectFilesChanged']);

const TEMPLATE_ITEMS = [
  { kind: 'Component', label: 'New C# Component' },
  { kind: 'DataComponent', label: 'New C# Data Component' },
  { kind: 'SystemComponent', label: 'New C# System Component' },
  { kind: 'Manager', label: 'New C# Manager' },
  { kind: 'Script', label: 'New C# Script' },
];

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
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
  let color = '#9aa4c7';
  let shape = 'M3 2h10v12H3z';

  if (kind === 'folder') {
    color = '#f7c95c';
    shape = 'M2 4h5l2 2h5v8H2z';
  } else if (isScene(entry)) {
    color = '#24e6ff';
    shape = 'M3 2l9 6-9 6z';
  } else if (/\.(cs|csproj|sln)$/i.test(name)) {
    color = '#d938ff';
    shape = 'M4 2h6l3 3v9H4zM10 2v3h3';
  } else if (/\.(db|json|yaml|yml|xml)$/i.test(name)) {
    color = '#58e6a0';
    shape = 'M3 3c0-1 10-1 10 0v10c0 1-10 1-10 0zM3 8c0-1 10-1 10 0';
  } else if (/\.(png|jpg|jpeg|bmp|tga)$/i.test(name)) {
    color = '#ff7bb8';
    shape = 'M2 3h12v10H2zM2 10l3-3 3 3 3-4 3 4';
  }

  return (
    <svg className="asset-tree-icon" viewBox="0 0 16 16" aria-hidden="true" focusable="false">
      <path d={shape} fill="none" stroke={color} strokeWidth="1.4" strokeLinejoin="round" />
    </svg>
  );
}

export default function AssetsBrowserTool() {
  const [relativePath, setRelativePath] = useState('');
  const [entries, setEntries] = useState([]);
  const [treeCache, setTreeCache] = useState({});
  const [expanded, setExpanded] = useState(() => new Set());
  const [contentRoot, setContentRoot] = useState('All');
  const [selectedPath, setSelectedPath] = useState('');
  const [selectedEntry, setSelectedEntry] = useState(null);
  const [menu, setMenu] = useState(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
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
      } else {
        selectedPathRef.current = '';
        setSelectedPath('');
        setSelectedEntry(null);
      }
      setError('');
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, 'Failed to list project assets.'));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      refresh();
    });

    refresh('');
    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [refresh]);

  const contentRoots = useMemo(() => {
    const labels = new Set(['All']);
    for (const entry of entries) {
      const label = String(entry?.contentRoot || '').trim();
      if (label) labels.add(label);
    }
    return Array.from(labels);
  }, [entries]);

  useEffect(() => {
    if (!contentRoots.includes(contentRoot)) setContentRoot('All');
  }, [contentRoot, contentRoots]);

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
  }, []);

  const navigate = useCallback(async (path, selection = '') => {
    setMenu(null);
    setError('');
    await refresh(path, selection);
  }, [refresh]);

  const loadChildren = useCallback(async (path) => {
    const listing = await sendCommand('files.list', { relativePath: path });
    const children = Array.isArray(listing?.entries) ? listing.entries : [];
    setTreeCache((previous) => ({ ...previous, [path]: children }));
    return children;
  }, []);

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

  const createTemplate = useCallback(async (item) => {
    if (!menu) return;
    const className = window.prompt(`Class name for ${item.label}`, 'NewClass');
    setMenu(null);
    if (!className || !className.trim()) return;

    const relative = menuDirectory(menu.entry);
    try {
      await sendCommand('files.createTemplate', {
        relativePath: relative,
        kind: item.kind,
        className: className.trim(),
      });
      setError('');
      await refresh(relative, '');
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to create the C# template.'));
    }
  }, [menu, refresh]);

  const renderTreeRows = useCallback((parent, depth) => {
    const cached = Array.isArray(treeCache[parent]) ? treeCache[parent] : [];
    const visible = cached.filter((entry) =>
      contentRoot === 'All' || entry.contentRoot === contentRoot);

    return visible.map((entry) => {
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
  }, [busy, contentRoot, expanded, openContextMenu, openEntry, selectEntry, selectedPath, toggleFolder, treeCache]);

  return (
    <section className="panel assets-browser-tool" aria-label="Assets browser">
      <div className="assets-browser-controls">
        <label className="assets-field">
          <span>Content root</span>
          <select
            className="content-root-selector"
            aria-label="Content root"
            value={contentRoot}
            disabled={busy}
            onChange={(event) => setContentRoot(event.target.value)}
          >
            {contentRoots.map((label) => <option key={label} value={label}>{label}</option>)}
          </select>
        </label>
        <button
          type="button"
          className="open-containing-folder"
          aria-label="Open containing folder"
          disabled={busy || !selectedEntry}
          onClick={() => sendCommand('files.reveal', { relativePath: selectedEntry.path })}
        >
          Open containing folder
        </button>
        <span className="muted">{busy ? 'LOADING' : 'LIVE'} · {pathLabel(relativePath)}</span>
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
          ) : (
            <p className="muted">Select an entry to inspect its metadata.</p>
          )}
          <p className="asset-preview-limitation">
            Metadata-only preview: Alpha has no public file-content read command, so text/image bytes are not loaded and source files are not claimed as built XNB content.
          </p>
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
          <button type="button" role="menuitem" aria-label="New File" onClick={() => createNamedEntry('files.createFile', 'New file name', 'Failed to create the file.')}>New File</button>
          <button type="button" role="menuitem" aria-label="Rename" onClick={renameEntry}>Rename</button>
          <button type="button" role="menuitem" aria-label="Delete" onClick={deleteEntry}>Delete</button>
          <button type="button" role="menuitem" aria-label="Open" onClick={() => openEntry(menu.entry)}>Open</button>
          <button type="button" role="menuitem" aria-label="Reveal in Explorer" onClick={revealEntry}>Reveal in Explorer</button>
          <span className="context-menu-divider" />
          <span className="context-menu-heading" aria-label="New C# file templates">New C# file templates</span>
          {TEMPLATE_ITEMS.map((item) => (
            <button
              key={item.kind}
              type="button"
              role="menuitem"
              aria-label={item.label}
              onClick={() => createTemplate(item)}
            >
              {item.label}
            </button>
          ))}
        </div>
      )}
    </section>
  );
}
