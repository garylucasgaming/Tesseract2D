# Mixer tool

Built-in React bundle for editing the project's `.mixer` audio bus graph (the
panel deferred from Phase 3b). It is a normal tool bundle, not a privileged
panel: copy this folder with its `tool.json` into a project's `Tools/`
directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `mixer`
- `apiVersion`: `1`
- `surface`: `react` (per-bus cards with effect chains, sends, and sidechain
  need custom interaction, so no declarative views)

## Commands used

- `mixer.load`
- `mixer.save`
- `audio.buses`

## Events consumed

- `ProjectFilesChanged` (refreshes the loaded mixer state after other tools
  save audio files)
- `CommandFailed`

All commands are public backend commands listed by `command.describe`; this
bundle needs no private path.

## UI

- **Load/Save**: `mixer.load` returns the mixer document (its manifest path or
  `null` when the project has no mixer asset yet — an implicit Master-only
  mixer is shown) and `mixer.save` persists it, updating the project manifest
  reference when the save path changes.
- **Buses** in Master-first order as returned by `mixer.load`: rename, gain
  (0..4), mute/solo, add/remove (Master cannot be removed; the backend
  normalizer guarantees exactly one Master first, dedupes names, and clamps).
- **Effect slots per bus**: shared `EffectSlotEditor` (same component the
  Chiptune tool uses) editing the parameters the slot's type reads.
- **Sends**: per-bus aux sends (target bus + level 0..1; empty/self targets are
  dropped by the backend).
- **Sidechain**: source bus, threshold (dB), ratio, attack/release (ms).
