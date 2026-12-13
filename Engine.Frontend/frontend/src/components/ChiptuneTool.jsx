import { useCallback, useEffect, useMemo, useState } from 'react';
import { sendCommand, subscribe } from '../bridge.js';
import EffectSlotEditor, { createEffectSlot } from './EffectSlotEditor.jsx';

// React body of the built-in Chiptune tool (Phase 4b-2). It is a pure
// consumer of the backend's public song.* / audio.buses commands — no engine
// references, no scene mutation: saves/exports go through song.save/song.export
// (which emit ProjectFilesChanged) and preview is the editor-only
// song.preview/song.stopPreview pair gated by the project's software-mixing
// backend on the backend side.

const WAVEFORMS = ['Square', 'Pulse', 'Triangle', 'Saw', 'Noise'];
const NOTE_NAMES = ['C', 'C#', 'D', 'D#', 'E', 'F', 'F#', 'G', 'G#', 'A', 'A#', 'B'];
const REST = '.';
const NOTE_OFF = '=';
const MAX_CHANNELS = 16;
const MAX_PATTERN_STEPS = 256;

// Piano-roll window: three octaves starting at the base octave.
const ROLL_ROWS = 36;
const CELL_WIDTH = 26;
const CELL_HEIGHT = 16;
const KEY_WHITE_WIDTH = 34;
const KEY_WHITE_HEIGHT = 88;
const KEY_BLACK_WIDTH = 20;
const KEY_BLACK_HEIGHT = 54;

const SAMPLE_RATES = [8000, 11025, 16000, 22050, 32000, 44100, 48000, 96000, 192000];

// A38-safe ADSR/vibrato/arpeggio defaults mirroring SynthCore's settings.
const DEFAULT_ADSR = { attackSec: 0.01, decaySec: 0.05, sustainLevel: 0.7, releaseSec: 0.1 };
const DEFAULT_VIBRATO = { rateHz: 0, depthSemitones: 0 };
const DEFAULT_ARPEGGIO = { intervals: '', rateHz: 16 };

function failureMessage(failure, fallback) {
  return failure?.message || fallback;
}

// ---- Token helpers (mirror of Engine's SongNoteParser; emission is canonical
// sharps form, the parser also accepts flats and the '-'/'_' separators). ----

function pitchToMidi(token) {
  const match = /^([a-gA-G])([#b]?)([-_])?(\d)$/.exec(String(token ?? '').trim());
  if (!match) return null;
  const letter = match[1].toUpperCase();
  const base = { C: 0, D: 2, E: 4, F: 5, G: 7, A: 9, B: 11 }[letter];
  if (base === undefined) return null;
  let semitone = base;
  if (match[2] === '#') semitone = base + 1;
  else if (match[2] === 'b') semitone = base - 1;
  const octave = Number(match[4]);
  return Math.min(127, Math.max(0, (octave + 1) * 12 + semitone));
}

function parseToken(token) {
  const text = String(token ?? '').trim();
  if (text === '=' || text === '--') return { off: true, midi: null, gate: 1 };
  const colon = text.indexOf(':');
  let gate = 1;
  let pitch = text;
  if (colon >= 0) {
    const parsedGate = Number(text.slice(colon + 1));
    gate = Number.isFinite(parsedGate) ? Math.min(64, Math.max(1, Math.round(parsedGate))) : 1;
    pitch = text.slice(0, colon).trim();
  }
  const midi = pitchToMidi(pitch);
  if (midi === null) return null;
  return { off: false, midi, gate };
}

function midiToToken(midi, gate) {
  const name = NOTE_NAMES[midi % 12];
  const octave = Math.floor(midi / 12) - 1;
  return `${name}${octave}${gate > 1 ? `:${gate}` : ''}`;
}

function patternTokens(song, patternIndex, channelIndex) {
  const pattern = song?.patterns?.[patternIndex];
  const length = Math.max(1, Number(pattern?.lengthSteps) || 16);
  const raw = Array.isArray(pattern?.steps) ? String(pattern?.steps[channelIndex] ?? '') : '';
  const parts = raw.trim().length > 0 ? raw.trim().split(/\s+/) : [];
  const tokens = new Array(length).fill(REST);
  for (let step = 0; step < Math.min(parts.length, tokens.length); step += 1) {
    if (parts[step]) tokens[step] = parts[step];
  }
  return tokens;
}

function baseNameFromPath(path) {
  const text = String(path ?? '');
  const withoutExtension = text.replace(/\.song$/i, '');
  const slash = withoutExtension.lastIndexOf('/');
  return slash >= 0 ? withoutExtension.slice(slash + 1) : withoutExtension;
}

// Number field that keeps raw text while focused and clamps on commit.
function NumberField({ value, min, max, step, onCommit, className, style }) {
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
      className={className || 'chip-number'}
      style={style}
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

// FL-style one-octave-span keyboard strip (white keys in a row, black keys
// overlaid). Clicking a key places the pitch at the cursor step (tracker
// style: the cursor then advances by the gate) and makes it the active pitch
// for grid clicks.
function PianoKeyboard({ baseOctave, activePitch, onKeyClick }) {
  const whites = [];
  const blacks = [];
  const blackAfter = new Set([0, 2, 5, 7, 9]); // C D F G A
  for (let semitone = 0; semitone < ROLL_ROWS; semitone += 1) {
    const midi = baseOctave * 12 + semitone;
    const pitchClass = midi % 12;
    if (blackAfter.has(pitchClass)) {
      blacks.push({ midi, whiteIndex: whites.length - 1 });
    } else {
      whites.push({ midi, label: `${NOTE_NAMES[pitchClass]}${Math.floor(midi / 12) - 1}` });
    }
  }
  return (
    <div
      className="chip-keyboard"
      style={{ width: whites.length * KEY_WHITE_WIDTH, height: KEY_WHITE_HEIGHT }}
      role="group"
      aria-label="Piano keyboard"
    >
      {whites.map((key) => (
        <button
          type="button"
          key={key.midi}
          className={`chip-key chip-key-white${activePitch === key.midi ? ' is-active' : ''}`}
          style={{ left: whites.indexOf(key) * KEY_WHITE_WIDTH }}
          aria-label={`Place ${key.label}`}
          title={key.label}
          onClick={() => onKeyClick(key.midi)}
        />
      ))}
      {blacks.map((key) => (
        <button
          type="button"
          key={key.midi}
          className={`chip-key chip-key-black${activePitch === key.midi ? ' is-active' : ''}`}
          style={{ left: key.whiteIndex * KEY_WHITE_WIDTH + KEY_WHITE_WIDTH - KEY_BLACK_WIDTH / 2 }}
          aria-label={`Place ${NOTE_NAMES[key.midi % 12]}${Math.floor(key.midi / 12) - 1}`}
          onClick={() => onKeyClick(key.midi)}
        />
      ))}
    </div>
  );
}

export default function ChiptuneTool() {
  const [songs, setSongs] = useState([]);
  const [song, setSong] = useState(null);
  const [songPath, setSongPath] = useState(null);
  const [savedSnapshot, setSavedSnapshot] = useState('');
  const [saveName, setSaveName] = useState('');
  const [selectedChannel, setSelectedChannel] = useState(0);
  const [selectedPattern, setSelectedPattern] = useState(0);
  const [buses, setBuses] = useState(['Master']);
  const [playing, setPlaying] = useState(false);
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  // Piano-roll editing state.
  const [activePitch, setActivePitch] = useState(60);
  const [editGate, setEditGate] = useState(1);
  const [cursorStep, setCursorStep] = useState(0);
  const [selectedCell, setSelectedCell] = useState(null); // {pattern, channel, step}
  const [baseOctave, setBaseOctave] = useState(3);

  // Export options + result.
  const [exportChannel, setExportChannel] = useState('all');
  const [exportLoop, setExportLoop] = useState(1);
  const [exportRate, setExportRate] = useState(48000);
  const [exportResult, setExportResult] = useState(null);

  const dirty = useMemo(
    () => song !== null && JSON.stringify(song) !== savedSnapshot,
    [song, savedSnapshot],
  );

  const refreshSongs = useCallback(() => {
    sendCommand('song.list', {})
      .then((result) => {
        setSongs(Array.isArray(result?.songs) ? result.songs : []);
      })
      .catch(() => setSongs([]));
  }, []);

  useEffect(() => {
    refreshSongs();
    sendCommand('audio.buses', {})
      .then((result) => {
        const names = Array.isArray(result?.buses) ? result.buses.map(String) : [];
        setBuses(names.length > 0 ? names : ['Master']);
      })
      .catch(() => setBuses(['Master']));
    return subscribe((envelope) => {
      if (envelope?.name === 'ProjectFilesChanged') refreshSongs();
      if (envelope?.name === 'CommandFailed') {
        setError(failureMessage(envelope?.payload, 'A command failed.'));
      }
    });
  }, [refreshSongs]);

  // Clamped selection indices whenever the song shape changes.
  useEffect(() => {
    if (!song) return;
    if (selectedChannel >= (song.channels?.length ?? 0)) setSelectedChannel(0);
    if (selectedPattern >= (song.patterns?.length ?? 0)) setSelectedPattern(Math.max(0, (song.patterns?.length ?? 1) - 1));
  }, [song, selectedChannel, selectedPattern]);

  const handleFailure = useCallback((fallback) => (failure) => {
    setError(failureMessage(failure, fallback));
  }, []);

  // ---- File operations ----

  const createSong = () => {
    sendCommand('song.create', {})
      .then((dto) => {
        setSong(dto);
        setSongPath(null);
        setSavedSnapshot('');
        setSaveName('');
        setSelectedChannel(0);
        setSelectedPattern(0);
        setSelectedCell(null);
        setCursorStep(0);
        setExportResult(null);
        setPlaying(false);
        setStatus('New song created (not saved yet).');
      })
      .catch(handleFailure('song.create failed.'));
  };

  const openSong = (path) => {
    if (!path) return;
    sendCommand('song.open', { path })
      .then((dto) => {
        setSong(dto);
        setSongPath(path);
        setSavedSnapshot(JSON.stringify(dto));
        setSaveName(baseNameFromPath(path));
        setSelectedChannel(0);
        setSelectedPattern(0);
        setSelectedCell(null);
        setCursorStep(0);
        setExportResult(null);
        setPlaying(false);
        setStatus(`Opened ${path}.`);
      })
      .catch(handleFailure(`Failed to open ${path}.`));
  };

  const saveSong = () => {
    if (!song) return;
    const request = songPath ? { song, path: songPath } : { song, name: saveName.trim() };
    if (!songPath && request.name.length === 0) {
      setError('Enter a song name (or open a song) before saving.');
      return;
    }
    sendCommand('song.save', request)
      .then((result) => {
        setSongPath(result?.path ?? songPath);
        setSavedSnapshot(JSON.stringify(song));
        setSaveName(baseNameFromPath(result?.path ?? songPath));
        refreshSongs();
        setStatus(`Saved ${result?.path ?? ''}`);
      })
      .catch(handleFailure('song.save failed.'));
  };

  // ---- Transport ----

  const preview = () => {
    if (!song) return;
    sendCommand('song.preview', { song })
      .then((result) => {
        setPlaying(Boolean(result?.playing));
        setStatus(`Previewing ${result?.channels ?? 0} channel(s).`);
      })
      .catch(handleFailure('Preview failed (requires AudioSoftwareMixing and a pattern).'));
  };

  const stopPreview = () => {
    sendCommand('song.stopPreview', {})
      .then(() => setPlaying(false))
      .catch(handleFailure('song.stopPreview failed.'));
  };

  // ---- Export ----

  const exportSong = () => {
    if (!song) return;
    const request = {
      song,
      loopCount: exportLoop,
      sampleRate: exportRate,
    };
    if (songPath) request.path = songPath;
    else request.name = saveName.trim();
    if (exportChannel !== 'all') request.channelIndex = Number(exportChannel);
    if (!songPath && request.name.length === 0) {
      setError('Enter a song name (or open a song) before exporting.');
      return;
    }
    sendCommand('song.export', request)
      .then((result) => {
        setExportResult(result);
        setSongPath(result?.songPath ?? songPath);
        setSavedSnapshot(JSON.stringify(song));
        setSaveName(baseNameFromPath(result?.songPath ?? songPath));
        refreshSongs();
        setStatus(`Exported ${result?.wavPath ?? ''}`);
      })
      .catch(handleFailure('song.export failed.'));
  };

  // ---- Song document mutation helpers ----

  const patchSong = useCallback((updater) => {
    setSong((prev) => (prev ? updater(prev) : prev));
  }, []);

  const updateSongField = (field, value) => patchSong((prev) => ({ ...prev, [field]: value }));

  const updateChannel = (index, patch) => patchSong((prev) => ({
    ...prev,
    channels: prev.channels.map((channel, i) => (i === index ? { ...channel, ...patch } : channel)),
  }));

  const updateChannelNested = (index, key, patch) => patchSong((prev) => ({
    ...prev,
    channels: prev.channels.map((channel, i) => (
      i === index ? { ...channel, [key]: { ...channel[key], ...patch } } : channel
    )),
  }));

  const addChannel = () => patchSong((prev) => {
    if (prev.channels.length >= MAX_CHANNELS) return prev;
    return {
      ...prev,
      channels: [...prev.channels, {
        name: `Channel ${prev.channels.length + 1}`,
        waveform: 'Square', duty: 0.5,
        adsr: { ...DEFAULT_ADSR },
        vibrato: { ...DEFAULT_VIBRATO },
        arpeggio: { ...DEFAULT_ARPEGGIO },
        volume: 1, pan: 0, bus: '', effects: [],
      }],
    };
  });

  const removeChannel = (index) => patchSong((prev) => {
    if (prev.channels.length <= 1) return prev;
    const channels = prev.channels.filter((_, i) => i !== index);
    // Per-pattern step strings are indexed by channel; drop the removed row.
    return {
      ...prev,
      channels,
      patterns: prev.patterns.map((pattern) => ({
        ...pattern,
        steps: Array.isArray(pattern.steps)
          ? pattern.steps.filter((_, i) => i !== index)
          : [],
      })),
    };
  });

  const updatePattern = (index, patch) => patchSong((prev) => ({
    ...prev,
    patterns: prev.patterns.map((pattern, i) => (i === index ? { ...pattern, ...patch } : pattern)),
  }));

  const addPattern = () => patchSong((prev) => ({
    ...prev,
    patterns: [...prev.patterns, {
      name: `Pattern ${String(prev.patterns.length + 1).padStart(3, '0')}`,
      lengthSteps: 16,
      steps: new Array(prev.channels.length).fill(''),
    }],
  }));

  const removePattern = (index) => patchSong((prev) => {
    if (prev.patterns.length <= 1) return prev;
    return { ...prev, patterns: prev.patterns.filter((_, i) => i !== index) };
  });

  // Writes one token into the selected pattern/channel's step string.
  const setStepToken = useCallback((patternIndex, channelIndex, step, token) => {
    patchSong((prev) => {
      const pattern = prev.patterns[patternIndex];
      if (!pattern) return prev;
      const tokens = patternTokens(prev, patternIndex, channelIndex);
      tokens[step] = token;
      const steps = new Array(prev.channels.length).fill('');
      for (let i = 0; i < steps.length; i += 1) steps[i] = Array.isArray(pattern.steps) ? String(pattern.steps[i] ?? '') : '';
      steps[channelIndex] = tokens.join(' ');
      return {
        ...prev,
        patterns: prev.patterns.map((p, i) => (i === patternIndex ? { ...p, steps } : p)),
      };
    });
    setSelectedCell({ pattern: patternIndex, channel: channelIndex, step });
  }, [patchSong]);

  const channel = song?.channels?.[selectedChannel] ?? null;
  const pattern = song?.patterns?.[selectedPattern] ?? null;
  const rollTokens = useMemo(
    () => (song && pattern ? patternTokens(song, selectedPattern, selectedChannel) : []),
    [song, pattern, selectedPattern, selectedChannel],
  );
  const rollNotes = useMemo(() => rollTokens.map(parseToken), [rollTokens]);

  // Grid cell click: place the active pitch (with the current gate) on a rest,
  // erase on a note or note-off.
  const cellClick = (step) => {
    if (!pattern) return;
    const existing = rollNotes[step];
    if (existing && !existing.off) {
      setStepToken(selectedPattern, selectedChannel, step, REST);
      setActivePitch(existing.midi);
    } else {
      setStepToken(selectedPattern, selectedChannel, step, midiToToken(activePitch, editGate));
      setCursorStep(Math.min(pattern.lengthSteps - 1, step + editGate));
    }
  };

  // Grid cell right-click: toggle a note-off on that step.
  const cellContextClick = (step) => {
    if (!pattern) return;
    const existing = rollNotes[step];
    setStepToken(selectedPattern, selectedChannel, step, existing?.off ? REST : NOTE_OFF);
  };

  // Keyboard key click: place the pitch at the cursor step, then advance the
  // cursor by the gate (tracker-style entry).
  const keyClick = (midi) => {
    setActivePitch(midi);
    if (!pattern) return;
    const step = Math.min(pattern.lengthSteps - 1, Math.max(0, cursorStep));
    setStepToken(selectedPattern, selectedChannel, step, midiToToken(midi, editGate));
    setCursorStep(Math.min(pattern.lengthSteps - 1, step + editGate));
  };

  // The Gate input edits the selected note's gate when a note cell is
  // selected, otherwise the default gate for newly placed notes.
  const selectedCellNote = selectedCell
    && selectedCell.pattern === selectedPattern
    && selectedCell.channel === selectedChannel
    ? rollNotes[selectedCell.step]
    : null;
  const gateValue = selectedCellNote && !selectedCellNote.off ? selectedCellNote.gate : editGate;
  const gateLabel = selectedCellNote && !selectedCellNote.off
    ? 'Gate (selected note)'
    : 'Gate (new notes)';
  const commitGate = (value) => {
    if (selectedCellNote && !selectedCellNote.off && selectedCell) {
      setStepToken(selectedPattern, selectedChannel, selectedCell.step, midiToToken(selectedCellNote.midi, value));
    } else {
      setEditGate(value);
    }
  };

  const applyNoteOffToSelected = () => {
    if (!selectedCell) {
      setError('Select a step first (click a cell in the piano roll).');
      return;
    }
    setStepToken(selectedPattern, selectedChannel, selectedCell.step, NOTE_OFF);
  };

  const lowMidi = baseOctave * 12;
  const rows = [];
  for (let midi = lowMidi + ROLL_ROWS - 1; midi >= lowMidi; midi -= 1) rows.push(midi);

  if (!song) {
    return (
      <div className="chip-tool">
        <div className="chip-toolbar">
          <button type="button" onClick={createSong}>New Song</button>
          <label className="chip-file-open">
            <span>Open</span>
            <select
              aria-label="Open song"
              value=""
              onChange={(event) => openSong(event.target.value)}
            >
              <option value="">Choose a .song…</option>
              {songs.map((entry) => (
                <option key={entry.path} value={entry.path}>{entry.name}</option>
              ))}
            </select>
          </label>
        </div>
        {error && <div className="chip-message chip-error" role="alert">{error}</div>}
        <p className="chip-empty">Create a new song or open a <code>.song</code> asset from the project's Audio folder.</p>
      </div>
    );
  }

  return (
    <div className="chip-tool">
      <div className="chip-toolbar">
        <button type="button" onClick={createSong}>New Song</button>
        <label className="chip-file-open">
          <span>Open</span>
          <select aria-label="Open song" value="" onChange={(event) => openSong(event.target.value)}>
            <option value="">Choose a .song…</option>
            {songs.map((entry) => (
              <option key={entry.path} value={entry.path}>{entry.name}</option>
            ))}
          </select>
        </label>
        <input
          type="text"
          className="chip-save-name"
          aria-label="Song name"
          placeholder="Song name"
          value={saveName}
          onChange={(event) => setSaveName(event.target.value)}
        />
        <button type="button" onClick={saveSong}>{songPath ? 'Save' : 'Save As'}</button>
        <span className="chip-song-path" title={songPath ?? ''}>
          {songPath ?? 'not saved'}
          {dirty ? ' *' : ''}
        </span>
        <span className="chip-toolbar-gap" />
        <label className="chip-inline-field">
          <span>Tempo</span>
          <NumberField value={Number(song.tempoBpm ?? 120)} min={20} max={400} step={1} onCommit={(value) => updateSongField('tempoBpm', value)} />
        </label>
        <label className="chip-inline-field">
          <span>Steps/Beat</span>
          <NumberField value={Number(song.stepsPerBeat ?? 4)} min={1} max={16} step={1} onCommit={(value) => updateSongField('stepsPerBeat', value)} />
        </label>
        <span className="chip-toolbar-gap" />
        <button type="button" onClick={preview} aria-label="Preview song">{playing ? 'Preview ▶ (playing)' : 'Preview ▶'}</button>
        <button type="button" onClick={stopPreview} disabled={!playing} aria-label="Stop song preview">Stop ■</button>
      </div>

      {error && <div className="chip-message chip-error" role="alert">{error}</div>}
      {status && <div className="chip-message chip-status">{status}</div>}

      <div className="chip-columns">
        <aside className="chip-left">
          <section className="chip-panel">
            <h3>Channels ({song.channels.length}/{MAX_CHANNELS})</h3>
            <ul className="chip-channel-list">
              {song.channels.map((entry, index) => (
                <li key={index} className={index === selectedChannel ? 'is-selected' : ''}>
                  <button
                    type="button"
                    className="chip-channel-name"
                    onClick={() => setSelectedChannel(index)}
                  >
                    <span className="chip-channel-index">{index + 1}</span>
                    {index === selectedChannel ? (
                      <input
                        type="text"
                        aria-label={`Rename channel ${index + 1}`}
                        value={entry.name}
                        onChange={(event) => updateChannel(index, { name: event.target.value })}
                      />
                    ) : (
                      <span className="chip-channel-label">{entry.name}</span>
                    )}
                  </button>
                  {song.channels.length > 1 && (
                    <button
                      type="button"
                      className="chip-channel-remove"
                      aria-label={`Remove channel ${index + 1}`}
                      onClick={() => removeChannel(index)}
                    >
                      ✕
                    </button>
                  )}
                </li>
              ))}
            </ul>
            <button type="button" disabled={song.channels.length >= MAX_CHANNELS} onClick={addChannel}>
              Add Channel
            </button>
          </section>

          {channel && (
            <section className="chip-panel">
              <h3>Channel {selectedChannel + 1} Voice</h3>
              <div className="chip-waveform" role="group" aria-label="Waveform">
                {WAVEFORMS.map((name) => (
                  <button
                    type="button"
                    key={name}
                    className={channel.waveform === name ? 'is-active' : ''}
                    aria-pressed={channel.waveform === name}
                    onClick={() => updateChannel(selectedChannel, { waveform: name })}
                  >
                    {name}
                  </button>
                ))}
              </div>
              <label className="chip-row">
                <span>Duty</span>
                <input
                  type="range"
                  min={0.01}
                  max={0.99}
                  step={0.01}
                  value={Number(channel.duty ?? 0.5)}
                  disabled={channel.waveform !== 'Pulse'}
                  aria-label="Pulse duty"
                  onChange={(event) => updateChannel(selectedChannel, { duty: Number(event.target.value) })}
                />
                <span className="chip-row-value">{Number(channel.duty ?? 0.5).toFixed(2)}</span>
              </label>
              <fieldset className="chip-group">
                <legend>ADSR</legend>
                <label className="chip-row"><span>Attack (s)</span>
                  <NumberField value={Number(channel.adsr?.attackSec ?? 0)} min={0} max={10} step={0.01} onCommit={(value) => updateChannelNested(selectedChannel, 'adsr', { attackSec: value })} />
                </label>
                <label className="chip-row"><span>Decay (s)</span>
                  <NumberField value={Number(channel.adsr?.decaySec ?? 0)} min={0} max={10} step={0.01} onCommit={(value) => updateChannelNested(selectedChannel, 'adsr', { decaySec: value })} />
                </label>
                <label className="chip-row"><span>Sustain</span>
                  <NumberField value={Number(channel.adsr?.sustainLevel ?? 0)} min={0} max={1} step={0.01} onCommit={(value) => updateChannelNested(selectedChannel, 'adsr', { sustainLevel: value })} />
                </label>
                <label className="chip-row"><span>Release (s)</span>
                  <NumberField value={Number(channel.adsr?.releaseSec ?? 0)} min={0} max={10} step={0.01} onCommit={(value) => updateChannelNested(selectedChannel, 'adsr', { releaseSec: value })} />
                </label>
              </fieldset>
              <fieldset className="chip-group">
                <legend>Vibrato</legend>
                <label className="chip-row"><span>Rate (Hz)</span>
                  <NumberField value={Number(channel.vibrato?.rateHz ?? 0)} min={0} max={20} step={0.1} onCommit={(value) => updateChannelNested(selectedChannel, 'vibrato', { rateHz: value })} />
                </label>
                <label className="chip-row"><span>Depth (semi)</span>
                  <NumberField value={Number(channel.vibrato?.depthSemitones ?? 0)} min={0} max={2} step={0.05} onCommit={(value) => updateChannelNested(selectedChannel, 'vibrato', { depthSemitones: value })} />
                </label>
              </fieldset>
              <fieldset className="chip-group">
                <legend>Arpeggio</legend>
                <label className="chip-row"><span>Intervals</span>
                  <input
                    type="text"
                    className="chip-text"
                    aria-label="Arpeggio intervals"
                    placeholder="0,4,7"
                    value={String(channel.arpeggio?.intervals ?? '')}
                    onChange={(event) => updateChannelNested(selectedChannel, 'arpeggio', { intervals: event.target.value })}
                  />
                </label>
                <label className="chip-row"><span>Rate (Hz)</span>
                  <NumberField value={Number(channel.arpeggio?.rateHz ?? 16)} min={0.1} max={100} step={0.5} onCommit={(value) => updateChannelNested(selectedChannel, 'arpeggio', { rateHz: value })} />
                </label>
              </fieldset>
              <fieldset className="chip-group">
                <legend>Mix Position</legend>
                <label className="chip-row"><span>Volume</span>
                  <NumberField value={Number(channel.volume ?? 1)} min={0} max={2} step={0.05} onCommit={(value) => updateChannel(selectedChannel, { volume: value })} />
                </label>
                <label className="chip-row"><span>Pan</span>
                  <input
                    type="range"
                    min={-1}
                    max={1}
                    step={0.05}
                    value={Number(channel.pan ?? 0)}
                    aria-label="Pan"
                    onChange={(event) => updateChannel(selectedChannel, { pan: Number(event.target.value) })}
                  />
                  <span className="chip-row-value">{Number(channel.pan ?? 0).toFixed(2)}</span>
                </label>
                <label className="chip-row"><span>Bus</span>
                  <select
                    aria-label="Bus"
                    value={String(channel.bus ?? '')}
                    onChange={(event) => updateChannel(selectedChannel, { bus: event.target.value })}
                  >
                    <option value="">(Master default)</option>
                    {buses.map((name) => (
                      <option key={name} value={name}>{name}</option>
                    ))}
                  </select>
                </label>
              </fieldset>

              <fieldset className="chip-group">
                <legend>Effect Slots</legend>
                {(Array.isArray(channel.effects) ? channel.effects : []).map((slot, slotIndex) => (
                  <EffectSlotEditor
                    key={slotIndex}
                    slot={slot}
                    index={slotIndex}
                    onTypeChange={(index, type) => {
                      const effects = [...channel.effects];
                      effects[index] = { ...createEffectSlot(type) };
                      updateChannel(selectedChannel, { effects });
                    }}
                    onChange={(index, field, value) => {
                      const effects = [...channel.effects];
                      effects[index] = { ...effects[index], [field]: value };
                      updateChannel(selectedChannel, { effects });
                    }}
                    onRemove={(index) => updateChannel(selectedChannel, {
                      effects: channel.effects.filter((_, i) => i !== index),
                    })}
                  />
                ))}
                <button
                  type="button"
                  className="chip-add-effect"
                  onClick={() => updateChannel(selectedChannel, {
                    effects: [...(channel.effects ?? []), createEffectSlot('Delay')],
                  })}
                >
                  Add Effect
                </button>
              </fieldset>
            </section>
          )}
        </aside>

        <section className="chip-right">
          <div className="chip-pattern-bar">
            <label className="chip-inline-field">
              <span>Pattern</span>
              <select
                aria-label="Selected pattern"
                value={selectedPattern}
                onChange={(event) => {
                  setSelectedPattern(Number(event.target.value));
                  setSelectedCell(null);
                  setCursorStep(0);
                }}
              >
                {song.patterns.map((entry, index) => (
                  <option key={index} value={index}>{index + 1}. {entry.name}</option>
                ))}
              </select>
            </label>
            <button type="button" onClick={addPattern}>Add</button>
            <button
              type="button"
              disabled={song.patterns.length <= 1}
              onClick={() => removePattern(selectedPattern)}
            >
              Remove
            </button>
            <input
              type="text"
              className="chip-text"
              aria-label="Pattern name"
              value={String(pattern?.name ?? '')}
              onChange={(event) => updatePattern(selectedPattern, { name: event.target.value })}
            />
            <label className="chip-inline-field">
              <span>Length</span>
              <NumberField
                value={Number(pattern?.lengthSteps ?? 16)}
                min={1}
                max={MAX_PATTERN_STEPS}
                step={1}
                onCommit={(value) => updatePattern(selectedPattern, { lengthSteps: value })}
              />
            </label>
            <span className="chip-pattern-hint">Patterns play in list order.</span>
          </div>

          <div className="chip-roll-toolbar">
            <label className="chip-inline-field">
              <span>{gateLabel}</span>
              <NumberField value={gateValue} min={1} max={64} step={1} onCommit={commitGate} />
            </label>
            <button type="button" onClick={applyNoteOffToSelected}>Note Off ( = )</button>
            <label className="chip-inline-field">
              <span>Octave base</span>
              <select
                aria-label="Piano roll octave base"
                value={baseOctave}
                onChange={(event) => setBaseOctave(Number(event.target.value))}
              >
                {[0, 1, 2, 3, 4, 5, 6, 7].map((octave) => (
                  <option key={octave} value={octave}>C{octave}–B{octave + 2}</option>
                ))}
              </select>
            </label>
            <span className="chip-pattern-hint">Click: place/erase · Right-click: note-off · Keys: entry at cursor</span>
          </div>

          <div className="chip-roll-scroll">
            <div className="chip-roll" style={{ width: 40 + (pattern?.lengthSteps ?? 0) * CELL_WIDTH }}>
              <div className="chip-roll-row chip-roll-head">
                <span className="chip-roll-label" />
                {Array.from({ length: pattern?.lengthSteps ?? 0 }, (_, step) => (
                  <button
                    type="button"
                    key={step}
                    className={`chip-roll-stepnum${cursorStep === step ? ' is-active' : ''}`}
                    aria-label={`Set entry cursor to step ${step + 1}`}
                    title={`Cursor: step ${step + 1}`}
                    onClick={() => setCursorStep(step)}
                  >
                    {step % 4 === 0 ? step + 1 : '·'}
                  </button>
                ))}
              </div>
              {rows.map((midi) => {
                const pitchClass = midi % 12;
                const isBlack = [1, 3, 6, 8, 10].includes(pitchClass);
                return (
                  <div key={midi} className="chip-roll-row">
                    <span className={`chip-roll-label${isBlack ? ' is-black' : ''}`}>
                      {NOTE_NAMES[pitchClass]}
                      {Math.floor(midi / 12) - 1}
                    </span>
                    {rollNotes.slice(0, pattern?.lengthSteps ?? 0).map((note, step) => {
                      const isSelected = selectedCell
                        && selectedCell.pattern === selectedPattern
                        && selectedCell.channel === selectedChannel
                        && selectedCell.step === step;
                      return (
                        <button
                          type="button"
                          key={step}
                          className={[
                            'chip-roll-cell',
                            isBlack ? 'is-black' : '',
                            note && !note.off ? 'is-note' : '',
                            note?.off ? 'is-off' : '',
                            isSelected ? 'is-selected' : '',
                            cursorStep === step ? 'is-cursor' : '',
                          ].join(' ')}
                          aria-label={`Step ${step + 1} ${
                            note?.off ? 'note-off' : note ? `note ${NOTE_NAMES[note.midi % 12]}${Math.floor(note.midi / 12) - 1} gate ${note.gate}` : 'rest'}`}
                          onClick={() => cellClick(step)}
                          onContextMenu={(event) => {
                            event.preventDefault();
                            cellContextClick(step);
                          }}
                        >
                          {note && !note.off && note.gate > 1 ? `×${note.gate}` : ''}
                        </button>
                      );
                    })}
                  </div>
                );
              })}
            </div>
          </div>

          <div className="chip-keyboard-scroll">
            <PianoKeyboard
              baseOctave={baseOctave}
              activePitch={activePitch}
              onKeyClick={keyClick}
            />
          </div>

          <fieldset className="chip-group chip-export">
            <legend>Export (WAV)</legend>
            <label className="chip-row"><span>Channels</span>
              <select
                aria-label="Export channels"
                value={exportChannel}
                onChange={(event) => setExportChannel(event.target.value)}
              >
                <option value="all">Full mixdown</option>
                {song.channels.map((entry, index) => (
                  <option key={index} value={index}>{`${index + 1}. ${entry.name}`}</option>
                ))}
              </select>
            </label>
            <label className="chip-row"><span>Loop count</span>
              <NumberField value={exportLoop} min={1} max={100} step={1} onCommit={setExportLoop} />
            </label>
            <label className="chip-row"><span>Sample rate</span>
              <select
                aria-label="Export sample rate"
                value={exportRate}
                onChange={(event) => setExportRate(Number(event.target.value))}
              >
                {SAMPLE_RATES.map((rate) => (
                  <option key={rate} value={rate}>{rate}</option>
                ))}
              </select>
            </label>
            <button type="button" onClick={exportSong}>Export</button>
            {exportResult && (
              <div className="chip-export-result">
                <div>Song: {exportResult.songPath}</div>
                <div>WAV: {exportResult.wavPath}</div>
                <div>
                  {exportResult.sampleRate} Hz · loop ×{exportResult.loopCount}
                  {exportResult.channelIndex !== null && exportResult.channelIndex !== undefined
                    ? ` · channel ${exportResult.channelIndex + 1}`
                    : ' · full mixdown'}
                </div>
              </div>
            )}
          </fieldset>
        </section>
      </div>
    </div>
  );
}
