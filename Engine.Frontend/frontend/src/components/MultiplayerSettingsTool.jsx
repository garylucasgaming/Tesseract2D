import { useEffect, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

const AUTHORITIES = ['Server', 'PlayerOwner'];

// Session settings live in the project manifest's Multiplayer block
// (multiplayer.settings.get/set). Numeric fields left blank keep the saved
// value on save, mirroring how Project Settings treats optional numbers.
function NumberRow({ label, value, onChange }) {
  return (
    <div className="preference-row">
      <label className="preference-row-header" htmlFor={`multiplayer-settings-${label}`}>
        <span className="preference-name">{label}</span>
      </label>
      <input
        id={`multiplayer-settings-${label}`}
        type="number"
        value={value ?? ''}
        onChange={(event) => onChange(event.target.value)}
      />
    </div>
  );
}

function TextRow({ label, value, onChange }) {
  return (
    <div className="preference-row">
      <label className="preference-row-header" htmlFor={`multiplayer-settings-${label}`}>
        <span className="preference-name">{label}</span>
      </label>
      <input
        id={`multiplayer-settings-${label}`}
        type="text"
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

export default function MultiplayerSettingsTool() {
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

  useEffect(() => {
    let active = true;
    sendCommand('multiplayer.settings.get')
      .then((payload) => {
        if (active) {
          setDraftState({
            tickRate: payload?.tickRate ?? 30,
            maxPlayers: payload?.maxPlayers ?? 8,
            port: payload?.port ?? 27015,
            natPunch: Boolean(payload?.natPunch),
            punchServerAddress: payload?.punchServerAddress || '',
            defaultAuthority: payload?.defaultAuthority || 'Server',
            joinScene: payload?.joinScene || '',
          });
        }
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
      const current = draftRef.current;
      const payload = {
        natPunch: current.natPunch,
        punchServerAddress: current.punchServerAddress,
        defaultAuthority: current.defaultAuthority,
        joinScene: current.joinScene,
      };
      const tickRate = Number(current.tickRate);
      const maxPlayers = Number(current.maxPlayers);
      const port = Number(current.port);
      if (Number.isFinite(tickRate)) payload.tickRate = tickRate;
      if (Number.isFinite(maxPlayers)) payload.maxPlayers = maxPlayers;
      if (Number.isFinite(port)) payload.port = port;
      const saved = await sendCommand('multiplayer.settings.set', payload);
      setDraftState({
        tickRate: saved?.tickRate ?? 30,
        maxPlayers: saved?.maxPlayers ?? 8,
        port: saved?.port ?? 27015,
        natPunch: Boolean(saved?.natPunch),
        punchServerAddress: saved?.punchServerAddress || '',
        defaultAuthority: saved?.defaultAuthority || 'Server',
        joinScene: saved?.joinScene || '',
      });
    } catch (failure) {
      setError(failure.message);
    } finally {
      setSaving(false);
    }
  }

  if (!draft) {
    return (
      <section className="multiplayer-settings-tool" aria-label="Multiplayer settings tool">
        {error
          ? <p className="preferences-error">{error}</p>
          : <p className="muted" role="status">Loading multiplayer settings…</p>}
      </section>
    );
  }

  return (
    <section className="multiplayer-settings-tool" aria-label="Multiplayer settings tool">
      <span className="micro-label cyan">MULTIPLAYER SETTINGS</span>
      {error && <p className="preferences-error">{error}</p>}
      <div className="preference-toolbar">
        <button
          type="button"
          className="preference-save"
          disabled={saving}
          onClick={save}
        >
          {saving ? 'Saving…' : 'Save multiplayer settings'}
        </button>
      </div>
      <div className="preference-scroll">
        <fieldset className="preference-group" key="session">
          <legend>Session</legend>
          <NumberRow label="Tick rate (Hz)" value={draft.tickRate} onChange={(value) => updateField('tickRate', value)} />
          <NumberRow label="Max players" value={draft.maxPlayers} onChange={(value) => updateField('maxPlayers', value)} />
          <NumberRow label="Port" value={draft.port} onChange={(value) => updateField('port', value)} />
          <ToggleRow
            label="NAT punch-through"
            checked={draft.natPunch}
            onChange={(checked) => updateField('natPunch', checked)}
          />
          <TextRow
            label="Punch server address"
            value={draft.punchServerAddress}
            onChange={(value) => updateField('punchServerAddress', value)}
          />
          <TextRow label="Join scene" value={draft.joinScene} onChange={(value) => updateField('joinScene', value)} />
          <p className="preference-name">
            Tick rate 1–240 Hz, max players 1–64, port 1–65535. With NAT
            punch-through on, the punch server address (host or host:port) is
            the introducer the host registers with and joiners punch through.
            Join scene is the scene players load into (blank uses the
            project&apos;s startup scene). MultiplayerLauncher in game code
            consumes these at runtime: Host() uses port/tick rate/max players/
            punch, Join() with an empty address uses the punch server.
          </p>
        </fieldset>
        <fieldset className="preference-group" key="authority">
          <legend>Authority</legend>
          <div className="preference-row">
            <label className="preference-row-header" htmlFor="multiplayer-settings-default-authority">
              <span className="preference-name">Default authority</span>
            </label>
            <select
              id="multiplayer-settings-default-authority"
              aria-label="Default authority for replicated entities"
              value={draft.defaultAuthority}
              onChange={(event) => updateField('defaultAuthority', event.target.value)}
            >
              {AUTHORITIES.map((authority) => (
                <option key={authority} value={authority}>{authority}</option>
              ))}
            </select>
          </div>
          <p className="preference-name">
            Who owns replicated entities by default: the server, or the player
            that spawned them.
          </p>
        </fieldset>
      </div>
    </section>
  );
}
