import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import { ShaderParametersSection } from './ShaderParameterEditor.jsx';

// The tool edits one component type: every scalar goes through the shared
// property.* scene commands; only the Bursts collection (which property.set
// cannot tokenize) uses the dedicated particles.bursts.* pair. The preview
// controls use the dedicated particles.playback/particles.scrub pair and the
// shared read-only viewport.screenshot capture.
const COMPONENT_TYPE = 'ParticleEmitterComponent';
const SHADER_COMPONENT_TYPE = 'ShaderComponent';

// Selection/hierarchy changes reload the whole form. PropertyChanged is
// deliberately NOT a refresh event (the inspector's rule): property.set and
// particles.bursts.set responses patch the edited value locally, so echoing
// them would just re-arm reads without new information.
const REFRESH_EVENTS = new Set(['SelectionChanged', 'SceneHierarchyChanged']);

// Throttled live-preview capture cadence: the screenshot command reuses the
// proven RenderTarget→PNG pipeline, so a slowish cadence keeps the GL readback
// cost negligible.
const PREVIEW_INTERVAL_MS = 250;

// Same debounce discipline as the inspector's curve preview readout.
const CURVE_SUMMARY_DEBOUNCE_MS = 400;

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

// Short per-field hints the schema does not carry; keeps the form self-explanatory.
const FIELD_HINTS = {
  RateOverTime: 'Particles per second, spawned continuously.',
  Bursts: 'Scheduled spawns on top of the rate flow; fire once per playback.',
  EmissionShape: 'Spawn shape sampled by the update system.',
  ShapeExtents: 'Box size / circle radius / edge half-length in local units.',
  MaxParticles: 'Hard cap per emitter; the pool never grows past it.',
  StartLifetime: 'Seconds until a particle dies.',
  StartSpeed: 'Initial speed in units/second.',
  StartSize: 'Uniform render size in units.',
  StartRotation: 'Initial rotation in degrees.',
  StartColor: '0-1 RGBA; A is the start opacity.',
  SizeCurvePath: 'Size over lifetime; empty = start value holds.',
  SpeedCurvePath: 'Speed over lifetime; empty = start value holds.',
  RotationCurvePath: 'Rotation over lifetime; empty = start value holds.',
  ColorCurvePath: 'Color over lifetime; empty = start color holds.',
  GravityCurvePath: 'Gravity scale over lifetime; empty = flat GravityModifier only.',
  Looping: 'Restart emission from t=0 after each cycle.',
  PlayOnAwake: 'Start playing the first time the component enables.',
  SimulationSpace: 'Local particles follow the emitter; World stay where they spawned.',
  GravityModifier: 'Constant gravity scale; 0 disables gravity.',
  TurbulenceStrength: 'Curl-noise strength; 0 disables noise sampling.',
  BlendMode: 'Blend state the render batch groups emitters by.',
  TexturePath: 'Texture asset key; empty = 1×1 white fallback.',
  LayerDepth: 'MonoGame depth sort range 0-1.',
};

function shortHeader(header) {
  return String(header || '').trim() || 'General';
}

export default function ParticleTool() {
  const [schema, setSchema] = useState(null);
  const [values, setValues] = useState({});
  const [selectedId, setSelectedId] = useState(null);
  const [selectedName, setSelectedName] = useState('');
  const [hasEmitter, setHasEmitter] = useState(false);
  const [hasShader, setHasShader] = useState(false);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const mountedRef = useRef(false);
  const requestRef = useRef(0);

  const reportError = useCallback((message) => setError(message), []);

  const load = useCallback(async () => {
    const request = ++requestRef.current;
    setBusy(true);
    try {
      const dto = await sendCommand('hierarchy.refresh');
      const entities = Array.isArray(dto?.entities) ? dto.entities : [];
      const selectedId = dto?.selectedId ?? null;
      const selected = selectedId == null
        ? null
        : entities.find((entity) => entity.id === String(selectedId));
      const typeNames = Array.isArray(selected?.componentTypeNames)
        ? selected.componentTypeNames
        : [];
      const attached = typeNames.some((name) => name === COMPONENT_TYPE);

      if (!mountedRef.current || request !== requestRef.current) return;
      setSelectedId(selectedId == null ? null : String(selectedId));
      setSelectedName(selected?.name || '');
      setHasEmitter(attached);
      setHasShader(typeNames.includes(SHADER_COMPONENT_TYPE));

      if (!selectedId || !attached) {
        setSchema(null);
        setValues({});
        return;
      }

      const componentSchema = await sendCommand('property.describe', { typeName: COMPONENT_TYPE });
      const fields = (Array.isArray(componentSchema?.fields) ? componentSchema.fields : [])
        // Bursts renders as its own list editor; non-browsable members stay hidden.
        .filter((field) => field.name !== 'Bursts' && field.browsable !== false);

      const loaded = {};
      for (const field of fields) {
        try {
          loaded[field.name] = await sendCommand('property.get', {
            entityId: String(selectedId),
            componentTypeName: COMPONENT_TYPE,
            propertyName: field.name,
          });
        } catch {
          // Optional members stay absent; the form renders the rest.
        }
      }

      if (!mountedRef.current || request !== requestRef.current) return;
      setSchema({ ...(componentSchema || { displayName: COMPONENT_TYPE }), fields });
      setValues(loaded);
      setError('');
    } catch (failure) {
      if (mountedRef.current && request === requestRef.current) {
        setError(failureMessage(failure, 'Failed to load the selected emitter.'));
      }
    } finally {
      if (mountedRef.current && request === requestRef.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    const stop = subscribe((envelope) => {
      if (envelope?.name === 'CommandFailed') {
        setError(failureMessage(envelope?.payload, 'A command failed.'));
        return;
      }
      if (REFRESH_EVENTS.has(envelope?.name)) void load();
    });
    void load();
    return () => {
      mountedRef.current = false;
      stop();
    };
  }, [load]);

  // Same raw-value encoding as the inspector's applyValue: the schema converts
  // the token back into the typed property on the live component.
  const applyField = useCallback(async (field, rawValue) => {
    if (!selectedId) {
      setError('Select an entity before editing emitter properties.');
      return;
    }

    try {
      const updated = await sendCommand('property.set', {
        entityId: selectedId,
        componentTypeName: COMPONENT_TYPE,
        propertyName: field.name,
        rawValue,
      });
      setValues((current) => ({ ...current, [field.name]: updated }));
      setError('');
    } catch (failure) {
      setError(failureMessage(failure, `Failed to set '${field.name}'.`));
    }
  }, [selectedId]);

  const groups = useMemo(() => {
    const ordered = [];
    const byHeader = new Map();
    for (const field of schema?.fields ?? []) {
      const header = shortHeader(field.layout?.header);
      let group = byHeader.get(header);
      if (!group) {
        group = { header, fields: [] };
        byHeader.set(header, group);
        ordered.push(group);
      }
      group.fields.push(field);
    }
    return ordered;
  }, [schema]);

  if (!selectedId) {
    return (
      <section className="panel particles-tool" aria-label="Particles emitter editor">
        {error && <p className="preferences-error" role="alert">{error}</p>}
        <p className="muted">Select a GameObject to edit its particle emitter.</p>
      </section>
    );
  }

  if (!hasEmitter) {
    return (
      <section className="panel particles-tool" aria-label="Particles emitter editor">
        {error && <p className="preferences-error" role="alert">{error}</p>}
        <p className="muted">
          {selectedName || 'The selected entity'} has no ParticleEmitterComponent.
          Apply a preset below to create one, or add it from the Inspector.
        </p>
        <PresetsSection entityId={selectedId} onError={reportError} onApplied={load} />
      </section>
    );
  }

  return (
    <section className="panel particles-tool" aria-label={`Particle emitter properties for ${selectedName}`}>
      {error && <p className="preferences-error" role="alert">{error}</p>}
      <p className="particles-tool-status muted" role="status">
        {busy ? 'Loading…' : `Editing ${selectedName || 'selected entity'}.`}
      </p>
      <EmitterPreviewPanel entityId={selectedId} onError={reportError} />
      <div className="inspector-cards">
        {groups.map((group) => (
          <article
            className="inspector-card particles-emitter-card"
            key={group.header}
            aria-label={`${group.header} properties`}
          >
            <div className="inspector-card-header">
              <span>{group.header.toUpperCase()}</span>
            </div>
            <div className="inspector-card-body">
              {group.header === 'Emission' && (
                <BurstListEditor entityId={selectedId} onError={reportError} />
              )}
              {group.fields.map((field) => (
                <ParticleField
                  key={field.name}
                  field={field}
                  value={values[field.name]}
                  onCommit={applyField}
                />
              ))}
            </div>
          </article>
        ))}
      </div>
      <PresetsSection entityId={selectedId} onError={reportError} onApplied={load} />
      <ShaderSection entityId={selectedId} hasShader={hasShader} onError={reportError} />
    </section>
  );
}

// T3 live preview (doc 37): a throttled screenshot loop over the proven
// viewport.screenshot command (ShaderPreviewService's backbuffer→PNG path),
// rendered as the ≤256px base64 thumbnail the response optionally carries —
// no new frame pipeline. The capture is read-only (RunsOnWorker, no
// editor-mode guard), so the loop keeps running while the simulation plays;
// only the toggle and a missing emitter gate it. Honest limitation (same as
// the AI bridge): this shows the whole presented scene view, not an inset
// projection of just the selected emitter.
function EmitterPreviewPanel({ entityId, onError }) {
  const [enabled, setEnabled] = useState(true);
  const [frame, setFrame] = useState(null);
  const [issue, setIssue] = useState('');
  const busyRef = useRef(false);

  useEffect(() => {
    setFrame(null);
    setIssue('');
    if (!entityId || !enabled) return undefined;

    let cancelled = false;
    const capture = async () => {
      if (busyRef.current) return; // never overlap captures
      busyRef.current = true;
      try {
        const dto = await sendCommand('viewport.screenshot', { includeThumbnail: true });
        if (cancelled) return;
        if (dto?.ok && dto.thumbnailBase64) {
          setFrame(`data:image/png;base64,${dto.thumbnailBase64}`);
          setIssue('');
        } else {
          setIssue(dto?.issue || 'capture-failed');
        }
      } catch (failure) {
        if (!cancelled) setIssue(failureMessage(failure, 'Failed to capture the viewport.'));
      } finally {
        busyRef.current = false;
      }
    };

    const timer = window.setInterval(capture, PREVIEW_INTERVAL_MS);
    void capture();
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [entityId, enabled]);

  return (
    <article className="inspector-card particles-preview-card" aria-label="Live emitter preview">
      <div className="inspector-card-header">
        <span>PREVIEW</span>
        <button
          type="button"
          className={`inspector-toggle-button${enabled ? ' is-on' : ''}`}
          aria-label="Live preview capture"
          aria-pressed={enabled}
          title="Capture the live viewport into this panel"
          onClick={() => setEnabled((current) => !current)}
        >
          {enabled ? 'LIVE' : 'OFF'}
        </button>
      </div>
      <div className="inspector-card-body">
        <div className="particles-preview-frame">
          {frame ? (
            <img className="particles-preview-image" src={frame} alt="Live viewport preview" />
          ) : (
            <p className="muted">{enabled ? 'Waiting for the first frame…' : 'Preview capture is off.'}</p>
          )}
        </div>
        {issue && <p className="particles-preview-issue muted" role="status">{issue}</p>}
        <PlaybackControls entityId={entityId} onError={onError} />
      </div>
    </article>
  );
}

// Playback controls for the selected emitter: particles.playback drives the
// component's Play/Stop/Pause/Resume runtime seam and particles.scrub seeks
// the clock. Both are editor-mode-only commands, so while the simulation is
// playing the dispatcher rejects them and the error surfaces here exactly
// like a rejected form edit (degrade gracefully, no retry storm).
function PlaybackControls({ entityId, onError }) {
  const [state, setState] = useState(null);
  const [scrubDraft, setScrubDraft] = useState('');

  const loadStatus = useCallback(() => {
    if (!entityId) return;
    sendCommand('particles.playback', { entityId, componentType: COMPONENT_TYPE, action: 'status' })
      .then((dto) => setState(dto || null))
      .catch(() => setState(null));
  }, [entityId]);

  useEffect(() => {
    setState(null);
    setScrubDraft('');
    loadStatus();
  }, [loadStatus]);

  const send = useCallback((action) => {
    sendCommand('particles.playback', { entityId, componentType: COMPONENT_TYPE, action })
      .then((dto) => {
        // Play/restart/stop are requests the update system consumes on its
        // next pass, so the response's clock is still the pre-action value;
        // the tool shows the settled state (clock 0) immediately.
        setState(dto ? (action === 'play' || action === 'restart' || action === 'stop'
          ? { ...dto, playbackTime: 0 }
          : dto) : null);
        onError('');
      })
      .catch((failure) => onError(failureMessage(failure, `Playback '${action}' failed.`)));
  }, [entityId, onError]);

  const isPaused = Boolean(state?.isPaused);
  const loopPeriod = Number(state?.loopPeriod ?? 0);
  const sliderValue = scrubDraft !== '' ? scrubDraft : String(Number(state?.playbackTime ?? 0));

  const commitScrub = () => {
    const time = Number(scrubDraft);
    if (!Number.isFinite(time) || time < 0) {
      setScrubDraft('');
      return;
    }
    sendCommand('particles.scrub', { entityId, componentType: COMPONENT_TYPE, time })
      .then((dto) => {
        // Same next-pass seam as play: show the scrubbed clock immediately
        // (the response's playbackTime is still the pre-seek value).
        setState(dto ? { ...dto, playbackTime: time } : null);
        setScrubDraft('');
        onError('');
      })
      .catch((failure) => onError(failureMessage(failure, 'Scrub failed.')));
  };

  return (
    <div className="particles-playback" aria-label="Emitter playback controls">
      <div className="particles-playback-row">
        <button
          type="button"
          className="tool-header-action"
          aria-label="Play emitter"
          onClick={() => send('play')}
        >
          Play
        </button>
        <button
          type="button"
          className="tool-header-action"
          aria-label={isPaused ? 'Resume emitter' : 'Pause emitter'}
          aria-pressed={isPaused}
          onClick={() => send(isPaused ? 'resume' : 'pause')}
        >
          {isPaused ? 'Resume' : 'Pause'}
        </button>
        <button
          type="button"
          className="tool-header-action"
          aria-label="Restart emitter"
          title="Full restart: pool cleared, bursts re-fire from the top"
          onClick={() => send('restart')}
        >
          Restart
        </button>
        <button
          type="button"
          className="tool-header-action"
          aria-label="Stop emitter"
          onClick={() => send('stop')}
        >
          Stop
        </button>
        <span className="inspector-hint">
          {state
            ? `${Number(state.playbackTime).toFixed(2)}s / ${loopPeriod.toFixed(2)}s${isPaused ? ' · paused' : ''}`
            : 'Playback state unavailable.'}
        </span>
      </div>
      <label className="particles-playback-scrub">
        <span className="inspector-label">Scrub</span>
        <input
          type="range"
          aria-label="Emitter clock scrub"
          min={0}
          max={loopPeriod > 0 ? loopPeriod : 0}
          step={0.05}
          value={sliderValue}
          disabled={!state || loopPeriod <= 0}
          onChange={(event) => setScrubDraft(event.target.value)}
          onPointerUp={commitScrub}
          onKeyUp={(event) => {
            if (event.key !== 'Enter') return;
            event.preventDefault();
            commitScrub();
          }}
          onBlur={() => setScrubDraft('')}
        />
        <span className="inspector-hint">Drag to seek the emitter clock; bursts between positions are skipped.</span>
      </label>
    </div>
  );
}

// T5 preset library: the bundle's starter emitters (fire/smoke/sparks/rain)
// listed by the read-only particles.preset.list command and applied with
// particles.applyPreset. Apply creates the emitter component on the selected
// GameObject when absent, else overwrites its editable fields; the response is
// followed by a full form reload (same refresh path as selection changes) so
// the form shows the preset's values immediately. MutatesScene, so the
// dispatcher rejects it while the simulation plays and the error surfaces via
// onError like any rejected edit. Curve paths ship empty by design.
function PresetsSection({ entityId, onError, onApplied }) {
  const [presets, setPresets] = useState(null);

  useEffect(() => {
    let cancelled = false;
    sendCommand('particles.preset.list')
      .then((dto) => { if (!cancelled) setPresets(Array.isArray(dto?.presets) ? dto.presets : []); })
      .catch(() => { if (!cancelled) setPresets([]); });
    return () => { cancelled = true; };
  }, []);

  const apply = useCallback((preset) => {
    sendCommand('particles.applyPreset', { entityId, presetId: preset.id })
      .then(() => {
        onError('');
        onApplied?.();
      })
      .catch((failure) => onError(failureMessage(failure, `Failed to apply the '${preset.title}' preset.`)));
  }, [entityId, onError, onApplied]);

  if (!entityId || !presets?.length) return null;

  return (
    <article className="inspector-card particles-preset-card" aria-label="Emitter presets">
      <div className="inspector-card-header">
        <span>PRESETS</span>
      </div>
      <div className="inspector-card-body">
        <p className="muted">
          Starter emitters; applying overwrites the emitter's editable fields and
          leaves the over-lifetime curves empty (link assets afterwards).
        </p>
        <div className="particles-preset-grid">
          {presets.map((preset) => (
            <div className="particles-preset-row" key={preset.id}>
              <div className="particles-preset-text">
                <span className="particles-preset-title">{preset.title}</span>
                <span className="particles-preset-description muted">{preset.description}</span>
              </div>
              <button
                type="button"
                className="tool-header-action"
                aria-label={`Apply the ${preset.title} preset`}
                onClick={() => apply(preset)}
              >
                Apply
              </button>
            </div>
          ))}
        </div>
      </div>
    </article>
  );
}

// One effect-key field with the same draft/commit discipline as the other
// string fields: commits only on an actual change (Enter/onBlur), so repeated
// blurs never dirty the scene. The datalist is fed by assets.keys.
function EffectPathField({ value, effectKeys, onCommit }) {
  const [draft, setDraft] = useState(value);
  useEffect(() => setDraft(value), [value]);
  const commit = () => {
    if (draft === value) return;
    onCommit(draft);
  };

  return (
    <div className="inspector-field">
      <span className="inspector-label">Effect</span>
      <input
        type="text"
        aria-label="Effect asset key"
        list="particles-effect-keys"
        value={draft}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          commit();
        }}
        onBlur={commit}
      />
      <datalist id="particles-effect-keys">
        {effectKeys.map((key) => (
          <option value={key} key={key} />
        ))}
      </datalist>
      <span className="inspector-hint">Effect asset key; empty disables the shader on this emitter.</span>
    </div>
  );
}

// T4 shader link-out: the ShaderComponent on the SAME GameObject drives the
// emitter's effect (ParticleRenderSystem groups by it). Edits go through the
// shared property.* commands (EffectPath/Color/Strength) and the existing
// shader.params.* pair (via the Inspector's ShaderParametersSection); graph
// editing stays in JuiceFX — this tool only links out.
function ShaderSection({ entityId, hasShader, onError }) {
  const [values, setValues] = useState({});
  const [effectKeys, setEffectKeys] = useState([]);
  const [textureKeys, setTextureKeys] = useState([]);
  const [shadowedLegacy, setShadowedLegacy] = useState([]);

  // One assets.keys call per picker type, the inspector/SceneGraph pattern.
  useEffect(() => {
    let cancelled = false;
    sendCommand('assets.keys', { assetType: 'effect' })
      .then((dto) => { if (!cancelled) setEffectKeys(Array.isArray(dto?.keys) ? dto.keys : []); })
      .catch(() => { if (!cancelled) setEffectKeys([]); });
    sendCommand('assets.keys', { assetType: 'texture' })
      .then((dto) => { if (!cancelled) setTextureKeys(Array.isArray(dto?.keys) ? dto.keys : []); })
      .catch(() => { if (!cancelled) setTextureKeys([]); });
    return () => { cancelled = true; };
  }, []);

  useEffect(() => {
    setValues({});
    setShadowedLegacy([]);
    if (!entityId || !hasShader) return undefined;

    let cancelled = false;
    Promise.all([
      sendCommand('property.get', { entityId, componentTypeName: SHADER_COMPONENT_TYPE, propertyName: 'EffectPath' }).catch(() => null),
      sendCommand('property.get', { entityId, componentTypeName: SHADER_COMPONENT_TYPE, propertyName: 'Color' }).catch(() => null),
      sendCommand('property.get', { entityId, componentTypeName: SHADER_COMPONENT_TYPE, propertyName: 'Strength' }).catch(() => null),
    ]).then(([effectPath, color, strength]) => {
      if (cancelled) return;
      setValues({
        EffectPath: effectPath || { displayName: 'Effect', value: '' },
        Color: color || { displayName: 'Color', value: '' },
        Strength: strength || { displayName: 'Strength', value: '' },
      });
    });
    return () => { cancelled = true; };
  }, [entityId, hasShader]);

  const setShaderProperty = useCallback(async (propertyName, rawValue) => {
    try {
      const updated = await sendCommand('property.set', {
        entityId,
        componentTypeName: SHADER_COMPONENT_TYPE,
        propertyName,
        rawValue,
      });
      setValues((current) => ({ ...current, [propertyName]: updated }));
      onError('');
    } catch (failure) {
      onError(failureMessage(failure, `Failed to set '${propertyName}'.`));
    }
  }, [entityId, onError]);

  const effectPath = String(values.EffectPath?.value ?? '');
  const showLegacyColor = !shadowedLegacy.includes('Color');
  const showLegacyStrength = !shadowedLegacy.includes('Strength');

  if (!entityId) return null;

  return (
    <article className="inspector-card particles-shader-card" aria-label="Emitter shader">
      <div className="inspector-card-header">
        <span>SHADER</span>
        <button
          type="button"
          className="tool-header-action"
          aria-label="Open in JuiceFX"
          title="Graph editing happens in the JuiceFX tool"
          onClick={() => sendCommand('tools.open', { id: 'juicefx' }).catch(() => {})}
        >
          JuiceFX…
        </button>
      </div>
      <div className="inspector-card-body">
        {!hasShader ? (
          <p className="muted">
            No ShaderComponent on this GameObject — add one from the Inspector to give the
            emitter a custom effect. (The tool never adds components for you.)
          </p>
        ) : (
          <>
            <EffectPathField
              value={effectPath}
              effectKeys={effectKeys}
              onCommit={(nextValue) => setShaderProperty('EffectPath', nextValue)}
            />
            <datalist id="particles-effect-keys">
              {effectKeys.map((key) => (
                <option value={key} key={key} />
              ))}
            </datalist>
            {showLegacyColor && (
              <ColorField
                label={String(values.Color?.displayName || 'Color')}
                rawValue={String(values.Color?.value ?? '')}
                readOnly={false}
                hint="Legacy tint mapped to the effect's Color parameter."
                hintId="particles-shader-color-hint"
                onCommit={(nextValue) => setShaderProperty('Color', nextValue)}
              />
            )}
            {showLegacyStrength && (
              <NumberField
                label={String(values.Strength?.displayName || 'Strength')}
                rawValue={String(values.Strength?.value ?? '')}
                readOnly={false}
                constraints={{}}
                hint="Legacy demo scalar mapped to the effect's Strength parameter."
                hintId="particles-shader-strength-hint"
                onCommit={(nextValue) => setShaderProperty('Strength', nextValue)}
              />
            )}
            <ShaderParametersSection
              entityId={entityId}
              typeName={SHADER_COMPONENT_TYPE}
              effectKeyHint={effectPath}
              textureKeys={textureKeys}
              onLegacyShadowNames={setShadowedLegacy}
            />
          </>
        )}
      </div>
    </article>
  );
}

function ParticleField({ field, value, onCommit }) {
  const current = value || {};
  const label = current.displayName || field.displayName || field.name;
  const rawValue = String(current.value ?? '');
  const readOnly = Boolean(current.readOnly || field.readOnly || field.layout?.readOnly);
  const constraints = field.constraints || {};
  const allowedValues = Array.isArray(current.allowedValues)
    ? current.allowedValues
    : Array.isArray(field.allowedValues) ? field.allowedValues : [];
  const vectorLabels = Array.isArray(field.widgetOptions?.vectorLabels)
    ? field.widgetOptions.vectorLabels
    : null;
  const hint = FIELD_HINTS[field.name];
  const hintId = `particles-hint-${field.name}`;

  const commit = (nextValue) => {
    if (!readOnly) onCommit(field, nextValue);
  };

  if (field.kind === 'number') {
    return (
      <NumberField
        label={label}
        rawValue={rawValue}
        readOnly={readOnly}
        constraints={constraints}
        hint={hint}
        hintId={hintId}
        onCommit={commit}
      />
    );
  }

  if (field.kind === 'boolean') {
    const checked = rawValue.toLowerCase() === 'true';
    return (
      <div className="inspector-field inspector-toggle-field" aria-describedby={hint ? hintId : undefined}>
        <span className="inspector-label">{label}</span>
        <button
          type="button"
          className={`inspector-toggle-button${checked ? ' is-on' : ''}`}
          aria-label={label}
          aria-pressed={checked}
          disabled={readOnly}
          onClick={() => commit(String(!checked))}
        >
          {checked ? 'ON' : 'OFF'}
        </button>
        {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
      </div>
    );
  }

  if (field.kind === 'enum' && field.widget === 'enumButtons' && allowedValues.length > 0) {
    return (
      <div className="inspector-field inspector-enumbuttons" role="group" aria-label={label}>
        <span className="inspector-label">{label}</span>
        <div className="inspector-enumbuttons-row">
          {allowedValues.map((name) => (
            <button
              type="button"
              key={name}
              className={rawValue === name ? 'is-active' : ''}
              aria-label={`${label} ${name}`}
              aria-pressed={rawValue === name}
              disabled={readOnly}
              onClick={() => commit(name)}
            >
              {name}
            </button>
          ))}
        </div>
      </div>
    );
  }

  if (field.kind === 'enum') {
    return (
      <label className="inspector-field" aria-describedby={hint ? hintId : undefined}>
        <span className="inspector-label">{label}</span>
        <select
          className="inspector-component-menu"
          aria-label={label}
          value={rawValue}
          disabled={readOnly}
          onChange={(event) => commit(event.target.value)}
        >
          {allowedValues.map((name) => (
            <option key={name} value={name}>{name}</option>
          ))}
        </select>
        {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
      </label>
    );
  }

  // Vector2 (ShapeExtents): round-trips as one 'x,y' token, edited per axis.
  if (field.kind === 'vector2') {
    return (
      <Vector2Field
        label={label}
        rawValue={rawValue}
        readOnly={readOnly}
        constraints={constraints}
        vectorLabels={vectorLabels}
        hint={hint}
        hintId={hintId}
        onCommit={commit}
      />
    );
  }

  // Vector4 color (StartColor): 'r,g,b,a' token in the 0-1 range; the picker
  // edits RGB in one commit and alpha gets its own input, like the inspector's
  // swatch path.
  if (field.kind === 'vector4') {
    return (
      <ColorField
        label={label}
        rawValue={rawValue}
        readOnly={readOnly}
        hint={hint}
        hintId={hintId}
        onCommit={commit}
      />
    );
  }

  // Strings: curve references (Over Lifetime) and the texture key. Curve keys
  // get a link-out into the curve authoring flow; the full picker lands in T4.
  if (field.kind === 'string') {
    return (
      <StringField
        label={label}
        rawValue={rawValue}
        readOnly={readOnly}
        field={field}
        hint={hint}
        hintId={hintId}
        onCommit={commit}
      />
    );
  }

  // Other kinds (collections beyond Bursts, gameEvents, ...) have no emitter
  // surface today; render them read-only so nothing is silently dropped.
  return (
    <label className="inspector-field" aria-describedby={hint ? hintId : undefined}>
      <span className="inspector-label">{label}</span>
      <input type="text" aria-label={label} value={rawValue} readOnly disabled />
      {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
    </label>
  );
}

// Numbers keep a local draft and commit the token as-is on Enter/onBlur,
// exactly like the inspector's number fields.
function NumberField({ label, rawValue, readOnly, constraints, hint, hintId, onCommit }) {
  const [draft, setDraft] = useState(rawValue);
  useEffect(() => setDraft(rawValue), [rawValue]);
  const commitDraft = () => {
    if (draft === rawValue) return;
    onCommit(draft);
  };

  return (
    <label className="inspector-field" aria-describedby={hint ? hintId : undefined}>
      <span className="inspector-label">{label}</span>
      <input
        type="number"
        aria-label={label}
        value={draft}
        readOnly={readOnly}
        disabled={readOnly}
        min={constraints.min ?? undefined}
        max={constraints.max ?? undefined}
        step={constraints.step ?? 'any'}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          commitDraft();
        }}
        onBlur={commitDraft}
      />
      {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
    </label>
  );
}

function Vector2Field({ label, rawValue, readOnly, constraints, vectorLabels, hint, hintId, onCommit }) {
  const axes = vectorLabels ?? ['X', 'Y'];
  const parseParts = (token) => {
    const parts = String(token ?? '').split(',').map((part) => part.trim());
    return axes.map((_, index) => {
      const numeric = Number(parts[index]);
      return parts[index] !== '' && Number.isFinite(numeric) ? String(numeric) : '0';
    });
  };
  const [vecDrafts, setVecDrafts] = useState(() => parseParts(rawValue));
  useEffect(() => setVecDrafts(parseParts(rawValue)), [rawValue]); // eslint-disable-line react-hooks/exhaustive-deps
  const commitAxis = (nextDrafts) => {
    setVecDrafts(nextDrafts);
    onCommit(nextDrafts.join(','));
  };

  return (
    <div className="inspector-field particles-vector-field" aria-describedby={hint ? hintId : undefined}>
      <span className="inspector-label">{label}</span>
      <div className="particles-vector-row">
        {axes.map((axis, index) => (
          <label className="particles-vector-axis" key={axis}>
            <span aria-hidden="true">{axis}</span>
            <input
              type="number"
              aria-label={`${label} ${axis}`}
              value={vecDrafts[index] ?? '0'}
              readOnly={readOnly}
              disabled={readOnly}
              step={constraints.step ?? 'any'}
              onChange={(event) => {
                const next = [...vecDrafts];
                next[index] = event.target.value;
                setVecDrafts(next);
              }}
              onKeyDown={(event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                commitAxis(vecDrafts);
              }}
              onBlur={() => commitAxis(vecDrafts)}
            />
          </label>
        ))}
      </div>
      {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
    </div>
  );
}

function ColorField({ label, rawValue, readOnly, hint, hintId, onCommit }) {
  const parseParts = (token) => {
    const parts = String(token ?? '').split(',').map((part) => part.trim());
    return [0, 1, 2, 3].map((index) => {
      const numeric = Number(parts[index]);
      return parts[index] !== '' && Number.isFinite(numeric) ? numeric : index === 3 ? 1 : 0;
    });
  };
  const toHexByte = (channel) => Math.min(255, Math.max(0, Math.round(channel * 255)));
  const hexFromParts = (parts) => `#${parts.slice(0, 3)
    .map((channel) => toHexByte(channel).toString(16).padStart(2, '0'))
    .join('')}`;
  const [colorDraft, setColorDraft] = useState(() => hexFromParts(parseParts(rawValue)));
  const [alphaDraft, setAlphaDraft] = useState(() => String(parseParts(rawValue)[3]));
  useEffect(() => {
    const parts = parseParts(rawValue);
    setColorDraft(hexFromParts(parts));
    setAlphaDraft(String(parts[3]));
  }, [rawValue]); // eslint-disable-line react-hooks/exhaustive-deps
  const commitColor = (hex) => {
    setColorDraft(hex);
    const channels = [1, 3, 5].map((offset) =>
      Number.parseInt(hex.slice(offset, offset + 2), 16) / 255);
    const alpha = Number(alphaDraft);
    const parts = [
      ...channels.map((channel) => channel.toFixed(3)),
      Number.isFinite(alpha) ? alpha.toFixed(3) : '1',
    ];
    onCommit(parts.join(','));
  };
  const commitAlpha = () => {
    const alpha = Number(alphaDraft);
    if (!Number.isFinite(alpha)) return;
    const parts = [
      ...parseParts(rawValue).slice(0, 3).map((channel) => channel.toFixed(3)),
      alpha.toFixed(3),
    ];
    onCommit(parts.join(','));
  };

  return (
    <div className="inspector-field particles-color-field" aria-describedby={hint ? hintId : undefined}>
      <span className="inspector-label">{label}</span>
      <div className="particles-color-row">
        <input
          type="color"
          aria-label={`${label} RGB`}
          value={colorDraft}
          disabled={readOnly}
          onChange={(event) => commitColor(event.target.value)}
        />
        <label className="particles-vector-axis">
          <span aria-hidden="true">A</span>
          <input
            type="number"
            aria-label={`${label} Alpha`}
            value={alphaDraft}
            readOnly={readOnly}
            disabled={readOnly}
            min={0}
            max={1}
            step={0.01}
            onChange={(event) => setAlphaDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key !== 'Enter') return;
              event.preventDefault();
              commitAlpha();
            }}
            onBlur={commitAlpha}
          />
        </label>
      </div>
      {hint && <span className="inspector-hint" id={hintId}>{hint}</span>}
    </div>
  );
}

function StringField({ label, rawValue, readOnly, field, hint, hintId, onCommit }) {
  const assetType = field.references?.assetType;
  const isCurveRef = assetType === 'curve';
  const [draft, setDraft] = useState(rawValue);
  useEffect(() => setDraft(rawValue), [rawValue]);
  const commitDraft = () => {
    if (draft === rawValue) return;
    onCommit(draft);
  };
  const openCurveEditor = () => {
    sendCommand('tools.open', { id: 'curve-editor' }).catch(() => {});
  };

  return (
    <div
      className={`inspector-field${isCurveRef ? ' particles-curve-field' : ''}`}
      aria-describedby={hint || assetType ? hintId : undefined}
    >
      <span className="inspector-label">{label}</span>
      <input
        type="text"
        aria-label={label}
        value={draft}
        readOnly={readOnly}
        disabled={readOnly}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== 'Enter') return;
          event.preventDefault();
          commitDraft();
        }}
        onBlur={commitDraft}
      />
      {isCurveRef && (
        <button
          type="button"
          className="tool-header-action particles-curve-open"
          aria-label={`Open ${label} in CurveEditor`}
          title="Open in CurveEditor"
          onClick={openCurveEditor}
        >
          Curve…
        </button>
      )}
      {isCurveRef && <CurveSummary path={rawValue} />}
      <span className="inspector-hint" id={hintId}>
        {hint || (assetType ? `${assetType} asset key.` : undefined)}
      </span>
    </div>
  );
}

// T4 curve passthrough readout: a cheap summary of the referenced .curve
// asset (key count + default mode) via curve.get, debounced like the
// inspector's curve preview. Editing stays in the CurveEditor — the button
// above links out, this only reports.
function CurveSummary({ path }) {
  const [summary, setSummary] = useState(null);
  const trimmed = String(path ?? '').trim();

  useEffect(() => {
    setSummary(null);
    if (!trimmed) return undefined;

    let cancelled = false;
    const timer = window.setTimeout(() => {
      sendCommand('curve.get', { path: trimmed })
        .then((detail) => {
          if (cancelled) return;
          const keyCount = Array.isArray(detail?.keys) ? detail.keys.length : 0;
          setSummary(`${keyCount} key${keyCount === 1 ? '' : 's'} · ${detail?.defaultMode || 'unknown mode'}`);
        })
        .catch((failure) => {
          if (cancelled) return;
          setSummary(failureMessage(failure, 'Curve could not be read.'));
        });
    }, CURVE_SUMMARY_DEBOUNCE_MS);

    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [trimmed]);

  if (!trimmed) return null;
  return <span className="inspector-hint particles-curve-summary">{summary ?? 'Loading curve…'}</span>;
}

function BurstListEditor({ entityId, onError }) {
  const [bursts, setBursts] = useState([]);
  const [loaded, setLoaded] = useState(false);
  // Enter on an input commits, then the following blur would re-commit the
  // same list; remember the last sent payload so the duplicate is skipped.
  const lastSentRef = useRef('');

  useEffect(() => {
    if (!entityId) {
      setBursts([]);
      setLoaded(false);
      return undefined;
    }

    let cancelled = false;
    sendCommand('particles.bursts.get', { entityId, componentType: COMPONENT_TYPE })
      .then((dto) => {
        if (cancelled) return;
        setBursts((Array.isArray(dto?.bursts) ? dto.bursts : []).map(toDraft));
        setLoaded(true);
      })
      .catch((failure) => {
        if (!cancelled) onError(failureMessage(failure, 'Failed to read the burst list.'));
      });
    return () => { cancelled = true; };
  }, [entityId, onError]);

  // The whole list is the commit unit: one particles.bursts.set per edit keeps
  // the typed list on the component consistent (validation and ordering happen
  // backend-side).
  const commit = (nextDrafts) => {
    setBursts(nextDrafts);
    const payload = nextDrafts.map((burst) => ({
      time: Number(burst.time),
      count: Math.max(0, Math.round(Number(burst.count))),
    }));
    if (payload.some((burst) => !Number.isFinite(burst.time) || !Number.isFinite(burst.count))) {
      onError('Burst time and count must be numbers.');
      return;
    }

    const token = JSON.stringify(payload);
    if (token === lastSentRef.current) return;
    lastSentRef.current = token;

    sendCommand('particles.bursts.set', {
      entityId,
      componentType: COMPONENT_TYPE,
      bursts: payload,
    })
      .then((dto) => {
        setBursts((Array.isArray(dto?.bursts) ? dto.bursts : []).map(toDraft));
        onError('');
      })
      .catch((failure) => onError(failureMessage(failure, 'Failed to set the burst list.')));
  };

  const patchRow = (index, key, nextValue) => {
    setBursts((current) => current.map((burst, position) => (
      position === index ? { ...burst, [key]: nextValue } : burst)));
  };
  const commitRow = (index, key) => {
    const next = bursts.map((burst, position) => (
      position === index ? { ...burst, [key]: burst[key] } : burst));
    commit(next);
  };
  const removeRow = (index) => commit(bursts.filter((_, position) => position !== index));
  const addRow = () => commit([...bursts, { time: '0', count: '10' }]);

  return (
    <div className="particles-bursts" aria-label="Scheduled bursts">
      <div className="particles-bursts-head">
        <span className="inspector-label">Bursts</span>
        <button
          type="button"
          className="tool-header-action"
          aria-label="Add burst"
          onClick={addRow}
        >
          Add burst
        </button>
      </div>
      {loaded && bursts.length === 0 && (
        <span className="inspector-hint">No bursts — only the rate flow spawns.</span>
      )}
      {bursts.map((burst, index) => (
        <div className="particles-burst-row" key={index}>
          <label className="particles-vector-axis">
            <span aria-hidden="true">T</span>
            <input
              type="number"
              aria-label={`Burst ${index + 1} time`}
              value={burst.time}
              min={0}
              step={0.01}
              onChange={(event) => patchRow(index, 'time', event.target.value)}
              onKeyDown={(event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                commitRow(index, 'time');
              }}
              onBlur={() => commitRow(index, 'time')}
            />
          </label>
          <label className="particles-vector-axis">
            <span aria-hidden="true">N</span>
            <input
              type="number"
              aria-label={`Burst ${index + 1} count`}
              value={burst.count}
              min={0}
              step={1}
              onChange={(event) => patchRow(index, 'count', event.target.value)}
              onKeyDown={(event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                commitRow(index, 'count');
              }}
              onBlur={() => commitRow(index, 'count')}
            />
          </label>
          <button
            type="button"
            className="tool-header-action"
            aria-label={`Remove burst ${index + 1}`}
            title="Remove burst"
            onClick={() => removeRow(index)}
          >
            ✕
          </button>
        </div>
      ))}
      <span className="inspector-hint">Seconds into playback, on top of the rate flow.</span>
    </div>
  );
}

function toDraft(burst) {
  return {
    time: String(Number(burst?.time ?? 0)),
    count: String(Math.round(Number(burst?.count ?? 0))),
  };
}
