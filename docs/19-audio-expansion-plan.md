# 19 — Audio Expansion Plan

Status: **plan (not implemented)**. This doc is a proposal for extending the engine's
audio stack: 2D spatial audio, bus mixing with sidechaining, a user-extensible DSP
effect system, and a Photino/React-hosted chiptune creation tool. Nothing in this doc
is implemented yet; see [00-status-and-scope.md](00-status-and-scope.md) for the
canonical status source.

## Decisions (agreed 2026-12-10)

1. **Full software mixing graph** — all voices render through a software DSP graph on
   `DynamicSoundEffectInstance`. Real sidechaining, per-bus effects, and the synth tool
   all reuse the same code path.
2. **Phased order: spatial → mixer → DSP → synth/tool.**
3. **Chiptune tool lives as a Photino/React editor tool**, not a standalone app.

## Current state (verified 2026-12-10)

- `Engine/ECS/Components/AudioComponent.cs` — one clip per component: `SoundPath`,
  `Volume`, `Pitch`, `IsLooping`, `PlayOnStart`, plus `Play()`/`Stop()` callable from
  GameEvents (parameterless, e.g. for `InputActionComponent` presses).
- `Engine/ECS/Systems/AudioSystem.cs` — per-scene system; one playback voice per
  component; handles play-start, editor preview (`RequestPreview`/`StopPreview`),
  GameEvent-driven play/stop, and voice release on stop/disable.
- `Engine/Runtime/AudioPlayback.cs` — the `IAudioPlayback` / `IAudioClipBank` seam:
  MonoGame `SoundEffectInstance`-backed playback over ContentManager-loaded clips.
  Tests already fake this seam (`Engine.Tests/AudioSystemTests.cs`), so backend swaps
  are testable.
- Editor preview wiring: `Editor.Backend/Audio/AudioCommands.cs`,
  `Editor.Backend.Tests/AudioCommandsTests.cs`,
  `Engine.Frontend.Tests/InspectorAudioBundleTests.cs`.
- No spatialization, no buses, no DSP today.

## Key technical constraint

MonoGame DesktopGL (OpenAL) `SoundEffectInstance` supports `Volume`/`Pitch`/`Pan`
(and MonoGame's 3D `Apply3D`), so **spatial audio can ship on the existing
hardware-mixing path cheaply**. But hardware voices cannot be tapped, so
**sidechaining** (needs to hear the signal it ducks against) and **per-bus effects**
require a **software mixing graph**: render buses to PCM and submit via
`DynamicSoundEffectInstance`. This is why the graph is the final target rather than
the day-one backend.

## Phase 1 — 2D spatial audio (hardware path, ships fast)

- New **`AudioListenerComponent`**: one active listener per scene (first enabled one
  wins), placed on the camera or player GameObject.
- **`AudioComponent` additions**: `SpatialEnabled`, `MaxDistance`, rolloff curve,
  `DopplerLevel`. Emitter position = the component's GameObject transform — no
  separate emitter node needed for 2D. All new fields default to today's behavior so
  existing scenes serialize unchanged.
- Per-frame in `AudioSystem.Update`: pan from `(emitter.x − listener.x)`, distance
  attenuation (linear + configurable rolloff), optional Doppler from relative
  velocity. **Stereo pan, not MonoGame's 3D API** — this is a 2D engine.
- `IAudioPlayback` gains `Pan`; `SoundEffectPlayback` maps it to
  `SoundEffectInstance.Pan`.
- **Editor preview always bypasses spatialization** (the listener would otherwise
  mute most previews).
- Files touched: `Engine/ECS/Components/AudioComponent.cs`,
  `Engine/ECS/Systems/AudioSystem.cs`, `Engine/Runtime/AudioPlayback.cs`, new
  `AudioListenerComponent`.
- Verification: extend `Engine.Tests/AudioSystemTests.cs` with a fake playback
  capturing pan/volume against listener/emitter setups.
- Backend note: when Phase 3 lands, this math moves into per-voice panner nodes. The
  component-facing contract (listener/emitter components, `AudioComponent` fields)
  does not change, so no rework for scenes or tests.

## Phase 2 — Mixing: buses + `AudioMixer` asset

- New **`AudioMixer` YAML asset**: named buses (Master, Music, SFX, Ambience, UI, …)
  with gain, mute/solo. Manifest entry; loaded through `AssetManager`.
- **Declarative routing**: components get a `Bus` string and are assigned to that bus
  by `AudioSystem`. Components never own or reference the mixer object. This is the
  Unity AudioMixer-groups / FMOD-buses convention and keeps GameObjects decoupled
  from mixing — audio stays a property of components while routing is scene-global.
- Per-frame voice gain = component volume × bus gain × spatial attenuation.
- Optional static ducking rule ("duck bus A by X dB while bus B plays") as a taste of
  sidechaining without DSP.
- Editor: bus dropdown sourced from the project's mixer asset (precedent:
  `Engine/Utilities/AudioPathConverter.cs` for audio asset keys).
- **Risk area**: new asset type touches manifests + scene deserialization →
  use the serialization-verification workflow (scratch copies + backed-up saved
  projects) when implementing. See [03-projects-and-serialization.md](03-projects-and-serialization.md).

## Phase 3 — Software DSP graph (the big one)

- **Output**: `DynamicSoundEffectInstance` at 48 kHz stereo. Dedicated audio thread
  with lock-free handoff; the update thread never mixes. Buffer sizes ~10–20 ms.
- **Voices**: software-voice backend implementing `IAudioPlayback`; PCM cached once
  from `SoundEffect.GetData()`, per-voice linear-interpolation resampling for pitch.
- **Graph shape**: voice → per-voice chain (filter, gain, panner) → bus → sends /
  inserts → master → output. Phase 1 spatial math moves here unchanged in contract.
- **User-extensible effects**: `IAudioEffect { Process(Span<float> buffer, int
  sampleRate); Reset(); }`. Built-ins: reverb (Freeverb/Schroeder-style), delay,
  biquad low/high/band-pass, chorus, distortion, compressor/limiter. **Users create
  effects in code by implementing `IAudioEffect` and attaching it to a bus or
  voice** — no editor work required.
- **Sidechain as a mixer feature**: bus-level `SidechainSource` (bus name) +
  threshold / ratio / attack / release, driven by an envelope follower on the source
  bus. Serialized in the mixer asset.
- The `IAudioClipBank`/`IAudioPlayback` seams keep existing tests valid; the graph
  gets its own test surface (render known PCM, assert output).

## Phase 4 — Synth core + chiptune tool

- **Synth core lives in `Engine.Core`** (`Engine/Runtime/Audio/`): generator voice
  types (square, pulse-with-duty, triangle, saw, noise), ADSR, vibrato, arpeggio, and
  a song-format voice type so games can play chiptune tracks natively. Keeping the
  core in the engine preserves the engine↔editor decoupling rule — the tool is a
  consumer of engine types, not the other way around.
- **Tool as a Photino/React editor panel** (see
  [08-react-editor-boundary.md](08-react-editor-boundary.md)):
  - FL-style piano keyboard + per-channel piano-roll.
  - 8–16+ channels (well past the 5-channel chiptune standard).
  - Per-channel waveform, ADSR, vibrato/arpeggio, effect slots.
  - Pattern-based sequencing.
  - WAV export + engine song format, written through the project's Audio assets.

## Risks

- **Latency / CPU**: software mixing must budget voice counts (~64) and buffer sizes
  (~10–20 ms). The audio-thread design is fixed up front in Phase 3, not bolted on.
- **Serialization**: new asset type + bus-name references are schema changes; run
  round-trip tests on scratch copies of the saved projects
  (`D:\GameDevelopment\TestFolderEngine\TestProject\`), backed up first.
- **Backend switch**: Phase 3 changes `AudioSystem`'s backend mid-project; the
  Phase 1 contract must be honored by tests on both backends.
- **Scope**: DesktopGL for Alpha; no new platform targets or 3D audio. The tool is a
  new feature in the Photino/React host (WinForms stays frozen; `MockGame` untouched).
