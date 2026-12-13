import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const HIERARCHY_EVENTS = new Set([
  'ActiveSceneChanged',
  'SceneHierarchyChanged',
  'SelectionChanged',
]);
const ICON_EVENTS = new Set(['ActiveSceneChanged', 'SettingsChanged']);
const ICON_SHAPES = ['circle', 'square', 'rhombus', 'triangle'];
const DEFAULT_ICON = {
  shape: 'default',
  color: null,
  imageRelativePath: null,
  imageDataUrl: null,
  imageIssue: null,
};
// These commands publish their own results as events. Their outputs are already
// applied to local DTO state, so treating those events as refresh signals would
// make the hierarchy commands re-arm themselves indefinitely.
const OWN_EVENT_SOURCES = new Set([
  'scene.list',
  'hierarchy.refresh',
  'selection.set',
  'entity.add',
  'entity.delete',
  'entity.reparent',
  'entity.rename',
  'entity.icon.set',
  'entity.reorder',
  'prefab.create',
  'prefab.instantiate',
]);

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function normalizeParentId(parentId) {
  return typeof parentId === 'string' && parentId.trim() ? parentId.trim() : null;
}

function numericOrder(value) {
  const order = Number(value);
  return Number.isFinite(order) ? order : Number.MAX_SAFE_INTEGER;
}

function compareEntities(left, right) {
  const order = numericOrder(left.order) - numericOrder(right.order);
  if (order !== 0) return order;

  const byName = String(left.name ?? '').localeCompare(String(right.name ?? ''));
  if (byName !== 0) return byName;

  return String(left.id ?? '').localeCompare(String(right.id ?? ''));
}

// The DTO is flat. Build parent/child links from it, walk them defensively, then
// append anything the walk missed so a cycle or dangling parent cannot hide an entity.
function buildRows(entities) {
  const list = Array.isArray(entities)
    ? entities.filter((entity) => entity && entity.id != null).map((entity) => ({ ...entity, id: String(entity.id) }))
    : [];
  const byId = new Map(list.map((entity) => [entity.id, entity]));
  const childrenByParent = new Map();

  for (const entity of list) {
    const parentId = normalizeParentId(entity.parentId);
    if (!parentId || !byId.has(parentId)) continue;
    const children = childrenByParent.get(parentId) || [];
    children.push(entity);
    childrenByParent.set(parentId, children);
  }
  for (const children of childrenByParent.values()) {
    children.sort(compareEntities);
  }

  const roots = list
    .filter((entity) => {
      const parentId = normalizeParentId(entity.parentId);
      return !parentId || !byId.has(parentId);
    })
    .sort(compareEntities);

  const rows = [];
  const visited = new Set();
  const visit = (entity) => {
    if (visited.has(entity.id)) return;
    visited.add(entity.id);
    rows.push(entity);
    for (const child of childrenByParent.get(entity.id) || []) {
      visit(child);
    }
  };

  for (const root of roots) visit(root);
  for (const entity of list) visit(entity);
  return rows;
}

function buildTree(entities) {
  const rows = buildRows(entities);
  const nodes = new Map(rows.map((entity) => [entity.id, { ...entity, children: [] }]));
  const roots = [];

  for (const row of rows) {
    const node = nodes.get(row.id);
    const parentId = normalizeParentId(row.parentId);
    const parent = parentId ? nodes.get(parentId) : null;
    if (parent && parent !== node) {
      parent.children.push(node);
    } else {
      roots.push(node);
    }
  }

  return roots;
}

function collectDescendantIds(entities, rootId) {
  const ids = new Set();
  if (!rootId) return ids;
  const childrenByParent = new Map();
  for (const entity of entities) {
    const id = String(entity.id);
    const parentId = normalizeParentId(entity.parentId);
    if (!parentId) continue;
    const children = childrenByParent.get(parentId) || [];
    children.push(id);
    childrenByParent.set(parentId, children);
  }
  const visit = (id) => {
    for (const child of childrenByParent.get(id) || []) {
      if (ids.has(child)) continue;
      ids.add(child);
      visit(child);
    }
  };
  visit(rootId);
  return ids;
}

function iconFill(icon) {
  return typeof icon?.color === 'string' && /^#[0-9a-f]{6}$/i.test(icon.color)
    ? icon.color
    : 'var(--t2d-violet)';
}

function entityIcon(entityId, icon) {
  const fill = iconFill(icon);
  const shape = ICON_SHAPES.includes(icon?.shape) ? icon.shape : 'default';
  const key = `${entityId}-${shape}-${icon?.color || ''}-${icon?.imageRelativePath || ''}`;
  const dataUrl = icon?.imageDataUrl;
  if (
    !icon?.imageIssue &&
    typeof dataUrl === 'string' &&
    /^data:image\/(png|jpeg|gif|webp);base64,/.test(dataUrl)
  ) {
    return <img key={key} className="tree-icon tree-icon-image" src={dataUrl} alt="" />;
  }

  const svgProps = {
    key,
    className: 'tree-icon tree-icon-svg',
    viewBox: '0 0 16 16',
    'aria-hidden': true,
    focusable: 'false',
  };
  if (shape === 'circle') {
    return <svg {...svgProps}><circle cx="8" cy="8" r="5.25" fill={fill} /></svg>;
  }
  if (shape === 'square') {
    return <svg {...svgProps}><rect x="2.5" y="2.5" width="11" height="11" rx="1.5" fill={fill} /></svg>;
  }
  if (shape === 'triangle') {
    return <svg {...svgProps}><polygon points="8,2 14.5,13.5 1.5,13.5" fill={fill} /></svg>;
  }
  return <svg {...svgProps}><polygon points="8,1.5 14.5,8 8,14.5 1.5,8" fill={fill} /></svg>;
}

export default function HierarchyTool() {
  const [scenes, setScenes] = useState([]);
  const [activeScenePath, setActiveScenePath] = useState('');
  const [sceneName, setSceneName] = useState('');
  const [entities, setEntities] = useState([]);
  const [selectedId, setSelectedId] = useState(null);
  const [status, setStatus] = useState('');
  const [isLoaded, setIsLoaded] = useState(false);
  const [error, setError] = useState('');
  const [refreshing, setRefreshing] = useState(false);
  const [newEntityName, setNewEntityName] = useState('New GameObject');
  const [renameValue, setRenameValue] = useState('');
  const [renamingId, setRenamingId] = useState(null);
  const [expandedIds, setExpandedIds] = useState({});
  const [draggedId, setDraggedId] = useState(null);
  const [dropHint, setDropHint] = useState(null);
  const [contextMenu, setContextMenu] = useState(null);
  const [icons, setIcons] = useState({});
  const [images, setImages] = useState([]);
  const [iconPickerId, setIconPickerId] = useState(null);
  const [prefabDialog, setPrefabDialog] = useState(null);

  const renameInputRef = useRef(null);
  const prefabNameInputRef = useRef(null);
  const renameCancelledRef = useRef(false);
  const mountedRef = useRef(true);
  const refreshInFlightRef = useRef(false);
  const sceneRequestRef = useRef(0);
  const hierarchyRequestRef = useRef(0);
  const iconRequestRef = useRef(0);
  const activeScenePathRef = useRef('');

  const applyHierarchyDto = useCallback((dto) => {
    if (!mountedRef.current || !dto) return;
    setEntities(Array.isArray(dto.entities) ? dto.entities : []);
    setSelectedId(dto.selectedId ?? null);
    setStatus(dto.status ?? '');
    setSceneName(dto.sceneName ?? '');
    setIsLoaded(Boolean(dto.isLoaded));
  }, []);

  const loadScenes = useCallback(() => {
    const token = ++sceneRequestRef.current;
    return sendCommand('scene.list')
      .then((dto) => {
        if (!mountedRef.current || token !== sceneRequestRef.current || !dto) return;
        const scenePath = dto.activeScenePath ?? '';
        setScenes(Array.isArray(dto.scenes) ? dto.scenes : []);
        setActiveScenePath(scenePath);
        activeScenePathRef.current = scenePath;
      })
      .catch((failure) => {
        if (mountedRef.current && token === sceneRequestRef.current) {
          setError(failureMessage(failure, 'Failed to list scenes.'));
        }
      });
  }, []);

  const loadHierarchy = useCallback(() => {
    const token = ++hierarchyRequestRef.current;
    return sendCommand('hierarchy.refresh')
      .then((dto) => {
        if (token !== hierarchyRequestRef.current) return;
        applyHierarchyDto(dto);
      })
      .catch((failure) => {
        if (mountedRef.current && token === hierarchyRequestRef.current) {
          setError(failureMessage(failure, 'Failed to refresh the hierarchy.'));
        }
      });
  }, [applyHierarchyDto]);

  // Icons are editor-only user settings, not scene state. A missing active scene
  // is expected on first load, so that specific failure is intentionally quiet.
  const loadIcons = useCallback(() => {
    const token = ++iconRequestRef.current;
    return sendCommand('entity.icon.get', {})
      .then((dto) => {
        if (!mountedRef.current || token !== iconRequestRef.current || !dto) return;
        setIcons(dto.icons && typeof dto.icons === 'object' ? dto.icons : {});
        setImages(Array.isArray(dto.images) ? dto.images : []);
      })
      .catch((failure) => {
        const message = failureMessage(failure, 'Failed to load entity icons.');
        if (
          mountedRef.current &&
          token === iconRequestRef.current &&
          activeScenePathRef.current &&
          !/no scene/i.test(message)
        ) {
          setError(message);
        }
      });
  }, []);

  const refreshBoth = useCallback(() => {
    // Leading edge only: an overlapping refresh is dropped rather than queued.
    if (refreshInFlightRef.current) return Promise.resolve();
    refreshInFlightRef.current = true;
    setRefreshing(true);
    return Promise.all([loadScenes(), loadHierarchy(), loadIcons()]).finally(() => {
      refreshInFlightRef.current = false;
      if (mountedRef.current) setRefreshing(false);
    });
  }, [loadScenes, loadHierarchy, loadIcons]);

  useEffect(() => {
    mountedRef.current = true;

    // Events are refresh signals only; their payload is never used as scene state.
    // Events emitted by this tool's own commands are ignored because their results
    // already updated state. An eligible event starts at most one leading-edge
    // refresh; eligible events arriving while that refresh is in flight are
    // dropped, so a burst cannot queue or repeat a query pair.
    const stop = subscribe((envelope) => {
      if (!mountedRef.current || OWN_EVENT_SOURCES.has(envelope?.source)) return;
      if (HIERARCHY_EVENTS.has(envelope?.name)) {
        refreshBoth();
      } else if (ICON_EVENTS.has(envelope?.name)) {
        loadIcons();
      }
    });

    refreshBoth();

    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [refreshBoth, loadIcons]);

  useEffect(() => {
    if (!contextMenu) return undefined;
    const close = () => setContextMenu(null);
    const onKeyDown = (event) => {
      if (event.key === 'Escape') close();
    };
    window.addEventListener('click', close);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('click', close);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [contextMenu]);

  const closePrefabDialog = useCallback(() => setPrefabDialog(null), []);

  // Escape closes the prefab dialog; the create dialog preselects its name so a
  // quick Enter commits the entity-name default.
  useEffect(() => {
    if (!prefabDialog) return undefined;
    const onKeyDown = (event) => {
      if (event.key === 'Escape') closePrefabDialog();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [prefabDialog, closePrefabDialog]);

  useEffect(() => {
    if (prefabDialog?.mode !== 'create') return;
    prefabNameInputRef.current?.focus();
    prefabNameInputRef.current?.select();
  }, [prefabDialog]);

  const rows = useMemo(() => buildRows(entities), [entities]);
  const tree = useMemo(() => buildTree(entities), [entities]);
  const selected = selectedId == null ? null : String(selectedId);

  useEffect(() => {
    setIconPickerId(null);
  }, [selected]);

  useEffect(() => {
    if (!renamingId) return;
    renameInputRef.current?.focus();
    renameInputRef.current?.select();
  }, [renamingId]);

  const descendantIds = useMemo(
    () => collectDescendantIds(entities, draggedId),
    [entities, draggedId],
  );

  const runEntityCommand = useCallback((commandId, input, fallback) => {
    setError('');
    return sendCommand(commandId, input)
      .then((dto) => {
        if (!mountedRef.current || !dto) return;
        applyHierarchyDto(dto);
        refreshBoth();
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setError(failureMessage(failure, fallback));
        }
      });
  }, [applyHierarchyDto, refreshBoth]);

  const reorderEntity = useCallback((id, targetId, position) => {
    setError('');
    setDropHint(null);
    setDraggedId(null);
    return runEntityCommand(
      'entity.reorder',
      { id, targetId, position },
      'Failed to reorder the entity.',
    );
  }, [runEntityCommand]);

  // Icon writes use full-replacement semantics: omitted shape/color/image fields
  // clear the previous assignment on the backend.
  const writeIcon = useCallback((input, fallback) => {
    setError('');
    return sendCommand('entity.icon.set', input)
      .then((dto) => {
        if (!mountedRef.current || !dto) return;
        setIcons((current) => ({ ...current, [String(input.entityId)]: dto }));
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setError(failureMessage(failure, fallback));
        }
      });
  }, []);

  const handleSceneChange = (event) => {
    const scenePath = event.target.value;
    if (!scenePath || scenePath === activeScenePath) return;

    setError('');
    sendCommand('scene.activate', { scenePath })
      .then((dto) => {
        if (!mountedRef.current || !dto) return;
        const activatedPath = dto.scenePath ?? scenePath;
        activeScenePathRef.current = activatedPath;
        setActiveScenePath(activatedPath);
        setSceneName(dto.sceneName ?? '');
        loadIcons();
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setError(failureMessage(failure, `Failed to activate scene '${scenePath}'.`));
        }
      });
  };

  const selectEntity = (id) => {
    setError('');
    sendCommand('selection.set', { id })
      .then((dto) => {
        if (mountedRef.current) setSelectedId(dto?.id ?? null);
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setError(failureMessage(failure, 'Failed to update the selection.'));
        }
      });
  };

  const handleRefresh = () => {
    setError('');
    refreshBoth();
  };

  // scene.save writes the canonical scene path (serializer includes sibling map
  // files) and clears dirty state; the file write is confirmed by its DTO.
  const handleSaveScene = () => {
    setError('');
    setStatus('SAVING…');
    sendCommand('scene.save')
      .then((dto) => {
        if (mountedRef.current && dto?.scenePath) {
          setStatus(`SAVED ${dto.scenePath}`);
        }
      })
      .catch((failure) => {
        if (mountedRef.current) {
          setStatus('');
          setError(failureMessage(failure, 'Failed to save the scene.'));
        }
      });
  };

  const handleAdd = () => {
    const name = newEntityName.trim() || 'New GameObject';
    runEntityCommand('entity.add', { name, parentId: selected }, 'Failed to add the entity.');
  };

  const startRename = (id) => {
    const entity = entities.find((candidate) => String(candidate.id) === String(id));
    if (!entity) return;
    renameCancelledRef.current = false;
    setRenameValue(entity.name ?? '');
    setRenamingId(String(id));
    setContextMenu(null);
  };

  const commitRename = (id) => {
    if (renameCancelledRef.current) {
      renameCancelledRef.current = false;
      setRenamingId(null);
      return;
    }
    const name = renameValue.trim();
    setRenamingId(null);
    if (!id) return;
    if (!name) {
      setError('Entity name cannot be empty.');
      return;
    }
    runEntityCommand(
      'entity.rename',
      { id: String(id), name },
      'Failed to rename the entity.',
    );
  };

  const cancelRename = () => {
    renameCancelledRef.current = true;
    setRenamingId(null);
  };

  const handleDelete = () => {
    if (!selected) return;
    runEntityCommand('entity.delete', { id: selected }, 'Failed to delete the entity.');
  };

  const handleReparentToRoot = () => {
    if (!selected) return;
    runEntityCommand(
      'entity.reparent',
      { id: selected, parentId: null },
      'Failed to reparent the entity.',
    );
    setContextMenu(null);
  };

  const openMakePrefabDialog = () => {
    if (!contextMenu?.id) return;
    const entity = entities.find((candidate) => String(candidate.id) === contextMenu.id);
    setContextMenu(null);
    setPrefabDialog({
      mode: 'create',
      id: String(contextMenu.id),
      name: entity?.name || '',
      error: '',
    });
  };

  // The load dialog fetches the project prefab list on open; results arrive
  // into the still-open dialog only, so a closed dialog ignores the response.
  const openLoadPrefabDialog = () => {
    setContextMenu(null);
    setError('');
    setPrefabDialog({ mode: 'load', prefabs: null, filter: '', error: '' });
    sendCommand('prefab.list')
      .then((dto) => {
        if (!mountedRef.current) return;
        setPrefabDialog((current) => (current && current.mode === 'load'
          ? { ...current, prefabs: Array.isArray(dto?.prefabs) ? dto.prefabs : [] }
          : current));
      })
      .catch((failure) => {
        if (!mountedRef.current) return;
        setPrefabDialog((current) => (current && current.mode === 'load'
          ? { ...current, prefabs: [], error: failureMessage(failure, 'Failed to list prefabs.') }
          : current));
      });
  };

  const commitMakePrefab = () => {
    if (!prefabDialog || prefabDialog.mode !== 'create') return;
    const name = prefabDialog.name.trim();
    if (!name) {
      setPrefabDialog((current) => ({ ...current, error: 'Prefab name cannot be empty.' }));
      return;
    }

    const dialog = prefabDialog;
    setPrefabDialog(null);
    runEntityCommand(
      'prefab.create',
      { entityId: dialog.id, name },
      'Failed to make the prefab.',
    );
  };

  const loadPrefab = (prefab) => {
    if (!prefab?.path || prefab.error) return;
    setPrefabDialog(null);
    runEntityCommand(
      'prefab.instantiate',
      { path: prefab.path, parentId: selected },
      'Failed to instantiate the prefab.',
    );
  };

  const prefabFilter = prefabDialog?.mode === 'load'
    ? String(prefabDialog.filter || '').trim().toLowerCase()
    : '';
  const visiblePrefabs = prefabDialog?.mode === 'load' && Array.isArray(prefabDialog.prefabs)
    ? prefabDialog.prefabs.filter((prefab) => !prefabFilter
        || `${prefab.name || ''} ${prefab.path || ''}`.toLowerCase().includes(prefabFilter))
    : [];

  const handleContextRename = () => {
    if (contextMenu?.id) startRename(contextMenu.id);
  };

  const openContextMenu = (event, entity) => {
    event.preventDefault();
    event.stopPropagation();
    selectEntity(entity.id);
    setContextMenu({
      x: event.clientX,
      y: event.clientY,
      id: String(entity.id),
    });
  };

  const canDropEntity = (entity) => {
    if (!draggedId) return false;
    const targetId = String(entity.id);
    return draggedId !== targetId && !descendantIds.has(targetId);
  };

  // Reordering is a sibling operation. The backend enforces the same rule; the UI
  // uses it to show an insertion line instead of offering a reparent target.
  const dropPositionFor = (event, entity) => {
    if (!canDropEntity(entity)) return null;
    const draggedEntity = entities.find((candidate) => String(candidate.id) === draggedId);
    if (!draggedEntity) return null;
    const draggedParent = (normalizeParentId(draggedEntity.parentId) || '').toLowerCase();
    const targetParent = (normalizeParentId(entity.parentId) || '').toLowerCase();
    if (draggedParent !== targetParent) return null;
    const bounds = event.currentTarget.getBoundingClientRect();
    return event.clientY < bounds.top + bounds.height / 2 ? 'before' : 'after';
  };

  const handleDrop = (event, entity) => {
    event.preventDefault();
    event.stopPropagation();
    const dragTargetId = String(entity.id);
    const canDrop = Boolean(draggedId) && draggedId !== dragTargetId && !descendantIds.has(dragTargetId);
    if (canDrop) {
      runEntityCommand(
        'entity.reparent',
        { id: draggedId, parentId: dragTargetId },
        'Failed to reparent the entity.',
      );
    }
    setDraggedId(null);
    setDropHint(null);
  };

  const handleTreeDragOver = (event) => {
    if (!draggedId) return;
    event.preventDefault();
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'move';
  };

  const handleTreeDrop = (event) => {
    event.preventDefault();
    if (!draggedId) return;
    runEntityCommand(
      'entity.reparent',
      { id: draggedId, parentId: null },
      'Failed to reparent the entity.',
    );
    setDraggedId(null);
    setDropHint(null);
  };

  const handleRowDragOver = (event, entity) => {
    const position = dropPositionFor(event, entity);
    if (!position) {
      setDropHint(null);
      return;
    }
    event.preventDefault();
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'move';
    const id = String(entity.id);
    setDropHint((current) =>
      current?.id === id && current.position === position ? current : { id, position });
  };

  const handleRowDrop = (event, entity) => {
    const position = dropPositionFor(event, entity);
    if (!position) return;
    event.preventDefault();
    event.stopPropagation();
    reorderEntity(draggedId, String(entity.id), position);
  };

  const renderNode = (node) => {
    const id = String(node.id);
    const isExpanded = expandedIds[id] !== false;
    const isDropTarget = canDropEntity(node);
    const rowIcon = icons[id] || DEFAULT_ICON;
    const hintClass = dropHint?.id === id
      ? dropHint.position === 'before'
        ? 'hierarchy-drop-line hierarchy-drop-before before'
        : 'hierarchy-drop-line hierarchy-drop-after after'
      : '';
    const classes = ['tree-row'];
    if (selected !== null && id === selected) classes.push('active');
    if (node.isActive === false) classes.push('inactive');
    if (isDropTarget) classes.push('hierarchy-drop-target');

    return (
      <div className="tree-node" key={id}>
        <div
          className="tree-row-shell"
          onDragOver={(event) => handleRowDragOver(event, node)}
          onDragLeave={() => setDropHint((current) => (current?.id === id ? null : current))}
          onDrop={(event) => handleRowDrop(event, node)}
        >
          {hintClass && <span className={hintClass} aria-hidden="true" />}
          <button
            type="button"
            className="tree-chevron"
            aria-label={`${isExpanded ? 'Collapse' : 'Expand'} ${node.name || '(unnamed)'}`}
            aria-expanded={isExpanded}
            onClick={() => setExpandedIds((current) => ({ ...current, [id]: !isExpanded }))}
          >
            {isExpanded ? '▼' : '►'}
          </button>
          {renamingId === id ? (
            <input
              ref={renameInputRef}
              className={classes.join(' ')}
              aria-label="Rename entity to"
              value={renameValue}
              onChange={(event) => setRenameValue(event.target.value)}
              onKeyDown={(event) => {
                if (event.key === 'Enter') commitRename(id);
                if (event.key === 'Escape') cancelRename();
              }}
              onBlur={() => commitRename(id)}
            />
          ) : (
            <button
              type="button"
              className={classes.join(' ')}
              draggable
              onDragStart={(event) => {
                setDraggedId(id);
                if (event.dataTransfer) {
                  event.dataTransfer.effectAllowed = 'move';
                  event.dataTransfer.setData('text/plain', id);
                }
              }}
              onDragEnd={() => {
                setDraggedId(null);
                setDropHint(null);
              }}
              onDragOver={(event) => {
                if (!isDropTarget) return;
                event.preventDefault();
                if (event.dataTransfer) event.dataTransfer.dropEffect = 'move';
              }}
              onDrop={(event) => handleDrop(event, node)}
              onClick={() => selectEntity(id)}
              onDoubleClick={() => startRename(id)}
              onContextMenu={(event) => openContextMenu(event, node)}
            >
              {entityIcon(id, rowIcon)}
              <span className="tree-name">{node.name || '(unnamed)'}</span>
            </button>
          )}
          {selected === id && (
            <button
              type="button"
              className={`hierarchy-icon-button${iconPickerId === id ? ' active' : ''}`}
              aria-label={`Edit icon for ${node.name || '(unnamed)'}`}
              aria-expanded={iconPickerId === id}
              onClick={(event) => {
                event.stopPropagation();
                setIconPickerId((current) => (current === id ? null : id));
              }}
            >
              {entityIcon(`${id}-button`, rowIcon)}
            </button>
          )}
        </div>
        {iconPickerId === id && selected === id && (
          <div className="hierarchy-icon-picker" role="group" aria-label="Icon shape">
            <div className="hierarchy-icon-picker-header">
              <span className="micro-label">ENTITY ICON</span>
              <button
                type="button"
                className="hierarchy-icon-close"
                aria-label="Close icon picker"
                onClick={() => setIconPickerId(null)}
              >
                Close
              </button>
            </div>
            <div className="hierarchy-icon-shapes">
              {ICON_SHAPES.map((shape) => (
                <button
                  key={shape}
                  type="button"
                  className={`hierarchy-icon-shape${rowIcon.shape === shape && !rowIcon.imageRelativePath ? ' active' : ''}`}
                  aria-label={`Use ${shape} icon`}
                  aria-pressed={rowIcon.shape === shape && !rowIcon.imageRelativePath}
                  onClick={() => writeIcon(
                    { entityId: id, shape, color: rowIcon.color ?? null },
                    'Failed to set the entity icon.',
                  )}
                >
                  {entityIcon(`${id}-${shape}`, { shape, color: rowIcon.color })}
                </button>
              ))}
            </div>
            <label className="hierarchy-icon-field">
              <span className="micro-label">COLOR</span>
              <input
                type="color"
                aria-label="Icon color"
                value={/^#[0-9a-f]{6}$/i.test(rowIcon.color || '') ? rowIcon.color : '#d938ff'}
                onChange={(event) => writeIcon(
                  {
                    entityId: id,
                    shape: ICON_SHAPES.includes(rowIcon.shape) ? rowIcon.shape : 'circle',
                    color: event.target.value,
                  },
                  'Failed to set the entity icon color.',
                )}
              />
            </label>
            <label className="hierarchy-icon-field">
              <span className="micro-label">CUSTOM IMAGE</span>
              <select
                aria-label="Custom icon image"
                value={rowIcon.imageRelativePath || ''}
                onChange={(event) => writeIcon(
                  {
                    entityId: id,
                    shape: 'default',
                    color: null,
                    imageRelativePath: event.target.value || null,
                  },
                  'Failed to set the entity icon image.',
                )}
              >
                <option value="">No custom image</option>
                {images.map((image) => (
                  <option key={image} value={image}>{image}</option>
                ))}
              </select>
            </label>
            <p className="hierarchy-icon-hint">
              Place PNG, JPG, GIF, or WEBP files in Editor/Icons. Custom images replace shapes.
            </p>
            {rowIcon.imageIssue && (
              <p className="hierarchy-icon-issue" role="alert">
                Custom image is {rowIcon.imageIssue}. Check Editor/Icons.
              </p>
            )}
            <button
              type="button"
              className="hierarchy-button hierarchy-icon-default"
              onClick={() => writeIcon(
                { entityId: id, shape: 'default', color: null, imageRelativePath: null },
                'Failed to clear the entity icon.',
              )}
            >
              Use default icon
            </button>
          </div>
        )}
        {isExpanded && node.children.length > 0 && (
          <div className="tree-children">
            {node.children.map((child) => renderNode(child))}
          </div>
        )}
      </div>
    );
  };

  const sceneLabel = status || sceneName || activeScenePath || 'No scene open';

  return (
    <section className="panel hierarchy-panel hierarchy-tool">
      {error && (
        <div className="hierarchy-error hierarchy-edit-error" role="alert">
          {error}
        </div>
      )}

      <div className="hierarchy-toolbar">
        <label className="hierarchy-field">
          <span className="micro-label">SCENE</span>
          <select
            className="hierarchy-scene-select"
            value={activeScenePath || ''}
            onChange={handleSceneChange}
            disabled={scenes.length === 0}
          >
            {!activeScenePath && (
              <option value="">{scenes.length ? 'Select a scene…' : 'No registered scenes'}</option>
            )}
            {scenes.map((scene) => (
              <option key={scene.path || scene.name} value={scene.path || ''}>
                {scene.name || scene.path}
              </option>
            ))}
          </select>
        </label>
        <button type="button" className="hierarchy-button" onClick={handleRefresh} disabled={refreshing}>
          Refresh
        </button>
        <button
          type="button"
          className="hierarchy-button"
          aria-label="Save Scene"
          disabled={!isLoaded}
          onClick={handleSaveScene}
        >
          Save Scene
        </button>
        <button type="button" className="hierarchy-button" onClick={() => selectEntity(null)}>
          Clear Selection
        </button>
        <span className="console-filter">{refreshing ? 'REFRESHING' : 'LIVE'}</span>
      </div>

      <div className="hierarchy-edit-controls">
      <div className="hierarchy-add-controls">
        <label className="hierarchy-field hierarchy-control-label">
          <span className="micro-label">NEW ENTITY</span>
          <input
            aria-label="New entity name"
            value={newEntityName}
            onChange={(event) => setNewEntityName(event.target.value)}
          />
        </label>
        <button
          type="button"
          className="hierarchy-button"
          aria-label="Add Entity"
          onClick={handleAdd}
          disabled={!isLoaded}
        >
          Add Entity
        </button>
      </div>

      </div>

      <div className="hierarchy-status">
        <span>{sceneLabel}</span>
        <span className="muted">{rows.length} OBJECTS</span>
      </div>

      <div
        className="tree-list hierarchy-tree"
        onDragOver={handleTreeDragOver}
        onDrop={handleTreeDrop}
        // Clicking the blank area below the rows clears the selection
        // (row clicks land on child buttons, so only bare container
        // clicks deselect).
        onClick={(event) => {
          if (event.target === event.currentTarget && selected) {
            selectEntity(null);
          }
        }}
      >
        {rows.length === 0 ? (
          <p className="hierarchy-empty">{status || 'No entities in this scene.'}</p>
        ) : (
          tree.map((node) => renderNode(node))
        )}
      </div>

      {contextMenu && (
        <div
          className="hierarchy-context-menu"
          role="menu"
          aria-label="Hierarchy actions"
          style={{ left: `${contextMenu.x}px`, top: `${contextMenu.y}px` }}
          onClick={(event) => event.stopPropagation()}
        >
          <button type="button" role="menuitem" onClick={handleAdd}>Create Empty</button>
          <button type="button" role="menuitem" onClick={handleContextRename}>Rename</button>
          <button type="button" role="menuitem" onClick={handleReparentToRoot}>Reparent to Root</button>
          <button type="button" role="menuitem" onClick={openMakePrefabDialog}>Make Prefab…</button>
          <button type="button" role="menuitem" onClick={openLoadPrefabDialog}>Load Prefab…</button>
          <button type="button" role="menuitem" onClick={handleDelete}>Delete</button>
          <button type="button" role="menuitem" onClick={() => { selectEntity(null); setContextMenu(null); }}>
            Clear Selection
          </button>
        </div>
      )}

      {prefabDialog?.mode === 'create' && (
        <div
          className="hierarchy-modal-overlay"
          role="presentation"
          onClick={(event) => {
            if (event.target === event.currentTarget) closePrefabDialog();
          }}
        >
          <div className="hierarchy-modal" role="dialog" aria-modal="true" aria-label="Make Prefab">
            <div className="hierarchy-modal-header">
              <span className="micro-label">MAKE PREFAB</span>
              <button
                type="button"
                className="hierarchy-icon-close"
                aria-label="Close prefab dialog"
                onClick={closePrefabDialog}
              >
                Close
              </button>
            </div>
            <label className="hierarchy-field hierarchy-control-label">
              <span className="micro-label">PREFAB NAME</span>
              <input
                ref={prefabNameInputRef}
                aria-label="Prefab name"
                value={prefabDialog.name}
                onChange={(event) => setPrefabDialog((current) => ({ ...current, name: event.target.value }))}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    commitMakePrefab();
                  }
                }}
              />
            </label>
            <p className="hierarchy-modal-hint">
              Writes one .prefab asset under the project&apos;s Prefabs folder and links this object to it.
            </p>
            {prefabDialog.error && (
              <p className="hierarchy-modal-error" role="alert">{prefabDialog.error}</p>
            )}
            <div className="hierarchy-modal-actions">
              <button type="button" className="hierarchy-button" onClick={commitMakePrefab}>
                Make Prefab
              </button>
              <button type="button" className="hierarchy-button" onClick={closePrefabDialog}>
                Cancel
              </button>
            </div>
          </div>
        </div>
      )}

      {prefabDialog?.mode === 'load' && (
        <div
          className="hierarchy-modal-overlay"
          role="presentation"
          onClick={(event) => {
            if (event.target === event.currentTarget) closePrefabDialog();
          }}
        >
          <div className="hierarchy-modal" role="dialog" aria-modal="true" aria-label="Load Prefab">
            <div className="hierarchy-modal-header">
              <span className="micro-label">LOAD PREFAB</span>
              <button
                type="button"
                className="hierarchy-icon-close"
                aria-label="Close prefab dialog"
                onClick={closePrefabDialog}
              >
                Close
              </button>
            </div>
            <label className="hierarchy-field hierarchy-control-label">
              <span className="micro-label">FILTER</span>
              <input
                aria-label="Filter prefabs"
                value={prefabDialog.filter}
                onChange={(event) => setPrefabDialog((current) => ({ ...current, filter: event.target.value }))}
              />
            </label>
            <div className="hierarchy-modal-list" role="listbox" aria-label="Project prefabs">
              {prefabDialog.prefabs === null ? (
                <p className="hierarchy-empty">Scanning prefabs…</p>
              ) : visiblePrefabs.length === 0 ? (
                <p className="hierarchy-empty">
                  {prefabDialog.error ? prefabDialog.error : 'No prefabs match this filter.'}
                </p>
              ) : (
                visiblePrefabs.map((prefab) => (
                  <button
                    key={prefab.path}
                    type="button"
                    className="hierarchy-prefab-item"
                    role="option"
                    aria-selected="false"
                    title={prefab.path}
                    disabled={Boolean(prefab.error)}
                    onClick={() => loadPrefab(prefab)}
                  >
                    <span className="hierarchy-prefab-name">{prefab.name || prefab.path}</span>
                    <span className="muted">
                      {prefab.error ? 'UNREADABLE' : String(prefab.prefabId || '').slice(0, 8)}
                    </span>
                  </button>
                ))
              )}
            </div>
            <p className="hierarchy-modal-hint">
              Spawns a fresh copy {selected ? 'under the selected entity' : 'at the scene root'} and selects its root.
            </p>
          </div>
        </div>
      )}

      <div className="panel-footer">
        <span>{isLoaded ? 'SCENE LOADED' : 'NO SCENE'}</span>
        <span className="muted">{selected ? `SELECTED ${selected}` : 'NO SELECTION'}</span>
      </div>
    </section>
  );
}
