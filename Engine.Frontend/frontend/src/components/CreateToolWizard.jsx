import { Fragment, useCallback, useEffect, useState } from 'react';
import { sendCommand } from '../bridge.js';

// Four-step "Create Tool" wizard (see docs/TOOL_WIZARD_PLAN.md Phase 3). It is
// a normal tool window (built-in id `tool-wizard`, opened from the shell's New
// Tool button), not a modal. It writes a manifest-first project tool through
// `tools.create` and then opens it with `tools.open`; declarative tools render
// immediately, react tools render the ToolPlaceholder until a body is added in
// code. After a successful create + open it closes itself with `tools.close`.
// No codegen, no contributes.
const VIEW_KINDS = ['button', 'list', 'form', 'keyValueGrid', 'status'];
const DOCK_OPTIONS = ['left', 'right', 'top', 'bottom', 'center'];
const STEPS = ['Identity', 'Surface & dock', 'Views', 'Review'];
const SLUG_PATTERN = /^[a-z0-9-]+$/;

const SURFACE_OPTIONS = [
  {
    value: 'declarative',
    title: 'Declarative',
    hint: 'The views built in the next step render immediately from tool.json — no code needed.',
  },
  {
    value: 'react',
    title: 'React placeholder',
    hint: 'Renders a placeholder until a React body is added in code (the created stub README documents the path).',
  },
];

const EMPTY_DRAFT = {
  id: '',
  title: '',
  icon: '',
  menu: '',
  surface: 'declarative',
  dock: 'right',
  views: [],
  defaultVisible: false,
};

// Data-view source ids used by the built-in declarative tool manifests
// (Editor.Backend/Tools/BuiltInToolManifests.cs). There is no backend registry
// of sources — ids are free-form strings — so keep this list in sync if the
// built-in manifests gain new sources; custom ids still render as declared.
const KNOWN_SOURCES = [
  { id: 'scene.hierarchy', description: 'Entity tree of the open scene' },
  { id: 'selection.properties', description: 'Properties of the current selection' },
  { id: 'files.entries', description: 'Project file entries' },
  { id: 'console.entries', description: 'Console log entries' },
];

// `command.describe` resolves to a flat array of command entries. Catalog
// commands report `available: true`; metadata-only tool.json contributions
// (Tier 3, no loaded handler) report `available: false` and are left out of
// the autocomplete list even though they can still be typed freely.
function describeCommandOptions(payload) {
  if (!Array.isArray(payload)) return [];
  return payload
    .filter((entry) => entry?.available !== false)
    .map((entry) => ({ id: String(entry?.id || ''), title: String(entry?.title || '') }))
    .filter((option) => option.id)
    .sort((a, b) => a.id.localeCompare(b.id));
}

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function slugify(value) {
  return value
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/-{2,}/g, '-')
    .replace(/^-+|-+$/g, '');
}

// Minimal v1 props per view kind: buttons bind a command, data views point at a
// source, status shows a label. Anything richer can be hand-edited in tool.json.
function buildViewDraft(kind) {
  if (kind === 'button') return { kind, label: '', command: '' };
  if (kind === 'status') return { kind, label: '' };
  return { kind, source: '' };
}

function cleanView(view) {
  const clean = { kind: view.kind };
  if (view.command && view.command.trim()) clean.command = view.command.trim();
  if (view.label && view.label.trim()) clean.label = view.label.trim();
  if (view.source && view.source.trim()) clean.source = view.source.trim();
  return clean;
}

// The JSON preview mirrors the manifest file the backend writes (apiVersion 1);
// the create command input is the same shape minus apiVersion.
function buildManifest(draft, withApiVersion) {
  const icon = draft.icon.trim();
  const menu = draft.menu.trim();
  return {
    ...(withApiVersion ? { apiVersion: 1 } : {}),
    id: draft.id.trim(),
    title: draft.title.trim(),
    ...(icon ? { icon } : {}),
    ...(menu ? { menu } : {}),
    surface: draft.surface,
    dock: draft.dock,
    ...(draft.surface === 'declarative' ? { views: draft.views.map(cleanView) } : {}),
    ...(draft.defaultVisible ? { defaultVisible: true } : {}),
  };
}

function identityIssue(draft, knownIds) {
  const id = draft.id.trim();
  if (!id) return 'Tool id is required.';
  if (!SLUG_PATTERN.test(id)) {
    return 'Tool id may only contain lowercase letters, digits, and dashes.';
  }
  if (knownIds.includes(id)) return `A tool with id '${id}' already exists.`;
  if (!draft.title.trim()) return 'Tool title is required.';
  return '';
}

function viewsIssue(draft) {
  if (draft.surface !== 'declarative') return '';
  for (const [index, view] of draft.views.entries()) {
    if (view.kind === 'button' && !(view.command || '').trim()) {
      return `View ${index + 1}: a button view needs a command id.`;
    }
  }
  return '';
}

export default function CreateToolWizard() {
  const [step, setStep] = useState(0);
  const [draft, setDraft] = useState(EMPTY_DRAFT);
  const [idTouched, setIdTouched] = useState(false);
  const [knownIds, setKnownIds] = useState([]);
  const [knownCommands, setKnownCommands] = useState([]);
  const [error, setError] = useState('');
  const [submitting, setSubmitting] = useState(false);

  // Each tool window is a fresh document, so mounting resets the draft and
  // refreshes the uniqueness check against every tool the backend currently
  // knows (built-ins plus loaded project tools).
  useEffect(() => {
    let active = true;
    sendCommand('tools.list')
      .then((tools) => {
        if (!active) return;
        setKnownIds(Array.isArray(tools)
          ? tools.map((tool) => String(tool?.id || '')).filter(Boolean)
          : []);
      })
      .catch(() => {
        if (active) setKnownIds([]);
      });
    sendCommand('command.describe', {})
      .then((payload) => {
        if (!active) return;
        setKnownCommands(describeCommandOptions(payload));
      })
      .catch(() => {
        if (active) setKnownCommands([]);
      });
    return () => { active = false; };
  }, []);

  const setTitle = useCallback((title) => {
    setDraft((current) => ({
      ...current,
      title,
      id: idTouched ? current.id : slugify(title),
    }));
  }, [idTouched]);

  const setId = useCallback((id) => {
    setIdTouched(true);
    setDraft((current) => ({ ...current, id }));
  }, []);

  const setSurface = useCallback((surface) => {
    setDraft((current) => ({ ...current, surface }));
  }, []);

  const updateView = useCallback((index, patch) => {
    setDraft((current) => ({
      ...current,
      views: current.views.map((view, i) => (i === index ? { ...view, ...patch } : view)),
    }));
  }, []);

  const removeView = useCallback((index) => {
    setDraft((current) => ({
      ...current,
      views: current.views.filter((view, i) => i !== index),
    }));
  }, []);

  const addView = useCallback((kind) => {
    setDraft((current) => ({ ...current, views: [...current.views, buildViewDraft(kind)] }));
  }, []);

  const stepIssue = step === 0
    ? identityIssue(draft, knownIds)
    : step === 2
      ? viewsIssue(draft)
      : '';

  // `tools.create` writes the manifest and reloads the registry; `tools.open`
  // launches the tool window, and `tools.close` then dismisses the wizard
  // itself. A failed open still leaves the created tool in place, so the error
  // says so and the wizard stays open instead of undoing the create.
  const commitCreate = useCallback(() => {
    if (submitting) return;
    const input = buildManifest(draft, false);
    setSubmitting(true);
    setError('');
    sendCommand('tools.create', input)
      .then(() => sendCommand('tools.open', { id: input.id })
        .then(() => sendCommand('tools.close', { id: 'tool-wizard' }))
        .catch((failure) => setError(
          `Tool '${input.id}' was created, but opening it failed: ${failureMessage(failure, 'unknown error')}`,
        )))
      .catch((failure) => setError(failureMessage(failure, 'Failed to create the tool.')))
      .finally(() => setSubmitting(false));
  }, [draft, submitting]);

  const duplicate = knownIds.includes(draft.id.trim());

  return (
    <div className="tool-wizard">
      <ol className="tool-wizard-steps" aria-label="Wizard steps">
        {STEPS.map((label, index) => (
          <li
            key={label}
            className={`tool-wizard-step${index === step ? ' active' : ''}`}
            aria-current={index === step ? 'step' : undefined}
          >
            {`${index + 1}. ${label}`}
          </li>
        ))}
      </ol>

      {step === 0 && (
        <>
          <label className="hierarchy-field hierarchy-control-label">
            <span className="micro-label">TITLE</span>
            <input
              aria-label="Tool title"
              value={draft.title}
              onChange={(event) => setTitle(event.target.value)}
            />
          </label>
          <label className="hierarchy-field hierarchy-control-label">
            <span className="micro-label">ID</span>
            <input
              aria-label="Tool id"
              spellCheck="false"
              value={draft.id}
              onChange={(event) => setId(event.target.value)}
            />
          </label>
          <label className="hierarchy-field hierarchy-control-label">
            <span className="micro-label">MENU GROUP (OPTIONAL)</span>
            <input
              aria-label="Tool menu group"
              value={draft.menu}
              onChange={(event) => setDraft((current) => ({ ...current, menu: event.target.value }))}
            />
          </label>
          <p className="hierarchy-modal-hint">
            The id becomes the Tools/&lt;id&gt; folder name. It must be a lowercase slug
            and may not reuse an existing tool id.
          </p>
          {draft.id.trim() && (
            <p className={`tool-wizard-uniqueness${duplicate ? ' is-duplicate' : ''}`} role="status">
              {duplicate
                ? `Already used by an existing tool.`
                : `'${draft.id.trim()}' is available.`}
            </p>
          )}
        </>
      )}

      {step === 1 && (
        <>
          <div className="tool-wizard-choices" role="radiogroup" aria-label="Tool surface">
            {SURFACE_OPTIONS.map((option) => (
              <label key={option.value} className="tool-wizard-choice">
                <input
                  type="radio"
                  name="tool-wizard-surface"
                  value={option.value}
                  checked={draft.surface === option.value}
                  onChange={() => setSurface(option.value)}
                />
                <span>
                  <strong>{option.title}</strong>
                  <small>{option.hint}</small>
                </span>
              </label>
            ))}
          </div>
          <label className="hierarchy-field hierarchy-control-label">
            <span className="micro-label">DOCK</span>
            <select
              aria-label="Tool dock position"
              value={draft.dock}
              onChange={(event) => setDraft((current) => ({ ...current, dock: event.target.value }))}
            >
              {DOCK_OPTIONS.map((dock) => (
                <option key={dock} value={dock}>{dock}</option>
              ))}
            </select>
          </label>
          <label className="tool-wizard-choice">
            <input
              type="checkbox"
              checked={draft.defaultVisible}
              onChange={(event) => setDraft((current) => ({
                ...current,
                defaultVisible: event.target.checked,
              }))}
            />
            <span>
              <strong>Open by default</strong>
              <small>Open this tool automatically when a project opens.</small>
            </span>
          </label>
        </>
      )}

      {step === 2 && (draft.surface === 'declarative' ? (
        <>
          <p className="hierarchy-modal-hint">
            Minimal v1 views render top to bottom. Buttons bind an existing editor
            command; everything else can be hand-edited in tool.json later.
          </p>
          <datalist id="tool-wizard-command-ids">
            {knownCommands.map((command) => (
              <option key={command.id} value={command.id} label={command.title} />
            ))}
          </datalist>
          <datalist id="tool-wizard-source-ids">
            {KNOWN_SOURCES.map((source) => (
              <option key={source.id} value={source.id} label={source.description} />
            ))}
          </datalist>
          {draft.views.map((view, index) => {
            const commandId = view.kind === 'button' ? (view.command || '').trim() : '';
            const unknownCommand = commandId
              && !knownCommands.some((command) => command.id === commandId);
            const sourceId = view.kind !== 'button' && view.kind !== 'status'
              ? (view.source || '').trim()
              : '';
            const unknownSource = sourceId
              && !KNOWN_SOURCES.some((source) => source.id === sourceId);
            return (
              <Fragment key={index}>
                <div className="tool-wizard-view">
                  <span className="tool-wizard-view-kind">{view.kind}</span>
                  {view.kind === 'button' ? (
                    <>
                      <input
                        aria-label={`View ${index + 1} label`}
                        placeholder="Label"
                        value={view.label || ''}
                        onChange={(event) => updateView(index, { label: event.target.value })}
                      />
                      <input
                        aria-label={`View ${index + 1} command`}
                        placeholder="command.id"
                        spellCheck="false"
                        list="tool-wizard-command-ids"
                        value={view.command || ''}
                        onChange={(event) => updateView(index, { command: event.target.value })}
                      />
                    </>
                  ) : view.kind === 'status' ? (
                    <input
                      aria-label={`View ${index + 1} label`}
                      placeholder="Status text"
                      value={view.label || ''}
                      onChange={(event) => updateView(index, { label: event.target.value })}
                    />
                  ) : (
                    <input
                      aria-label={`View ${index + 1} source`}
                      placeholder="data source"
                      spellCheck="false"
                      list="tool-wizard-source-ids"
                      value={view.source || ''}
                      onChange={(event) => updateView(index, { source: event.target.value })}
                    />
                  )}
                  <button
                    type="button"
                    className="hierarchy-button"
                    aria-label={`Remove view ${index + 1}`}
                    onClick={() => removeView(index)}
                  >
                    Remove
                  </button>
                </div>
                {unknownCommand && (
                  <p className="tool-wizard-uniqueness" role="status">
                    {`'${commandId}' is not a known command id — it may still come from a tool.json contributed command.`}
                  </p>
                )}
                {unknownSource && (
                  <p className="tool-wizard-uniqueness" role="status">
                    {`'${sourceId}' is not a source id used by a built-in tool — custom ids render as declared placeholder text.`}
                  </p>
                )}
              </Fragment>
            );
          })}
          <div className="tool-wizard-add-view">
            <span className="micro-label">ADD VIEW</span>
            {VIEW_KINDS.map((kind) => (
              <button
                key={kind}
                type="button"
                className="hierarchy-button"
                onClick={() => addView(kind)}
              >
                {kind}
              </button>
            ))}
          </div>
          {viewsIssue(draft) && (
            <p className="hierarchy-modal-error" role="alert">{viewsIssue(draft)}</p>
          )}
        </>
      ) : (
        <p className="hierarchy-modal-hint">
          React-surface tools render a placeholder instead of views; a body is added
          in code later (ToolHost.jsx), so there is nothing to build here.
        </p>
      ))}

      {step === 3 && (
        <>
          <p className="hierarchy-modal-hint">
            Writes Tools/{draft.id.trim() || '&lt;id&gt;'}/tool.json under the open project,
            then opens the tool window.
          </p>
          <pre className="tool-wizard-preview">
            {JSON.stringify(buildManifest(draft, true), null, 2)}
          </pre>
        </>
      )}

      {error && <p className="hierarchy-modal-error" role="alert">{error}</p>}

      <div className="hierarchy-modal-actions">
        <button
          type="button"
          className="hierarchy-button"
          onClick={() => setStep((current) => Math.max(0, current - 1))}
          disabled={step === 0 || submitting}
        >
          Back
        </button>
        {step < STEPS.length - 1 ? (
          <button
            type="button"
            className="hierarchy-button"
            onClick={() => setStep((current) => current + 1)}
            disabled={Boolean(stepIssue) || submitting}
          >
            Next
          </button>
        ) : (
          <button
            type="button"
            className="hierarchy-button"
            onClick={commitCreate}
            disabled={Boolean(stepIssue) || submitting}
          >
            {submitting ? 'Creating…' : 'Create Tool'}
          </button>
        )}
      </div>
    </div>
  );
}
