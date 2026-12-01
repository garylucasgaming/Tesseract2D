import { useEffect, useRef, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import {
  THEME_GROUPS,
  applyThemeOverrides,
  readThemeOverrides,
  themePayloadObject,
} from '../theme.js';
import ColorPicker from './ColorPicker.jsx';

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

export default function PreferencesTool() {
  const settingsRef = useRef(null);
  const draftRef = useRef({});
  const persistentRef = useRef({});
  const previewTimerRef = useRef(null);
  const savedRef = useRef(false);
  const [settings, setSettings] = useState(null);
  const [draft, setDraft] = useState({});
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);

  function setSettingsState(next) {
    settingsRef.current = next;
    setSettings(next);
  }

  function setDraftState(next) {
    draftRef.current = next;
    setDraft(next);
  }

  function queuePreview(nextDraft) {
    if (previewTimerRef.current) clearTimeout(previewTimerRef.current);
    previewTimerRef.current = setTimeout(() => {
      previewTimerRef.current = null;
      const overrides = readThemeOverrides(nextDraft);
      sendCommand('theme.preview.set', { themeColors: overrides }).catch((failure) => {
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
        setSettingsState(loaded ?? { themeColors: {} });
        setDraftState(overrides);
        persistentRef.current = overrides;
      })
      .catch((failure) => {
        if (active) setError(failure.message);
      });

    const unsubscribe = subscribe((envelope) => {
      if (envelope?.name !== 'SettingsChanged' && envelope?.name !== 'ThemePreviewChanged') return;
      const payload = themePayloadObject(envelope.payload);
      if (!payload || !Object.prototype.hasOwnProperty.call(payload, 'themeColors')) return;

      const overrides = readThemeOverrides(payload.themeColors);
      if (envelope.name === 'SettingsChanged') {
        setSettingsState(payload);
        persistentRef.current = overrides;
        setDraftState(overrides);
      }
      applyThemeOverrides(overrides);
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
      const nextSettings = { ...freshSettings, themeColors: overrides };
      const saved = await sendCommand('settings.save', { settings: nextSettings });
      const savedOverrides = readThemeOverrides(themePayloadObject(saved)?.themeColors);
      savedRef.current = true;
      setSettingsState(themePayloadObject(saved) ?? nextSettings);
      setDraftState(savedOverrides);
      persistentRef.current = savedOverrides;
      applyThemeOverrides(savedOverrides);
      // Save leaves the native window open (no onClose)
    } catch (failure) {
      setError(failure.message);
    } finally {
      setSaving(false);
    }
  }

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
      <div className="preference-scroll">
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
      </div>
    </section>
  );
}