import { useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import {
  THEME_GROUPS,
  THEME_TOKENS,
  applyThemeFx,
  applyThemeOverrides,
  cssVarName,
  readThemeFx,
  readThemeOverrides,
  themePayloadObject,
} from '../theme.js';
import ColorPicker from './ColorPicker.jsx';

// Global effect toggles, previewed live like colors and persisted only by
// settings.save. Keys mirror UserSettingsDto.ThemeFx.
const FX_TOGGLES = [
  { key: 'glow', label: 'Glow' },
  { key: 'bloom', label: 'Bloom' },
  { key: 'viewportAmbientGlow', label: 'Viewport ambient glow' },
];

const TABS = [
  { id: 'colors', label: 'Colors' },
  { id: 'effects', label: 'Effects' },
  { id: 'css', label: 'CSS' },
  { id: 'presets', label: 'Presets' },
];

function FxToggleRow({ toggle, checked, onChange }) {
  return (
    <div className="preference-row preference-toggle-row">
      <label className="preference-toggle-label">
        <input
          type="checkbox"
          checked={checked}
          onChange={(event) => onChange(toggle.key, event.target.checked)}
        />
        <span className="preference-name">{toggle.label}</span>
      </label>
    </div>
  );
}

function ColorRow({ token, value, onChange, onReset }) {
  return (
    <div className="preference-row">
      <div className="preference-row-header">
        <span className="preference-name">{token}</span>
        <button type="button" className="preference-reset" onClick={() => onReset(token)}>
          Reset
        </button>
      </div>
      <ColorPicker token={token} value={value} onChange={onChange} />
    </div>
  );
}

function TabBar({ active, onSelect }) {
  return (
    <div className="preference-tabs" role="tablist">
      {TABS.map((tab) => (
        <button
          key={tab.id}
          type="button"
          role="tab"
          aria-selected={active === tab.id}
          className={`preference-tab${active === tab.id ? ' active' : ''}`}
          onClick={() => onSelect(tab.id)}
        >
          {tab.label}
        </button>
      ))}
    </div>
  );
}

// Read-only inspector row for one --t2d-* token: name, the computed value the
// browser currently resolves, and a one-click copy in CSS declaration form.
function TokenRow({ token }) {
  const name = cssVarName(token);
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim() || '(unset)';
  return (
    <tr>
      <td>{name}</td>
      <td>{value}</td>
      <td>
        <button
          type="button"
          className="preference-reset"
          onClick={() => navigator.clipboard?.writeText(`${name}: ${value};`).catch(() => {})}
        >
          Copy as CSS
        </button>
      </td>
    </tr>
  );
}

export default function PreferencesTool() {
  const settingsRef = useRef(null);
  const draftRef = useRef({});
  const persistentRef = useRef({});
  const fxDraftRef = useRef({ glow: true, bloom: true, viewportAmbientGlow: true });
  const fxPersistentRef = useRef(fxDraftRef.current);
  const cssDraftRef = useRef('');
  const cssEnabledRef = useRef(false);
  const previewTimerRef = useRef(null);
  const savedRef = useRef(false);
  const [settings, setSettings] = useState(null);
  const [draft, setDraft] = useState({});
  const [fx, setFx] = useState(fxDraftRef.current);
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  const [activeTab, setActiveTab] = useState('colors');
  // User CSS tab state (theme.usercss.* commands own the files).
  const [cssDraft, setCssDraft] = useState('');
  const [cssEnabled, setCssEnabled] = useState(false);
  const [cssSaving, setCssSaving] = useState(false);
  const [cssInfoOpen, setCssInfoOpen] = useState(false);
  const [generatedCss, setGeneratedCss] = useState('');
  // Presets tab state (theme.preset.* commands).
  const [presets, setPresets] = useState(null);
  const [presetNote, setPresetNote] = useState('');

  function setSettingsState(next) {
    settingsRef.current = next;
    setSettings(next);
  }

  function setDraftState(next) {
    draftRef.current = next;
    setDraft(next);
  }

  function setFxDraftState(next) {
    fxDraftRef.current = next;
    setFx(next);
  }

  function setCssDraftState(next) {
    cssDraftRef.current = next;
    setCssDraft(next);
  }

  function setCssEnabledState(next) {
    cssEnabledRef.current = next;
    setCssEnabled(next);
  }

  function queuePreview(nextDraft) {
    if (previewTimerRef.current) clearTimeout(previewTimerRef.current);
    previewTimerRef.current = setTimeout(() => {
      previewTimerRef.current = null;
      const overrides = readThemeOverrides(nextDraft);
      sendCommand('theme.preview.set', {
        themeColors: overrides,
        themeFx: { ...fxDraftRef.current },
      }).catch((failure) => {
        setError(failure.message);
      });
    }, 80);
  }

  useEffect(() => {
    let active = true;
    sendCommand('settings.load')
      .then((loaded) => {
        if (!active) return;
        const overrides = readThemeOverrides(loaded?.themeColors);
        const fx = readThemeFx(loaded?.themeFx);
        setSettingsState(loaded ?? { themeColors: {} });
        setDraftState(overrides);
        persistentRef.current = overrides;
        setFxDraftState(fx);
        applyThemeFx(fx);
      })
      .catch((failure) => {
        if (active) setError(failure.message);
      });

    // User CSS and presets are file-backed and owned by the theme.usercss.* /
    // theme.preset.* commands; both load alongside the settings.
    sendCommand('theme.usercss.get')
      .then((state) => {
        if (!active) return;
        setCssDraftState(state && typeof state.userCss === 'string' ? state.userCss : '');
        setCssEnabledState(state?.userCssEnabled === true);
      })
      .catch(() => {});
    sendCommand('theme.preset.list')
      .then((result) => {
        if (active) setPresets(Array.isArray(result?.presets) ? result.presets : []);
      })
      .catch(() => {});

    const unsubscribe = subscribe((envelope) => {
      if (envelope?.name !== 'SettingsChanged' && envelope?.name !== 'ThemePreviewChanged') return;
      const payload = themePayloadObject(envelope.payload);
      if (!payload || !Object.prototype.hasOwnProperty.call(payload, 'themeColors')) return;

      const overrides = readThemeOverrides(payload.themeColors);
      if (envelope.name === 'SettingsChanged') {
        setSettingsState(payload);
        persistentRef.current = overrides;
        setDraftState(overrides);
        if (Object.prototype.hasOwnProperty.call(payload, 'themeFx')) {
          const persistedFx = readThemeFx(payload.themeFx);
          fxPersistentRef.current = persistedFx;
          setFxDraftState(persistedFx);
        }
      }
      applyThemeOverrides(overrides);
      // A payload without themeFx (e.g. an older preview) must not clobber the
      // current fx draft, so only apply fx that actually arrived.
      if (Object.prototype.hasOwnProperty.call(payload, 'themeFx')) {
        applyThemeFx(payload.themeFx);
      }
    });

    return () => {
      active = false;
      unsubscribe();
      if (previewTimerRef.current) {
        clearTimeout(previewTimerRef.current);
        previewTimerRef.current = null;
      }
      if (!savedRef.current) {
        sendCommand('theme.preview.clear').catch(() => {});
      }
    };
  }, []);

  function updateToken(token, value) {
    const next = { ...draftRef.current, [token]: value };
    setDraftState(next);
    applyThemeOverrides(readThemeOverrides(next));
    queuePreview(next);
  }

  function resetToken(token) {
    const next = { ...draftRef.current };
    delete next[token];
    setDraftState(next);
    applyThemeOverrides(readThemeOverrides(next));
    queuePreview(next);
  }

  function updateFx(key, value) {
    const next = { ...fxDraftRef.current, [key]: value };
    setFxDraftState(next);
    applyThemeFx(next);
    queuePreview(draftRef.current);
  }

  async function save() {
    const overrides = readThemeOverrides(draftRef.current);
    setSaving(true);
    setError('');
    try {
      if (previewTimerRef.current) {
        clearTimeout(previewTimerRef.current);
        previewTimerRef.current = null;
      }
      const fresh = await sendCommand('settings.load');
      const freshSettings = themePayloadObject(fresh) ?? { themeColors: {} };
      const fxDraft = readThemeFx(fxDraftRef.current);
      const nextSettings = {
        ...freshSettings,
        themeColors: overrides,
        themeFx: fxDraft,
      };
      const saved = await sendCommand('settings.save', { settings: nextSettings });
      const savedPayload = themePayloadObject(saved);
      const savedOverrides = readThemeOverrides(savedPayload?.themeColors);
      const savedFx = readThemeFx(savedPayload?.themeFx);
      savedRef.current = true;
      setSettingsState(savedPayload ?? nextSettings);
      setDraftState(savedOverrides);
      persistentRef.current = savedOverrides;
      setFxDraftState(savedFx);
      fxPersistentRef.current = savedFx;
      applyThemeOverrides(savedOverrides);
      applyThemeFx(savedFx);
      // Save leaves the native window open (no onClose)
    } catch (failure) {
      setError(failure.message);
    } finally {
      setSaving(false);
    }
  }

  // --- CSS tab handlers -----------------------------------------------------

  function updateCssDraft(text) {
    setCssDraftState(text);
  }

  // Saving css persists it app-data side (never in settings.json) and emits
  // SettingsChanged so the shell and every tool window re-apply the injection.
  async function saveCss() {
    setCssSaving(true);
    setError('');
    try {
      const result = await sendCommand('theme.usercss.set', {
        css: cssDraftRef.current,
        enabled: cssEnabledRef.current,
      });
      setCssDraftState(typeof result?.userCss === 'string' ? result.userCss : cssDraftRef.current);
    } catch (failure) {
      setError(failure.message);
    } finally {
      setCssSaving(false);
    }
  }

  async function toggleCssEnabled(next) {
    setError('');
    try {
      await sendCommand('theme.usercss.set', {
        css: cssDraftRef.current,
        enabled: next,
      });
      setCssEnabledState(next);
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function clearCss() {
    setError('');
    try {
      await sendCommand('theme.usercss.clear');
      setCssDraftState('');
      setCssEnabledState(false);
    } catch (failure) {
      setError(failure.message);
    }
  }

  function importCssFile(event) {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    file.text().then((text) => setCssDraftState(text)).catch(() => {});
  }

  async function inspectCss() {
    setError('');
    try {
      const info = await sendCommand('theme.cssinfo.get');
      setGeneratedCss(typeof info?.css === 'string' ? info.css : '');
      setCssInfoOpen(true);
    } catch (failure) {
      setError(failure.message);
    }
  }

  // --- Presets tab handlers -------------------------------------------------

  // Apply copies the preset tokens into the draft (previewed live); the token
  // set comes normalized from theme.preset.apply. Only the existing Save
  // preferences button persists anything.
  async function applyPreset(preset) {
    setError('');
    try {
      const applied = await sendCommand('theme.preset.apply', {
        id: preset?.id,
        source: preset?.source,
      });
      const tokens = readThemeOverrides(applied?.themeColors);
      setDraftState(tokens);
      applyThemeOverrides(tokens);
      queuePreview(tokens);
      setPresetNote(`Applied "${applied?.name ?? preset?.id}" to the draft — use Save preferences to persist it.`);
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function importPreset(event) {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    setError('');
    try {
      const json = await file.text();
      await sendCommand('theme.preset.import', { json });
      const result = await sendCommand('theme.preset.list');
      setPresets(Array.isArray(result?.presets) ? result.presets : []);
      setPresetNote(`Imported "${file.name}".`);
    } catch (failure) {
      setError(failure.message);
    }
  }

  const colorsPanel = (
    <div className="preference-grid">
      {THEME_GROUPS.map((group) => (
        <fieldset className="preference-group" key={group.title}>
          <legend>{group.title}</legend>
          {group.tokens.map((token) => (
            <ColorRow
              key={token}
              token={token}
              value={draft[token]}
              onChange={updateToken}
              onReset={resetToken}
            />
          ))}
        </fieldset>
      ))}
    </div>
  );

  const effectsPanel = (
    <fieldset className="preference-group preference-effects" key="effects">
      <legend>Effects</legend>
      {FX_TOGGLES.map((toggle) => (
        <FxToggleRow
          key={toggle.key}
          toggle={toggle}
          checked={fx[toggle.key]}
          onChange={updateFx}
        />
      ))}
    </fieldset>
  );

  const cssInspector = cssInfoOpen && (
    <div className="preference-css-inspector">
      <div className="preference-css-inspector-header">
        <span className="micro-label cyan">GENERATED THEME.CSS (READ-ONLY)</span>
        <button type="button" className="preference-reset" onClick={() => setCssInfoOpen(false)}>
          Close
        </button>
      </div>
      <pre className="preference-css-source">{generatedCss}</pre>
      <table className="preference-token-table">
        <thead>
          <tr>
            <th>Token</th>
            <th>Computed value</th>
            <th aria-label="Copy" />
          </tr>
        </thead>
        <tbody>
          {THEME_TOKENS.map((token) => (
            <TokenRow key={token} token={token} />
          ))}
        </tbody>
      </table>
    </div>
  );

  const cssPanel = (
    <div className="preference-css-panel">
      <p className="preference-css-hint">
        Custom CSS styles the React tool windows and chrome only — the native
        viewport stays themed through the color tokens. Broken syntax is dropped
        rule by rule by the browser; nothing crashes.
      </p>
      <textarea
        className="preference-css-area"
        spellCheck="false"
        value={cssDraft}
        onChange={(event) => updateCssDraft(event.target.value)}
        placeholder="/* user-theme.css */"
      />
      <div className="preference-css-actions">
        <label className="preference-toggle-label">
          <input
            type="checkbox"
            checked={cssEnabled}
            onChange={(event) => toggleCssEnabled(event.target.checked)}
          />
          <span className="preference-name">Enable custom CSS</span>
        </label>
        <label className="preference-import">
          <input type="file" accept=".css,text/css" onChange={importCssFile} />
          <span className="preference-name">Import .css file</span>
        </label>
        <button type="button" className="preference-save" disabled={cssSaving} onClick={saveCss}>
          {cssSaving ? 'Saving…' : 'Save CSS'}
        </button>
        <button type="button" className="preference-reset" onClick={clearCss}>
          Clear
        </button>
      </div>
      <div className="preference-css-actions">
        <button type="button" className="preference-reset" onClick={inspectCss}>
          {cssInfoOpen ? 'Refresh default CSS' : 'Inspect default CSS'}
        </button>
      </div>
      {cssInspector}
    </div>
  );

  const presetsPanel = (
    <div className="preference-presets">
      <div className="preference-css-actions">
        <label className="preference-import">
          <input type="file" accept=".json,application/json" onChange={importPreset} />
          <span className="preference-name">Import .json preset</span>
        </label>
      </div>
      {presetNote && <p className="preference-css-hint">{presetNote}</p>}
      <div className="preference-preset-list">
        {(presets ?? []).map((preset) => (
          <div className="preference-preset-row" key={`${preset.source}:${preset.id}`}>
            <div className="preference-preset-info">
              <span className="preference-name">{preset.name}</span>
              <span className="preference-preset-source">{preset.source}</span>
            </div>
            <button type="button" className="preference-reset" onClick={() => applyPreset(preset)}>
              Apply
            </button>
          </div>
        ))}
      </div>
    </div>
  );

  return (
    <section className="preferences-tool">
      {error && <p className="preferences-error">{error}</p>}
      <div className="preference-toolbar">
        <button
          type="button"
          className="preference-save"
          disabled={!settings || saving}
          onClick={save}
        >
          {saving ? 'Saving…' : 'Save preferences'}
        </button>
      </div>
      <TabBar active={activeTab} onSelect={setActiveTab} />
      <div className="preference-scroll">
        {activeTab === 'colors' && colorsPanel}
        {activeTab === 'effects' && effectsPanel}
        {activeTab === 'css' && cssPanel}
        {activeTab === 'presets' && presetsPanel}
      </div>
    </section>
  );
}
