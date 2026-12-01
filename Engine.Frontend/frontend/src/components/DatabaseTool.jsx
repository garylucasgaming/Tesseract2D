import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const REFRESH_EVENTS = new Set(['DatabaseChanged']);
const OWN_REFRESH_SOURCES = new Set([
  'database.create',
  'database.row.add',
  'database.row.remove',
  'database.row.set',
  'database.save',
]);

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function valueKey(name) {
  return String(name || '').charAt(0).toLowerCase() + String(name || '').slice(1);
}

function displayValue(value) {
  if (value === null || value === undefined) return '';
  if (Array.isArray(value)) return value.join(', ');
  return String(value);
}

function DatabaseCell({ field, value, disabled, onCommit }) {
  const rawValue = displayValue(value);
  const [draft, setDraft] = useState(rawValue);
  const committedRef = useRef(rawValue);
  const committingRef = useRef(false);
  const label = field.displayName || field.name;
  const allowed = Array.isArray(field.allowedValues) ? field.allowedValues : [];

  useEffect(() => {
    setDraft(rawValue);
    committedRef.current = rawValue;
  }, [rawValue]);

  const commit = async () => {
    if (disabled || committingRef.current || draft === committedRef.current) return;
    const pending = draft;
    committingRef.current = true;
    try {
      const accepted = await onCommit(field, pending);
      if (accepted === false) {
        setDraft(rawValue);
        committedRef.current = rawValue;
        return;
      }
      committedRef.current = pending;
    } catch {
      setDraft(rawValue);
      committedRef.current = rawValue;
    } finally {
      committingRef.current = false;
    }
  };

  if (field.kind === 'boolean') {
    return (
      <input
        className="database-cell-editor"
        type="checkbox"
        aria-label={`Edit ${label}`}
        checked={rawValue.toLowerCase() === 'true'}
        disabled={disabled}
        onChange={(event) => onCommit(field, String(event.target.checked))}
      />
    );
  }

  if (field.kind === 'enum' && allowed.length > 0) {
    return (
      <select
        className="database-cell-editor"
        aria-label={`Edit ${label}`}
        value={rawValue}
        disabled={disabled}
        onChange={(event) => onCommit(field, event.target.value)}
      >
        {allowed.map((name) => <option key={name} value={name}>{name}</option>)}
      </select>
    );
  }

  return (
    <input
      className="database-cell-editor"
      type={field.kind === 'number' ? 'number' : 'text'}
      aria-label={`Edit ${label}`}
      value={draft}
      disabled={disabled}
      onChange={(event) => setDraft(event.target.value)}
      onBlur={commit}
      onKeyDown={(event) => {
        if (event.key !== 'Enter') return;
        event.preventDefault();
        commit();
      }}
    />
  );
}

export default function DatabaseTool() {
  const [list, setList] = useState(null);
  const [detail, setDetail] = useState(null);
  const [selectedName, setSelectedName] = useState('');
  const [selectedAssetId, setSelectedAssetId] = useState('');
  const [newName, setNewName] = useState('');
  const [newType, setNewType] = useState('');
  const [error, setError] = useState('');
  const [savedPath, setSavedPath] = useState('');
  const [busy, setBusy] = useState(false);
  const [committing, setCommitting] = useState(false);
  const mountedRef = useRef(true);
  const requestRef = useRef(0);
  const selectedNameRef = useRef('');
  const selectedAssetIdRef = useRef('');
  const pendingCommitRef = useRef(Promise.resolve());
  const commitDepthRef = useRef(0);
  const failedCommitsRef = useRef(new Map());
  const detailVersionRef = useRef(0);

  const pruneFailedCommits = useCallback((databaseName, detailRows) => {
    const rows = Array.isArray(detailRows) ? detailRows : [];
    const liveKeys = new Set();
    for (const row of rows) {
      for (const key of failedCommitsRef.current.keys()) {
        if (key.startsWith(`${databaseName}:${row.assetId}:`)) liveKeys.add(key);
      }
    }
    for (const key of Array.from(failedCommitsRef.current.keys())) {
      if (!liveKeys.has(key)) failedCommitsRef.current.delete(key);
    }
  }, []);

  const applyDetail = useCallback((dto) => {
    setDetail(dto || null);
    const rows = Array.isArray(dto?.rows) ? dto.rows : [];
    const current = selectedAssetIdRef.current;
    const next = rows.some((row) => row.assetId === current)
      ? current
      : rows[0]?.assetId ?? '';
    selectedAssetIdRef.current = next;
    setSelectedAssetId(next);
    setSavedPath('');
  }, []);

  const refresh = useCallback(async (preferredName) => {
    const request = ++requestRef.current;
    detailVersionRef.current += 1;
    const detailVersion = detailVersionRef.current;
    setBusy(true);
    try {
      const listDto = await sendCommand('database.list');
      if (!mountedRef.current || request !== requestRef.current) return;

      setList(listDto || null);
      const databases = Array.isArray(listDto?.databases) ? listDto.databases : [];
      const previousName = selectedNameRef.current;
      const currentName = preferredName || previousName;
      const name = currentName && databases.some((database) => database.name === currentName)
        ? currentName
        : databases[0]?.name ?? '';
      if (name !== previousName) failedCommitsRef.current.clear();
      selectedNameRef.current = name;
      setSelectedName(name);

      if (!name) {
        setDetail(null);
        selectedAssetIdRef.current = '';
        failedCommitsRef.current.clear();
        setSelectedAssetId('');
        return;
      }

      const detailDto = await sendCommand('database.describe', { databaseName: name });
      if (!mountedRef.current || request !== requestRef.current) return;
      if (detailVersion === detailVersionRef.current) {
        applyDetail(detailDto);
        pruneFailedCommits(detailDto?.name || name, detailDto?.rows);
      }
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, 'Failed to refresh databases.'));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, [applyDetail, pruneFailedCommits]);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (!REFRESH_EVENTS.has(envelope?.name)) return;
      if (OWN_REFRESH_SOURCES.has(envelope?.source)) return;
      refresh();
    });

    refresh();
    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [refresh]);

  const databases = Array.isArray(list?.databases) ? list.databases : [];
  const availableTypes = Array.isArray(list?.availableTypes) ? list.availableTypes : [];
  const fields = Array.isArray(detail?.fields) ? detail.fields : [];
  const rows = Array.isArray(detail?.rows) ? detail.rows : [];
  const selectedRow = rows.find((row) => row.assetId === selectedAssetId) ?? null;

  const selectDatabase = useCallback(async (name) => {
    if (!name || name === selectedNameRef.current) return;
    await pendingCommitRef.current;
    if (!mountedRef.current || name === selectedNameRef.current) return;

    const request = ++requestRef.current;
    detailVersionRef.current += 1;
    const detailVersion = detailVersionRef.current;
    setError('');
    setBusy(true);
    try {
      const dto = await sendCommand('database.describe', { databaseName: name });
      if (!mountedRef.current || request !== requestRef.current) return;
      if (detailVersion === detailVersionRef.current) {
        selectedNameRef.current = name;
        failedCommitsRef.current.clear();
        setSelectedName(name);
        applyDetail(dto);
      }
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, `Failed to open '${name}'.`));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, [applyDetail]);

  const chooseType = useCallback((types) => {
    const options = Array.isArray(types) ? types : [];
    setNewType((current) => {
      if (current && options.some((type) => type.fullName === current)) return current;
      return options[0]?.fullName ?? '';
    });
  }, []);

  useEffect(() => {
    chooseType(availableTypes);
  }, [availableTypes, chooseType]);

  const createDatabase = useCallback(async () => {
    const name = newName.trim();
    if (!name) {
      setError('Enter a database name before creating one.');
      return;
    }
    if (!newType) {
      setError('Choose a data component type before creating a database.');
      return;
    }

    await pendingCommitRef.current;
    if (!mountedRef.current) return;
    setError('');
    setBusy(true);
    try {
      const created = await sendCommand('database.create', { name, typeName: newType });
      setNewName('');
      await refresh(created?.name ?? name);
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to create the database.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [newName, newType, refresh]);

  const addRow = useCallback(async () => {
    await pendingCommitRef.current;
    if (!mountedRef.current) return;
    const databaseName = detail?.name || selectedName;
    if (!databaseName) {
      setError('Create or select a database before adding a row.');
      return;
    }

    detailVersionRef.current += 1;
    const detailVersion = detailVersionRef.current;
    const existing = new Set(rows.map((row) => row.assetId));
    setError('');
    setBusy(true);
    try {
      const dto = await sendCommand('database.row.add', { databaseName });
      if (!mountedRef.current) return;
      if (detailVersion === detailVersionRef.current) applyDetail(dto);
      pruneFailedCommits(dto?.name || databaseName, dto?.rows);
      const added = (Array.isArray(dto?.rows) ? dto.rows : [])
        .find((row) => !existing.has(row.assetId));
      if (added && mountedRef.current) {
        selectedAssetIdRef.current = added.assetId;
        setSelectedAssetId(added.assetId);
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to add a row.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [applyDetail, detail?.name, pruneFailedCommits, rows, selectedName]);

  const commitField = useCallback(async (field, rawValue) => {
    if (!selectedRow || !detail?.name) {
      setError('Select a row before editing a field.');
      return false;
    }

    const databaseName = detail.name;
    const assetId = selectedRow.assetId;
    const failureKey = `${databaseName}:${assetId}:${field.name}`;
    setError('');
    commitDepthRef.current += 1;
    setCommitting(true);
    const commit = pendingCommitRef.current.then(async () => {
      detailVersionRef.current += 1;
      const detailVersion = detailVersionRef.current;
      try {
        const dto = await sendCommand('database.row.set', {
          databaseName,
          assetId,
          fieldName: field.name,
          rawValue,
        });
        if (!mountedRef.current) return true;
        if (selectedNameRef.current === databaseName && detailVersion === detailVersionRef.current) {
          applyDetail(dto);
          pruneFailedCommits(dto?.name || databaseName, dto?.rows);
        }
        failedCommitsRef.current.delete(failureKey);
        return true;
      } catch (failure) {
        const message = failureMessage(failure, `Failed to set '${field.name}'.`);
        failedCommitsRef.current.set(failureKey, message);
        if (mountedRef.current) setError(message);
        return false;
      }
    });
    pendingCommitRef.current = commit.finally(() => {
      commitDepthRef.current -= 1;
      if (mountedRef.current && commitDepthRef.current === 0) setCommitting(false);
    });
    return commit;
  }, [applyDetail, detail?.name, pruneFailedCommits, selectedRow]);

  const removeRow = useCallback(async () => {
    await pendingCommitRef.current;
    if (!mountedRef.current) return;
    if (!detail?.name || !selectedAssetId) {
      setError('Select a row before deleting it.');
      return;
    }

    const databaseName = detail.name;
    const assetId = selectedAssetId;
    detailVersionRef.current += 1;
    const detailVersion = detailVersionRef.current;
    setError('');
    setBusy(true);
    try {
      const dto = await sendCommand('database.row.remove', {
        databaseName,
        assetId,
      });
      if (!mountedRef.current) return;
      if (detailVersion === detailVersionRef.current) applyDetail(dto);
      const deletedPrefix = `${databaseName}:${assetId}:`;
      for (const key of Array.from(failedCommitsRef.current.keys())) {
        if (key.startsWith(deletedPrefix)) failedCommitsRef.current.delete(key);
      }
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to delete the row.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [applyDetail, detail?.name, selectedAssetId]);

  const saveDatabase = useCallback(async () => {
    if (!detail?.name) {
      setError('Create or select a database before saving.');
      return;
    }

    await pendingCommitRef.current;
    if (!mountedRef.current) return;
    if (failedCommitsRef.current.size > 0) {
      const firstFailure = failedCommitsRef.current.values().next().value;
      setError(firstFailure || 'Resolve failed field edits before saving the database.');
      return;
    }
    setError('');
    setBusy(true);
    try {
      const saved = await sendCommand('database.save', { databaseName: detail.name });
      setSavedPath(saved?.path ?? '');
    } catch (failure) {
      setError(failureMessage(failure, 'Failed to save the database.'));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, [detail?.name]);

  const clearFailedCommits = useCallback(() => {
    failedCommitsRef.current.clear();
    setError('');
  }, []);

  return (
    <section className="panel database-tool" aria-label="Database">
      <div className="database-toolbar">
        <label className="database-selector">
          <span>Database</span>
          <select
            aria-label="Select database"
            value={selectedName}
            disabled={busy || committing}
            onChange={(event) => selectDatabase(event.target.value)}
          >
            {databases.length === 0 && <option value="">No databases</option>}
            {databases.map((database) => (
              <option key={database.name} value={database.name}>{database.name}</option>
            ))}
          </select>
        </label>
        <span className="database-current console-filter">
          {detail?.name || selectedName || 'NO DATABASE'} · {busy ? 'LOADING' : detail ? 'LIVE' : 'EMPTY'}
        </span>
      </div>

      <form
        className="database-create-form"
        onSubmit={(event) => {
          event.preventDefault();
          createDatabase();
        }}
      >
        <label className="database-field">
          <span>New database name</span>
          <input
            type="text"
            aria-label="New database name"
            value={newName}
            placeholder="Weapons"
            onChange={(event) => setNewName(event.target.value)}
          />
        </label>
        <label className="database-field">
          <span>Data component type</span>
          <select
            aria-label="Data component type"
            value={newType}
            onChange={(event) => setNewType(event.target.value)}
          >
            {availableTypes.length === 0 && <option value="">No concrete types</option>}
            {availableTypes.map((type) => (
              <option key={type.fullName} value={type.fullName}>{type.name}</option>
            ))}
          </select>
        </label>
        <button type="submit" className="database-create" aria-label="Create Database" disabled={busy || committing}>
          Create Database
        </button>
      </form>

      {error && (
        <div className="database-error" role="alert">
          {error}
          {failedCommitsRef.current.size > 0 && (
            <button
              type="button"
              className="database-dismiss-failures"
              onClick={clearFailedCommits}
            >
              Dismiss failed edits
            </button>
          )}
        </div>
      )}

      <table className="database-grid" aria-label="Database rows">
        <thead>
          <tr>
            <th>Row</th>
            <th>Asset ID</th>
            {fields.map((field) => (
              <th key={field.name}>{field.displayName || field.name}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr
              key={row.assetId}
              className={row.assetId === selectedAssetId ? 'database-selected' : ''}
            >
              <td>
                <button
                  type="button"
                  className="database-select-row"
                  aria-label={`Select row ${row.displayName}`}
                  onClick={() => {
                    selectedAssetIdRef.current = row.assetId;
                    setSelectedAssetId(row.assetId);
                  }}
                >
                  Select row
                </button>
              </td>
              <td className="database-asset-id">{row.assetId}</td>
              {fields.map((field) => (
                <td key={field.name}>
                  {row.assetId === selectedAssetId && field.kind !== 'collection' ? (
                    <DatabaseCell
                      field={field}
                      value={row.values?.[valueKey(field.name)]}
                      disabled={busy || committing}
                      onCommit={commitField}
                    />
                  ) : (
                    displayValue(row.values?.[valueKey(field.name)])
                  )}
                </td>
              ))}
            </tr>
          ))}
          {rows.length === 0 && (
            <tr>
              <td colSpan={fields.length + 2}>No rows in this database.</td>
            </tr>
          )}
        </tbody>
      </table>

      <div className="database-actions">
        <button type="button" className="database-add-row" aria-label="Add Row" onClick={addRow} disabled={busy || committing}>
          Add Row
        </button>
        <button
          type="button"
          className="database-delete-row"
          aria-label="Delete Row"
          onClick={removeRow}
          disabled={busy || committing || !selectedRow}
        >
          Delete Row
        </button>
        <button type="button" className="database-save" aria-label="Save Database" onClick={saveDatabase} disabled={busy}>
          Save Database
        </button>
        <span className="muted">
          {savedPath ? `Saved ${savedPath}` : `${selectedName || 'No database'} · ${rows.length} row(s)`}
        </span>
      </div>
    </section>
  );
}
