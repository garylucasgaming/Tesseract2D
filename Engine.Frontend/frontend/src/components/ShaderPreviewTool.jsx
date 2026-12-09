import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';

const DEFAULT_COLOR = [1, 1, 1, 1];
const DEFAULT_STRENGTH = 1;
const COLOR_HEX_DEFAULT = '#ffffff';
const STRENGTH_RANGE_MAX = 1;

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

function colorToHex(color) {
  if (!Array.isArray(color) || color.length !== 4) return COLOR_HEX_DEFAULT;
  const channel = (value) => Math.max(0, Math.min(255, Math.round(value * 255)));
  return `#${channel(color[0]).toString(16).padStart(2, '0')}`
    + `${channel(color[1]).toString(16).padStart(2, '0')}`
    + `${channel(color[2]).toString(16).padStart(2, '0')}`;
}

function hexToColor(hex) {
  const match = /^#?([0-9a-f]{6})$/i.exec(String(hex ?? '').trim());
  if (!match) return null;
  const value = parseInt(match[1], 16);
  return [
    ((value >> 16) & 0xff) / 255,
    ((value >> 8) & 0xff) / 255,
    (value & 0xff) / 255,
    1,
  ];
}

export default function ShaderPreviewTool() {
  const [effectKeys, setEffectKeys] = useState([]);
  const [textureKeys, setTextureKeys] = useState([]);
  const [effectKey, setEffectKey] = useState('');
  const [inputTextureKey, setInputTextureKey] = useState('');
  const [colorHex, setColorHex] = useState(COLOR_HEX_DEFAULT);
  const [strength, setStrength] = useState(DEFAULT_STRENGTH);
  const [preview, setPreview] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('No effect selected');
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Discovered effect/texture keys (same assets.keys pattern the Inspector
  // pickers use). Failures leave the previous lists; fields stay free-text.
  const loadAssetKeys = useCallback(async () => {
    try {
      const [effects, textures] = await Promise.all([
        sendCommand('assets.keys', { assetType: 'effect' }).catch(() => null),
        sendCommand('assets.keys', { assetType: 'texture' }).catch(() => null),
      ]);
      if (!mountedRef.current) return;
      setEffectKeys(Array.isArray(effects?.keys) ? effects.keys : []);
      setTextureKeys(Array.isArray(textures?.keys) ? textures.keys : []);
    } catch (failure) {
      if (mountedRef.current) setError(failureMessage(failure, 'Failed to list asset keys.'));
    }
  }, []);

  useEffect(() => {
    loadAssetKeys();
  }, [loadAssetKeys]);

  const renderPreview = useCallback(async (request) => {
    const payload = {
      effectKey: request.effectKey,
      inputTextureKey: request.inputTextureKey || undefined,
      color: request.color,
      strength: request.strength,
    };
    setBusy(true);
    try {
      const result = await sendCommand('shader.preview.render', payload);
      if (!mountedRef.current) return;
      setPreview({
        width: result?.width || 0,
        height: result?.height || 0,
        dataUrl: result?.dataUrl || '',
        issue: result?.issue || null,
      });
      setStatus(result?.issue
        ? `Issue: ${result.issue}`
        : `Rendered ${request.effectKey}${request.inputTextureKey ? ` over ${request.inputTextureKey}` : ''}`);
      setError('');
    } catch (failure) {
      if (!mountedRef.current) return;
      setPreview(null);
      setError(failureMessage(failure, `Failed to render '${request.effectKey}'.`));
    } finally {
      if (mountedRef.current) setBusy(false);
    }
  }, []);

  // The hot-reload watcher rebuilds content and queues fresh effect loads in
  // the background; re-render the current request so the preview shows the
  // newly compiled effect. ProjectFilesChanged nudges the key lists too.
  useEffect(() => subscribe((envelope) => {
    if (envelope?.name === 'ShaderEffectsReloaded' || envelope?.name === 'ProjectFilesChanged') {
      loadAssetKeys();
      if (envelope?.name === 'ShaderEffectsReloaded' && effectKey) {
        renderPreview({ effectKey, inputTextureKey, color: hexToColor(colorHex) ?? DEFAULT_COLOR, strength });
      }
    }
  }), [effectKey, inputTextureKey, colorHex, strength, loadAssetKeys, renderPreview]);

  const onRender = useCallback(() => {
    const key = effectKey.trim();
    if (!key) {
      setError('Select an effect asset key first.');
      return;
    }
    renderPreview({ effectKey: key, inputTextureKey: inputTextureKey.trim(), color: hexToColor(colorHex) ?? DEFAULT_COLOR, strength });
  }, [effectKey, inputTextureKey, colorHex, strength, renderPreview]);

  return (
    <section className="panel shader-preview-tool" aria-label="ShaderPreview">
      {error && <div className="hierarchy-error sprite-editor-error" role="alert">{error}</div>}

      <div className="sprite-editor-toolbar">
        <label className="hierarchy-field sprite-editor-control">
          <span className="micro-label">EFFECT</span>
          <input
            className="hierarchy-scene-select"
            list="shader-preview-effect-keys"
            value={effectKey}
            placeholder="duotone"
            onChange={(event) => setEffectKey(event.target.value)}
          />
          <datalist id="shader-preview-effect-keys">
            {(Array.isArray(effectKeys) ? effectKeys : []).map((key) => (
              <option value={key} key={key} />
            ))}
          </datalist>
        </label>

        <label className="hierarchy-field sprite-editor-control">
          <span className="micro-label">INPUT TEXTURE</span>
          <select
            className="hierarchy-scene-select"
            value={inputTextureKey}
            onChange={(event) => setInputTextureKey(event.target.value)}
          >
            <option value="">Checker (built-in)</option>
            {(Array.isArray(textureKeys) ? textureKeys : []).map((key) => (
              <option value={key} key={key}>{key}</option>
            ))}
          </select>
        </label>
      </div>

      <div className="sprite-editor-toolbar">
        <label className="hierarchy-field sprite-editor-control">
          <span className="micro-label">COLOR</span>
          <input
            type="color"
            value={colorHex}
            onChange={(event) => setColorHex(event.target.value)}
            disabled={busy}
          />
        </label>

        <label className="hierarchy-field sprite-editor-control">
          <span className="micro-label">STRENGTH</span>
          <input
            type="range"
            min={0}
            max={STRENGTH_RANGE_MAX}
            step={0.01}
            value={strength}
            onChange={(event) => setStrength(Number(event.target.value))}
            disabled={busy}
          />
          <span className="console-filter">{strength.toFixed(2)}</span>
        </label>

        <button type="button" className="hierarchy-button" onClick={onRender} disabled={busy}>
          Render
        </button>
        <button
          type="button"
          className="hierarchy-button"
          onClick={() => sendCommand('shader.reloadEffects', {}).catch(
            (failure) => mountedRef.current && setError(failureMessage(failure, 'Reload failed.')),
          )}
          disabled={busy}
        >
          Reload effects
        </button>
        <span className="console-filter">{busy ? 'BUSY' : 'IDLE'}</span>
      </div>

      <div className="sprite-editor-layout">
        <div className="sprite-editor-canvas-pane">
          {preview?.dataUrl ? (
            <img
              className="sprite-editor-canvas"
              src={preview.dataUrl}
              alt={`Preview of ${effectKey}`}
              width={preview.width}
              height={preview.height}
            />
          ) : (
            <p className="hierarchy-empty">
              {preview?.issue ? `Preview unavailable (${preview.issue}).` : 'Render a compiled effect to see the preview.'}
            </p>
          )}
        </div>
        <p className="muted">{status}</p>
      </div>
    </section>
  );
}
