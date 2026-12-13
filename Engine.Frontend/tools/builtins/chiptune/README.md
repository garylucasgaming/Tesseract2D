# Chiptune tool

Built-in React bundle for composing tracker-style chiptune songs (`.song` assets)
and exporting them as WAV. It is a normal tool bundle, not a privileged panel:
copy this folder with its `tool.json` into a project's `Tools/` directory, change
`id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `chiptune`
- `apiVersion`: `1`
- `surface`: `react` (piano-roll, keyboard, and channel editing need custom
  interaction, so no declarative views)

## Commands used

- `song.list`
- `song.create`
- `song.open`
- `song.save`
- `song.preview`
- `song.stopPreview`
- `song.export`
- `audio.buses`

## Events consumed

- `ProjectFilesChanged` (refreshes the song list after any save/export)
- `CommandFailed`

All commands are public backend commands listed by `command.describe`; this
bundle needs no private path.

## UI

- **Songs**: list, create (`song.create` builds a DTO-only 16-channel default
  song — persist it with `song.save`), open, and save (new files take the
  sanitized name under the project's Audio assets root; an already-open song
  saves back to its own path).
- **Channels** (up to 16): add/remove/rename; per-channel editor with waveform
  (Square/Pulse/Triangle/Saw/Noise), Pulse duty slider, ADSR, vibrato
  (rate/depth), arpeggio (intervals/rate), volume, pan, and a bus picker fed by
  `audio.buses` (empty falls back to Master at runtime).
- **Effect slots**: shared `EffectSlotEditor` (same component the Mixer tool
  uses) edits only the parameters the slot's type reads — Reverb, Delay,
  LowPass, HighPass, BandPass, Chorus, Distortion, Compressor (ratio 20 =
  limiter).
- **Patterns**: add/remove/rename, length in steps (1..256), and a per-channel
  piano-roll grid (steps × pitches) with click-to-place/erase notes, a FL-style
  piano keyboard for entry, and gate-length editing (`:N` suffix). Patterns
  play back in list order.
- **Preview**: `song.preview` on the in-memory song, `song.stopPreview` to stop.
  Requires the project's `AudioSoftwareMixing` backend; the failure surfaces as
  a clean message otherwise.
- **Export**: `song.export` writes the `.song` plus a 16-bit PCM WAV (full
  mixdown or a single channel, loop count 1..100, sample rate 8000..192000) and
  the result paths are shown.

## Step token grammar

`C-4`/`C#4`/`Db3` start a note (octaves 0–9, C4 = MIDI 60), an optional `:N`
suffix sets the gate length in steps, `.` is a rest, and `=` is a note-off.
