import { useCallback, useEffect, useId, useState } from 'react';
import { sendCommand } from '../bridge.js';

// Shared typed shader-parameter widgets (P3). Used by the Inspector's
// dedicated "Shader Parameters" section (InspectorTool.jsx) and by the
// JuiceFX tool's PARAMETERS panel (ShaderFxTool.jsx) so both surfaces edit
// the same data contract:
//
//   kind:    'float' | 'int' | 'bool' | 'float2' | 'float3' | 'float4'
//          | 'color' | 'texture2d'   (the @juicefx annotation strings)
//   value:   number (float/int), boolean (bool), number[] (float2/3/4),
//            rgba array [0..1] or '#rrggbb[aa]' hex string (color),
//            asset-key string (texture2d).
//
// onChange always emits the SAME shape it received (hex string in → hex
// string out, array in → array out) so graph-authored hex defaults and
// engine-stored rgba vectors round-trip without conversion at the call site.

const inputStyle = {
  width: '100%',
  boxSizing: 'border-box',
  background: 'var(--bg-input)',
  border: '1px solid var(--border-subtle)',
  borderRadius: 3,
  color: 'var(--t2d-text-primary)',
  fontSize: 11,
  padding: '1px 4px',
};

const swatchStyle = {
  width: 22,
  height: 18,
  padding: 0,
  border: '1px solid var(--border-subtle)',
  borderRadius: 3,
  background: 'none',
};

const AXIS_COUNT = { float2: 2, float3: 3, float4: 4, color: 4 };

function finiteNumber(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function clamp01(value) {
  return Math.min(1, Math.max(0, value));
}

// RGBA array [0..1] or numeric-lookalike → '#rrggbb' (alpha 1 dropped) /
// '#rrggbbaa' when alpha differs from 1.
function toHexColor(value) {
  const parts = Array.isArray(value) && value.length > 0
    ? value.map((entry) => finiteNumber(entry, 0))
    : [finiteNumber(value, 1), finiteNumber(value, 1), finiteNumber(value, 1), 1];
  const r = Math.round(clamp01(parts[0]) * 255);
  const g = Math.round(clamp01(parts[1] !== undefined ? parts[1] : parts[0]) * 255);
  const b = Math.round(clamp01(parts[2] !== undefined ? parts[2] : parts[0]) * 255);
  const a = Math.round(clamp01(parts[3] === undefined ? 1 : parts[3]) * 255);
  const alpha = a === 255 ? '' : a.toString(16).padStart(2, '0');
  return `#${[r, g, b].map((channel) => channel.toString(16).padStart(2, '0')).join('')}${alpha}`;
}

// '#rrggbb[aa]' → rgba [0..1] floats.
function hexToRgba(text) {
  const hex = String(text ?? '').trim().replace('#', '');
  if (!/^[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$/.test(hex)) return null;
  return [
    parseInt(hex.slice(0, 2), 16) / 255,
    parseInt(hex.slice(2, 4), 16) / 255,
    parseInt(hex.slice(4, 6), 16) / 255,
    hex.length === 8 ? parseInt(hex.slice(6, 8), 16) / 255 : 1,
  ];
}

/**
 * One typed control. `min`/`max` (annotation slider bounds) only affect the
 * float kind: a range slider is rendered alongside the numeric field when
 * both are finite numbers.
 */
export function ShaderParameterControl({
  kind,
  value,
  onChange,
  textureKeys,
  min,
  max,
  disabled,
}) {
  // Hook placement: useId must run unconditionally, even when the texture
  // datalist branch is never taken.
  const datalistId = useId();
  const normalizedKind = String(kind || 'float');

  if (normalizedKind === 'bool') {
    return (
      <input
        type="checkbox"
        aria-label="Shader parameter value"
        disabled={disabled}
        checked={Boolean(value)}
        onChange={(event) => onChange?.(event.target.checked)}
      />
    );
  }

  if (normalizedKind === 'color') {
    const hex = typeof value === 'string' ? (hexToRgba(value) ? value : '#ffffff') : toHexColor(value);
    const commitHex = (nextHex) => {
      if (typeof value === 'string') {
        onChange?.(nextHex);
      } else {
        onChange?.(hexToRgba(nextHex) || hexToRgba(hex) || [1, 1, 1, 1]);
      }
    };
    return (
      <span style={{ display: 'flex', gap: 3, alignItems: 'center' }}>
        <input
          type="color"
          aria-label="Shader parameter color"
          style={swatchStyle}
          disabled={disabled}
          value={toHexColor(typeof value === 'string' ? hexToRgba(value) : value)}
          onChange={(event) => commitHex(event.target.value)}
        />
        <input
          style={{ ...inputStyle, flex: 1 }}
          aria-label="Shader parameter color hex"
          disabled={disabled}
          value={hex}
          onChange={(event) => commitHex(event.target.value)}
        />
      </span>
    );
  }

  if (normalizedKind === 'texture2d') {
    const listId = datalistId;
    return (
      <>
        <input
          style={inputStyle}
          aria-label="Shader parameter texture key"
          disabled={disabled}
          list={listId}
          placeholder="asset key"
          value={String(value ?? '')}
          onChange={(event) => onChange?.(event.target.value)}
        />
        {Array.isArray(textureKeys) && textureKeys.length > 0 && (
          <datalist id={listId}>
            {textureKeys.map((key) => (
              <option key={key} value={key} />
            ))}
          </datalist>
        )}
      </>
    );
  }

  if (AXIS_COUNT[normalizedKind]) {
    const size = AXIS_COUNT[normalizedKind];
    const base = Array.isArray(value) ? value : [finiteNumber(value, 0)];
    return (
      <span style={{ display: 'flex', gap: 2 }}>
        {Array.from({ length: size }, (_, axis) => (
          <input
            key={axis}
            type="number"
            aria-label={`Shader parameter ${normalizedKind} axis ${axis}`}
            style={{ ...inputStyle, width: `${100 / size}%` }}
            disabled={disabled}
            value={finiteNumber(base[axis], 0)}
            onChange={(event) => {
              const next = Array.from({ length: size }, (_, index) => (
                index === axis
                  ? finiteNumber(event.target.value, 0)
                  : finiteNumber(base[index], 0)));
              onChange?.(next);
            }}
          />
        ))}
      </span>
    );
  }

  // float / int (and any unrecognized kind — editable as a number).
  const isInt = normalizedKind === 'int';
  const numberValue = finiteNumber(value, 0);
  const hasSlider = normalizedKind === 'float' &&
    Number.isFinite(Number(min)) && Number.isFinite(Number(max));
  return (
    <span style={{ display: 'flex', gap: 3, alignItems: 'center' }}>
      {hasSlider && (
        <input
          type="range"
          aria-label="Shader parameter value slider"
          disabled={disabled}
          min={Number(min)}
          max={Number(max)}
          step={(Number(max) - Number(min)) / 100 || 0.01}
          value={numberValue}
          onChange={(event) => onChange?.(finiteNumber(event.target.value, numberValue))}
        />
      )}
      <input
        type="number"
        aria-label="Shader parameter value"
        style={{ ...inputStyle, flex: 1 }}
        disabled={disabled}
        step={isInt ? 1 : 'any'}
        value={numberValue}
        onChange={(event) => {
          const parsed = finiteNumber(event.target.value, numberValue);
          onChange?.(isInt ? Math.round(parsed) : parsed);
        }}
      />
    </span>
  );
}

/**
 * The typed editor for a whole parameter list.
 *
 *   parameters — describe metadata: [{ name, kind, default, min?, max? }]
 *   values     — stored values:      [{ name, kind, value }]
 *   onChange   — receives the next full values array
 *
 * A parameter without a stored value displays its default; the value only
 * becomes stored when edited (seeding on write is the backend's job).
 */
export default function ShaderParameterEditor({
  parameters,
  values,
  onChange,
  textureKeys,
  disabled,
}) {
  const storedByName = new Map(
    (Array.isArray(values) ? values : [])
      .filter((entry) => entry && entry.name)
      .map((entry) => [entry.name, entry]));

  const updateValue = (name, kind, next) => {
    const current = Array.isArray(values) ? values : [];
    const index = current.findIndex((entry) => entry?.name === name);
    const nextValues = index >= 0
      ? current.map((entry, position) => (position === index ? { ...entry, kind, value: next } : entry))
      : [...current, { name, kind, value: next }];
    onChange?.(nextValues);
  };

  return (
    <>
      {(Array.isArray(parameters) ? parameters : []).map((meta) => {
        if (!meta?.name) return null;
        const stored = storedByName.get(meta.name);
        const displayValue = stored && 'value' in stored ? stored.value : meta.default;
        return (
          <div
            key={meta.name}
            style={{ border: '1px solid var(--border-subtle)', borderRadius: 4, padding: 4 }}
          >
            <div className="muted" style={{ fontSize: 10 }}>{meta.name}</div>
            <ShaderParameterControl
              kind={stored?.kind || meta.kind}
              value={displayValue}
              min={meta.min}
              max={meta.max}
              textureKeys={textureKeys}
              disabled={disabled}
              onChange={(next) => updateValue(meta.name, meta.kind, next)}
            />
          </div>
        );
      })}
    </>
  );
}

const LEGACY_FIELD_NAMES = new Set(['Color', 'Strength']);

/**
 * Self-contained Inspector section for one selected entity's ShaderComponent.
 * Loads the stored values (shader.params.get) and the effect's annotation
 * (shader.params.describe), seeds missing values / prunes removed ones by
 * writing the merged list back once when the names drift from the annotation,
 * then renders the shared editor. `effectKeyHint` (the card's live
 * EffectPath value) re-describes the section when the effect assignment
 * changes. `onLegacyShadowNames` reports the stored parameter names that
 * shadow the legacy Color/Strength fields so the generic card can hide them.
 */
export function ShaderParametersSection({
  entityId,
  typeName,
  effectKeyHint,
  textureKeys,
  disabled,
  onLegacyShadowNames,
}) {
  const [describe, setDescribe] = useState(null);
  const [values, setValues] = useState([]);
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);

  const load = useCallback(async () => {
    try {
      const got = await sendCommand('shader.params.get', { entityId, componentType: typeName });
      if (!got) return;
      const effectKey = String(effectKeyHint ?? '').trim() || String(got?.effectKey ?? '').trim();
      const described = effectKey
        ? await sendCommand('shader.params.describe', { effectKey }).catch(() => null)
        : null;
      setDescribe(described || { annotated: false, parameters: [] });
      setValues(Array.isArray(got?.parameters) ? got.parameters : []);

      // Seeding / pruning: when the stored names drift from the annotation
      // (effect just assigned or re-saved with different params), write the
      // merged list back once — defaults seed, removed params prune.
      const meta = Array.isArray(described?.parameters) ? described.parameters : [];
      if (described?.annotated && meta.length > 0) {
        const storedNames = new Set((got?.parameters || []).map((entry) => entry?.name));
        const metaNames = new Set(meta.map((entry) => entry?.name));
        const missing = meta.filter((entry) => !storedNames.has(entry.name));
        const extra = (got?.parameters || []).filter((entry) => !metaNames.has(entry?.name));
        if (missing.length > 0 || extra.length > 0) {
          const storedByName = new Map((got?.parameters || []).map((entry) => [entry.name, entry]));
          const merged = meta.map((entry) => ({
            name: entry.name,
            kind: entry.kind,
            value: storedByName.has(entry.name) ? storedByName.get(entry.name).value : entry.default,
          }));
          try {
            const updated = await sendCommand('shader.params.set', {
              entityId,
              componentType: typeName,
              parameters: merged,
            });
            setValues(Array.isArray(updated?.parameters) ? updated.parameters : []);
          } catch {
            // Non-fatal: the un-merged view still renders and edits work.
          }
        }
      }
    } catch (failure) {
      setError(failure?.message || 'Failed to read the shader parameters.');
    }
  }, [entityId, typeName, effectKeyHint]);

  useEffect(() => {
    setDescribe(null);
    setValues([]);
    setError('');
    load();
  }, [load]);

  useEffect(() => {
    const shadows = values
      .filter((entry) => LEGACY_FIELD_NAMES.has(String(entry?.name || '')))
      .map((entry) => entry.name);
    onLegacyShadowNames?.(shadows);
  }, [values, onLegacyShadowNames]);

  const setParameterValues = useCallback(async (nextValues) => {
    setSaving(true);
    setError('');
    try {
      const updated = await sendCommand('shader.params.set', {
        entityId,
        componentType: typeName,
        parameters: nextValues,
      });
      setValues(Array.isArray(updated?.parameters) ? updated.parameters : nextValues);
    } catch (failure) {
      setError(failure?.message || 'Failed to save the shader parameters.');
    } finally {
      setSaving(false);
    }
  }, [entityId, typeName]);

  const meta = describe?.annotated
    ? describe.parameters
    : values.map((entry) => ({ name: entry?.name, kind: entry?.kind, default: null }));

  return (
    <div className="inspector-shader-params" data-testid="shader-params-section">
      <div className="inspector-divider">Shader Parameters</div>
      {error && <p className="inspector-error" role="alert">{error}</p>}
      {meta.length === 0 ? (
        <p className="inspector-empty">
          {describe?.annotated === false
            ? 'This effect exposes no parameters (no @juicefx annotation).'
            : 'Select an effect to edit its parameters.'}
        </p>
      ) : (
        <ShaderParameterEditor
          parameters={meta}
          values={values}
          onChange={setParameterValues}
          textureKeys={textureKeys}
          disabled={disabled || saving}
        />
      )}
    </div>
  );
}
