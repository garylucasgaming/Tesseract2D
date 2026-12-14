import { useCallback, useEffect, useMemo, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import EffectSlotEditor, { createEffectSlot } from './EffectSlotEditor.jsx';

// React body of the built-in Mixer tool (the panel deferred from Phase 3b).
// Pure consumer of the public mixer.load / mixer.save commands — the backend
// normalizes everything (clamps, dedupes names, guarantees Master first) both
// on load and on save, so the UI can round-trip the DTO directly. Buses render
// in Master-first order exactly as mixer.load returns them.

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

// Number field that keeps raw text while focused and clamps on commit.
function NumberField({ value, min, max, step, onCommit, className }) {
  const [text, setText] = useState(String(value));
  const [editing, setEditing] = useState(false);
  useEffect(() => {
    if (!editing) setText(String(value));
  }, [value, editing]);
  const commit = (raw) => {
    const parsed = Number(raw);
    if (String(raw).trim() === '' || !Number.isFinite(parsed)) return;
    onCommit(Math.min(max, Math.max(min, parsed)));
  };
  return (
    <input
      type="number"
      className={className || 'mixer-number'}
      min={min}
      max={max}
      step={step ?? 'any'}
      value={editing ? text : String(value)}
      onChange={(event) => {
        setText(event.target.value);
        commit(event.target.value);
      }}
      onBlur={() => {
        setEditing(false);
        commit(text);
      }}
      onKeyDown={(event) => {
        if (event.key === 'Enter') event.currentTarget.blur();
      }}
    />
  );
}

// One bus card: name, gain, mute/solo, effect slots (shared EffectSlotEditor),
// aux sends, and sidechain ducking fields.
function BusCard({ bus, index, busNames, onChange, onRemove, canRemove }) {
  const patch = (fields) => onChange(index, fields);
  const patchEffects = (effects) => patch({ effects });

  return (
    <section className="mixer-bus">
      <div className="mixer-bus-head">
        <span className="mixer-bus-index">{index + 1}</span>
        <input
          type="text"
          className="mixer-bus-name"
          aria-label={`Bus ${index + 1} name`}
          value={String(bus?.name ?? '')}
          onChange={(event) => patch({ name: event.target.value })}
        />
        <label className="mixer-bus-toggle">
          <input
            type="checkbox"
            aria-label={`Mute ${bus?.name || `bus ${index + 1}`}`}
            checked={Boolean(bus?.mute)}
            onChange={(event) => patch({ mute: event.target.checked })}
          />
          <span>Mute</span>
        </label>
        <label className="mixer-bus-toggle">
          <input
            type="checkbox"
            aria-label={`Solo ${bus?.name || `bus ${index + 1}`}`}
            checked={Boolean(bus?.solo)}
            onChange={(event) => patch({ solo: event.target.checked })}
          />
          <span>Solo</span>
        </label>
        {canRemove && (
          <button
            type="button"
            className="mixer-bus-remove"
            aria-label={`Remove bus ${bus?.name || index + 1}`}
            onClick={() => onRemove(index)}
          >
            ✕
          </button>
        )}
      </div>

      <label className="mixer-row">
        <span>Gain</span>
        <input
          type="range"
          min={0}
          max={4}
          step={0.05}
          value={Number(bus?.gain ?? 1)}
          aria-label={`Gain of ${bus?.name || `bus ${index + 1}`}`}
          onChange={(event) => patch({ gain: Number(event.target.value) })}
        />
        <NumberField
          value={Number(bus?.gain ?? 1)}
          min={0}
          max={4}
          step={0.05}
          onCommit={(value) => patch({ gain: value })}
        />
      </label>

      <fieldset className="chip-group">
        <legend>Effect Slots</legend>
        {(Array.isArray(bus?.effects) ? bus.effects : []).map((slot, slotIndex) => (
          <EffectSlotEditor
            key={slotIndex}
            slot={slot}
            index={slotIndex}
            onTypeChange={(slotIdx, type) => {
              const effects = [...bus.effects];
              effects[slotIdx] = { ...createEffectSlot(type) };
              patchEffects(effects);
            }}
            onChange={(slotIdx, field, value) => {
              const effects = [...bus.effects];
              effects[slotIdx] = { ...effects[slotIdx], [field]: value };
              patchEffects(effects);
            }}
            onRemove={(slotIdx) => patchEffects(bus.effects.filter((_, i) => i !== slotIdx))}
          />
        ))}
        <button
          type="button"
          className="chip-add-effect"
          onClick={() => patchEffects([...(bus?.effects ?? []), createEffectSlot('Delay')])}
        >
          Add Effect
        </button>
      </fieldset>

      <fieldset className="chip-group">
        <legend>Sends</legend>
        {(Array.isArray(bus?.sends) ? bus.sends : []).map((send, sendIndex) => (
          <div key={sendIndex} className="mixer-send">
            <label className="mixer-row">
              <span>Target</span>
              <select
                aria-label={`Send ${sendIndex + 1} target`}
                value={String(send?.target ?? '')}
                onChange={(event) => {
                  const sends = [...bus.sends];
                  sends[sendIndex] = { ...send, target: event.target.value };
                  patch({ sends });
                }}
              >
                {busNames.map((name) => (
                  <option key={name} value={name}>{name}</option>
                ))}
              </select>
            </label>
            <label className="mixer-row">
              <span>Level</span>
              <NumberField
                value={Number(send?.level ?? 1)}
                min={0}
                max={1}
                step={0.01}
                onCommit={(value) => {
                  const sends = [...bus.sends];
                  sends[sendIndex] = { ...send, level: value };
                  patch({ sends });
                }}
              />
            </label>
            <button
              type="button"
              className="mixer-send-remove"
              aria-label={`Remove send ${sendIndex + 1}`}
              onClick={() => patch({ sends: bus.sends.filter((_, i) => i !== sendIndex) })}
            >
              ✕
            </button>
          </div>
        ))}
        <button
          type="button"
          className="chip-add-effect"
          onClick={() => patch({ sends: [...(bus?.sends ?? []), { target: busNames.includes('Master') ? 'Master' : (busNames[0] ?? ''), level: 0.5 }] })}
        >
          Add Send
        </button>
      </fieldset>

      <fieldset className="chip-group">
        <legend>Sidechain</legend>
        <label className="mixer-row">
          <span>Source</span>
          <select
            aria-label={`Sidechain source of ${bus?.name || `bus ${index + 1}`}`}
            value={String(bus?.sidechain?.source ?? '')}
            onChange={(event) => patch({
              sidechain: { ...(bus?.sidechain ?? {}), source: event.target.value },
            })}
          >
            <option value="">(none)</option>
            {busNames.map((name) => (
              <option key={name} value={name}>{name}</option>
            ))}
          </select>
        </label>
        <label className="mixer-row"><span>Threshold (dB)</span>
          <NumberField
            value={Number(bus?.sidechain?.thresholdDb ?? -20)}
            min={-60}
            max={0}
            step={0.5}
            onCommit={(value) => patch({ sidechain: { ...(bus?.sidechain ?? {}), thresholdDb: value } })}
          />
        </label>
        <label className="mixer-row"><span>Ratio</span>
          <NumberField
            value={Number(bus?.sidechain?.ratio ?? 4)}
            min={1}
            max={20}
            step={0.5}
            onCommit={(value) => patch({ sidechain: { ...(bus?.sidechain ?? {}), ratio: value } })}
          />
        </label>
        <label className="mixer-row"><span>Attack (ms)</span>
          <NumberField
            value={Number(bus?.sidechain?.attackMs ?? 5)}
            min={0.1}
            max={500}
            step={0.1}
            onCommit={(value) => patch({ sidechain: { ...(bus?.sidechain ?? {}), attackMs: value } })}
          />
        </label>
        <label className="mixer-row"><span>Release (ms)</span>
          <NumberField
            value={Number(bus?.sidechain?.releaseMs ?? 150)}
            min={1}
            max={2000}
            step={1}
            onCommit={(value) => patch({ sidechain: { ...(bus?.sidechain ?? {}), releaseMs: value } })}
          />
        </label>
      </fieldset>
    </section>
  );
}

export default function MixerTool() {
  const [mixer, setMixer] = useState(null); // {path|null, buses}
  const [savedSnapshot, setSavedSnapshot] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  const dirty = useMemo(
    () => mixer !== null && JSON.stringify(mixer) !== savedSnapshot,
    [mixer, savedSnapshot],
  );

  const load = useCallback(() => {
    sendCommand('mixer.load', {})
      .then((dto) => {
        setMixer(dto);
        setSavedSnapshot(JSON.stringify(dto));
        setStatus(dto?.path ? `Loaded ${dto.path}.` : 'No mixer asset yet — editing the implicit Master-only mixer.');
      })
      .catch((failure) => setError(failureMessage(failure, 'mixer.load failed.')));
  }, []);

  useEffect(() => {
    load();
    return subscribe((envelope) => {
      if (envelope?.name === 'CommandFailed') {
        setError(failureMessage(envelope?.payload, 'A command failed.'));
      }
    });
  }, [load]);

  const save = () => {
    if (!mixer) return;
    sendCommand('mixer.save', { mixer })
      .then((result) => {
        setMixer({ path: result?.path ?? mixer.path, buses: result?.buses ?? mixer.buses });
        setSavedSnapshot(JSON.stringify({ path: result?.path ?? mixer.path, buses: result?.buses ?? mixer.buses }));
        setStatus(`Saved ${result?.path ?? ''}`);
      })
      .catch((failure) => setError(failureMessage(failure, 'mixer.save failed.')));
  };

  const busNames = useMemo(
    () => (Array.isArray(mixer?.buses) ? mixer.buses.map((bus) => String(bus?.name ?? '')) : []),
    [mixer],
  );

  const patchBus = (index, fields) => setMixer((prev) => ({
    ...prev,
    buses: prev.buses.map((bus, i) => (i === index ? { ...bus, ...fields } : bus)),
  }));

  const removeBus = (index) => setMixer((prev) => ({
    ...prev,
    buses: prev.buses.filter((_, i) => i !== index),
  }));

  const addBus = () => setMixer((prev) => ({
    ...prev,
    buses: [...prev.buses, {
      name: `Bus ${prev.buses.length}`,
      gain: 1, mute: false, solo: false,
      effects: [], sends: [],
      sidechain: { source: '', thresholdDb: -20, ratio: 4, attackMs: 5, releaseMs: 150 },
    }],
  }));

  if (!mixer) {
    return (
      <div className="mixer-tool">
        {error && <p className="preferences-error" role="alert">{error}</p>}
        <p className="mixer-empty">Open a project to load its mixer.</p>
      </div>
    );
  }

  return (
    <div className="mixer-tool">
      <div className="mixer-toolbar">
        <span className="mixer-path" title={mixer.path ?? ''}>
          {mixer.path ?? 'not saved (implicit Master-only mixer)'}
          {dirty ? ' *' : ''}
        </span>
        <button type="button" className="mixer-button" onClick={load}>Reload</button>
        <button type="button" className="mixer-button mixer-save" onClick={save}>
          Save{mixer.path ? '' : ' As'}
        </button>
        <button type="button" className="mixer-button" onClick={addBus}>Add Bus</button>
      </div>

      {error && <p className="preferences-error" role="alert">{error}</p>}
      {status && <div className="mixer-status" role="status">{status}</div>}

      <div className="mixer-buses">
        {mixer.buses.map((bus, index) => (
          <BusCard
            key={index}
            bus={bus}
            index={index}
            busNames={busNames}
            onChange={patchBus}
            onRemove={removeBus}
            canRemove={String(bus?.name ?? '').toLowerCase() !== 'master'}
          />
        ))}
      </div>
    </div>
  );
}
