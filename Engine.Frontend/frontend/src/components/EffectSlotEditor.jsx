import { useEffect, useState } from 'react';

// Shared effect-slot editor for the Chiptune tool (song channels) and the
// Mixer tool (buses). Both round-trip the same flat EffectSlotDto; the
// parameter rows shown per type mirror Engine's AudioEffectSlot.ExportFlat —
// every built-in type reads only the parameters listed here, so the editor
// never surfaces dead fields. Values are re-clamped by the engine model on
// save, so malformed input cannot corrupt YAML.
export const EFFECT_TYPES = ['Reverb', 'Delay', 'LowPass', 'HighPass', 'BandPass', 'Chorus', 'Distortion', 'Compressor'];

// Field label/min/max/step per parameter key (engine clamp ranges).
const FIELD_META = {
  mix: { label: 'Mix', min: 0, max: 1, step: 0.01 },
  timeMs: { label: 'Time (ms)', min: 1, max: 2000, step: 1 },
  feedback: { label: 'Feedback', min: 0, max: 0.95, step: 0.01 },
  rateHz: { label: 'Rate (Hz)', min: 0.05, max: 10, step: 0.05 },
  depthMs: { label: 'Depth (ms)', min: 0, max: 10, step: 0.1 },
  cutoffHz: { label: 'Cutoff (Hz)', min: 20, max: 20000, step: 10 },
  q: { label: 'Q', min: 0.1, max: 20, step: 0.1 },
  drive: { label: 'Drive', min: 1, max: 20, step: 0.1 },
  roomSize: { label: 'Room Size', min: 0, max: 1, step: 0.01 },
  damp: { label: 'Damp', min: 0, max: 1, step: 0.01 },
  thresholdDb: { label: 'Threshold (dB)', min: -60, max: 0, step: 0.5 },
  ratio: { label: 'Ratio', min: 1, max: 20, step: 0.5 },
  attackMs: { label: 'Attack (ms)', min: 0.1, max: 500, step: 0.1 },
  releaseMs: { label: 'Release (ms)', min: 1, max: 2000, step: 1 },
  makeupDb: { label: 'Makeup (dB)', min: -24, max: 24, step: 0.5 },
};

// Parameters each slot type reads (mirrors AudioEffectSlot.ExportFlat).
const TYPE_FIELDS = {
  Reverb: ['roomSize', 'damp', 'mix'],
  Delay: ['timeMs', 'feedback', 'mix'],
  LowPass: ['cutoffHz', 'q'],
  HighPass: ['cutoffHz', 'q'],
  BandPass: ['cutoffHz', 'q'],
  Chorus: ['rateHz', 'depthMs', 'mix'],
  Distortion: ['drive', 'mix'],
  Compressor: ['thresholdDb', 'ratio', 'attackMs', 'releaseMs', 'makeupDb', 'mix'],
};

// Defaults for a freshly added slot of the given type (AudioEffectSlot
// defaults, clamped).
const TYPE_DEFAULTS = {
  Reverb: { roomSize: 0.5, damp: 0.5, mix: 1 },
  Delay: { timeMs: 250, feedback: 0.35, mix: 1 },
  LowPass: { cutoffHz: 8000, q: 0.707 },
  HighPass: { cutoffHz: 8000, q: 0.707 },
  BandPass: { cutoffHz: 8000, q: 0.707 },
  Chorus: { rateHz: 1, depthMs: 3, mix: 1 },
  Distortion: { drive: 2, mix: 1 },
  Compressor: { thresholdDb: -20, ratio: 4, attackMs: 5, releaseMs: 150, makeupDb: 0, mix: 1 },
};

// A new flat slot (Shape mirrors EffectSlotDto; irrelevant fields keep the
// AudioEffectSlot defaults so round-trips stay stable when the type changes).
export function createEffectSlot(type) {
  return {
    type,
    mix: 1, timeMs: 250, feedback: 0.35, rateHz: 1, depthMs: 3,
    cutoffHz: 8000, q: 0.707, drive: 2, roomSize: 0.5, damp: 0.5,
    thresholdDb: -20, ratio: 4, attackMs: 5, releaseMs: 150, makeupDb: 0,
    ...TYPE_DEFAULTS[type],
  };
}

// Number field that holds raw text while focused (never snaps intermediate
// input back) and clamps to [min, max] on commit.
function SlotField({ value, min, max, step, onChange }) {
  const [text, setText] = useState(String(value));
  const [editing, setEditing] = useState(false);
  useEffect(() => {
    if (!editing) setText(String(value));
  }, [value, editing]);
  const commit = (raw) => {
    const parsed = Number(raw);
    if (String(raw).trim() === '' || !Number.isFinite(parsed)) return;
    onChange(Math.min(max, Math.max(min, parsed)));
  };
  return (
    <input
      type="number"
      className="effect-slot-field-input"
      min={min}
      max={max}
      step={step}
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

// One effect slot: type picker, remove button, and only the parameter rows the
// type reads. `onChange` receives the full next slot; `onRemove` removes it.
export default function EffectSlotEditor({ slot, index, onTypeChange, onChange, onRemove }) {
  const fields = TYPE_FIELDS[slot?.type] || TYPE_FIELDS.Reverb;
  return (
    <div className="effect-slot">
      <div className="effect-slot-head">
        <span className="effect-slot-index">#{index + 1}</span>
        <select
          className="effect-slot-type"
          aria-label={`Effect ${index + 1} type`}
          value={slot?.type || 'Reverb'}
          onChange={(event) => onTypeChange(index, event.target.value)}
        >
          {EFFECT_TYPES.map((name) => (
            <option key={name} value={name}>{name}</option>
          ))}
        </select>
        <button
          type="button"
          className="effect-slot-remove"
          aria-label={`Remove effect ${index + 1}`}
          onClick={() => onRemove(index)}
        >
          ✕
        </button>
      </div>
      <div className="effect-slot-fields">
        {fields.map((field) => {
          const meta = FIELD_META[field];
          return (
            <label key={field} className="effect-slot-field">
              <span>{meta.label}</span>
              <SlotField
                value={Number(slot?.[field] ?? 0)}
                min={meta.min}
                max={meta.max}
                step={meta.step}
                onChange={(next) => onChange(index, field, next)}
              />
            </label>
          );
        })}
      </div>
    </div>
  );
}
