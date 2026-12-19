import { useEffect, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';
import {
  CATEGORY_BIT_COUNT,
  PLATFORMS,
  draftFromPayload,
  savePayloadFromDraft,
} from '../projectSettings.js';

function TextRow({ label, value, onChange, readOnly = false }) {
  return (
    <div className="preference-row">
      <label className="preference-row-header" htmlFor={`project-settings-${label}`}>
        <span className="preference-name">{label}</span>
      </label>
      <input
        id={`project-settings-${label}`}
        type="text"
        value={value}
        readOnly={readOnly}
        onChange={readOnly ? undefined : (event) => onChange(event.target.value)}
      />
    </div>
  );
}

function NumberRow({ label, value, onChange }) {
  return (
    <div className="preference-row">
      <label className="preference-row-header" htmlFor={`project-settings-${label}`}>
        <span className="preference-name">{label}</span>
      </label>
      <input
        id={`project-settings-${label}`}
        type="number"
        value={value}
        onChange={(event) => onChange(event.target.value)}
      />
    </div>
  );
}

function ToggleRow({ label, checked, onChange }) {
  return (
    <div className="preference-row preference-toggle-row">
      <label className="preference-toggle-label">
        <input
          type="checkbox"
          checked={checked}
          onChange={(event) => onChange(event.target.checked)}
        />
        <span className="preference-name">{label}</span>
      </label>
    </div>
  );
}

// Read-only display for backend-owned manifest fields (LastUsedScene,
// RegisteredScenes): shown for context, never editable and never sent on save.
function StaticRow({ label, value }) {
  return (
    <div className="preference-row">
      <div className="preference-row-header">
        <span className="preference-name">{label}</span>
      </div>
      <span className="project-settings-static">{value}</span>
    </div>
  );
}

export default function ProjectSettingsTool() {
  const draftRef = useRef(null);
  const [draft, setDraft] = useState(null);
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);

  function setDraftState(next) {
    draftRef.current = next;
    setDraft(next);
  }

  function updateField(field, value) {
    setDraftState({ ...draftRef.current, [field]: value });
  }

  function togglePlatform(platform, checked) {
    const set = new Set(draftRef.current.targetPlatforms);
    if (checked) {
      set.add(platform);
    } else {
      set.delete(platform);
    }
    updateField('targetPlatforms', set);
  }

  function updateCategoryName(bitIndex, value) {
    const names = [...draftRef.current.categoryNames];
    names[bitIndex] = value;
    updateField('categoryNames', names);
  }

  useEffect(() => {
    let active = true;
    sendCommand('project.manifest.get')
      .then((payload) => {
        if (active) setDraftState(draftFromPayload(payload));
      })
      .catch((failure) => {
        if (active) setError(failure.message);
      });

    return () => {
      active = false;
    };
  }, []);

  async function save() {
    setSaving(true);
    setError('');
    try {
      const saved = await sendCommand('project.manifest.save', {
        project: savePayloadFromDraft(draftRef.current),
      });
      setDraftState(draftFromPayload(saved));
    } catch (failure) {
      setError(failure.message);
    } finally {
      setSaving(false);
    }
  }

  if (!draft) {
    return (
      <section className="project-settings-tool" aria-label="Project Settings tool">
        {error
          ? <p className="preferences-error">{error}</p>
          : <p className="muted" role="status">Loading project settings…</p>}
      </section>
    );
  }

  const generalPanel = (
    <fieldset className="preference-group" key="general">
      <legend>General</legend>
      <TextRow label="Project name" value={draft.projectName} onChange={(value) => updateField('projectName', value)} />
      <TextRow label="Startup scene" value={draft.startupScene} onChange={(value) => updateField('startupScene', value)} />
      <StaticRow label="Last used scene (read-only)" value={draft.lastUsedScene || '(none)'} />
      <StaticRow label="Registered scenes (read-only)" value={draft.registeredScenes?.length || 0} />
    </fieldset>
  );

  const platformsPanel = (
    <fieldset className="preference-group" key="platforms">
      <legend>Build targets</legend>
      {PLATFORMS.map((platform) => (
        <ToggleRow
          key={platform}
          label={platform}
          checked={draft.targetPlatforms.has(platform)}
          onChange={(checked) => togglePlatform(platform, checked)}
        />
      ))}
      <p className="preference-name">
        Unchecking every platform falls back to Desktop on save.
      </p>
    </fieldset>
  );

  const renderingPanel = (
    <fieldset className="preference-group" key="rendering">
      <legend>Rendering</legend>
      <TextRow label="Graphics backend" value={draft.graphicsBackend} onChange={(value) => updateField('graphicsBackend', value)} />
      <NumberRow label="Target width" value={draft.targetWidth} onChange={(value) => updateField('targetWidth', value)} />
      <NumberRow label="Target height" value={draft.targetHeight} onChange={(value) => updateField('targetHeight', value)} />
      <ToggleRow
        label="Show cursor in play"
        checked={draft.showCursorInPlay}
        onChange={(checked) => updateField('showCursorInPlay', checked)}
      />
      <p className="preference-name">
        Target resolution is the authored resolution the viewport letterboxes to.
        Blank or invalid numbers keep the saved value on save. &quot;Show cursor
        in play&quot; keeps the OS cursor visible while the simulation runs;
        turn it off for mouse-look style games that need the cursor captured.
      </p>
    </fieldset>
  );

  const editorPanel = (
    <fieldset className="preference-group" key="editor">
      <legend>Editor preferences</legend>
      <NumberRow label="Grid size X" value={draft.gridSizeX} onChange={(value) => updateField('gridSizeX', value)} />
      <NumberRow label="Grid size Y" value={draft.gridSizeY} onChange={(value) => updateField('gridSizeY', value)} />
      <ToggleRow
        label="Show grid"
        checked={draft.showGrid}
        onChange={(checked) => updateField('showGrid', checked)}
      />
      <TextRow label="Gizmo mode" value={draft.gizmoMode} onChange={(value) => updateField('gizmoMode', value)} />
    </fieldset>
  );

  const audioPanel = (
    <fieldset className="preference-group" key="audio">
      <legend>Audio</legend>
      <TextRow label="Audio mixer asset" value={draft.audioMixer} onChange={(value) => updateField('audioMixer', value)} />
      <ToggleRow
        label="Software mixing"
        checked={draft.audioSoftwareMixing}
        onChange={(checked) => updateField('audioSoftwareMixing', checked)}
      />
    </fieldset>
  );

  const contentPanel = (
    <fieldset className="preference-group" key="content">
      <legend>Content</legend>
      <TextRow label="Content root" value={draft.contentRoot} onChange={(value) => updateField('contentRoot', value)} />
      <TextRow label="Assets root" value={draft.assetsRoot} onChange={(value) => updateField('assetsRoot', value)} />
      <TextRow label="Script source root" value={draft.scriptSourceRoot} onChange={(value) => updateField('scriptSourceRoot', value)} />
      <TextRow label="Script output root" value={draft.scriptOutputRoot} onChange={(value) => updateField('scriptOutputRoot', value)} />
      <TextRow label="Scenes root" value={draft.scenesRoot} onChange={(value) => updateField('scenesRoot', value)} />
      <TextRow label="Databases root" value={draft.databasesRoot} onChange={(value) => updateField('databasesRoot', value)} />
      <TextRow label="Content target platform" value={draft.contentTargetPlatform} onChange={(value) => updateField('contentTargetPlatform', value)} />
    </fieldset>
  );

  // Collision category display names (bits 1..31 of the Aether.Physics2D
  // Category enum). Editor-only naming — collider values stay bitmasks.
  const physicsPanel = (
    <fieldset className="preference-group project-settings-physics" key="physics">
      <legend>Physics</legend>
      <p className="preference-name">
        Optional display names for collision category bits; blank falls back to
        the built-in Cat name. Used by the inspector&apos;s category/mask pickers.
      </p>
      <div className="project-settings-category-grid">
        {draft.categoryNames.map((name, index) => (
          <div className="project-settings-category-row" key={`cat-bit-${index + 1}`}>
            <span className="preference-name">{`Bit ${index + 1}`}</span>
            <input
              type="text"
              aria-label={`Collision category ${index + 1} name`}
              placeholder={`Cat${index + 1}`}
              value={name}
              onChange={(event) => updateCategoryName(index, event.target.value)}
            />
          </div>
        ))}
      </div>
    </fieldset>
  );

  return (
    <section className="project-settings-tool" aria-label="Project Settings tool">
      {error && <p className="preferences-error">{error}</p>}
      <div className="preference-toolbar">
        <button
          type="button"
          className="preference-save"
          disabled={saving}
          onClick={save}
        >
          {saving ? 'Saving…' : 'Save project settings'}
        </button>
      </div>
      <div className="preference-scroll">
        <div className="preference-grid project-settings-grid">
          {generalPanel}
          {platformsPanel}
          {renderingPanel}
          {editorPanel}
          {audioPanel}
          {contentPanel}
          {physicsPanel}
        </div>
      </div>
    </section>
  );
}
