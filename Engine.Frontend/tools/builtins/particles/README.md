# Particles tool

Built-in tool window for authoring `ParticleEmitterComponent`s on the selected
GameObject: a grouped emitter form (emission, start properties, randomness,
over-lifetime curves, behavior, renderer) that edits the live component through
the same scene command path the Inspector uses. It is a normal tool bundle:
copy this folder with its `tool.json` into a project's `Tools/` directory,
change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `particles`
- `apiVersion`: `1`
- `surface`: `react` (the grouped form, preview panel and burst list need custom interaction)
- `dock`: `center`
- `permissions`: `selection:read`, `property:read`, `property:write`, `viewport:read`, `files:read`, `files:write` (the `files:*` pair rides in with `assets.keys`/`curve.get`, which the tool only calls read-only)

## Commands used

- `hierarchy.refresh`
- `property.describe`
- `property.get`
- `property.set`
- `particles.bursts.get`
- `particles.bursts.set`
- `particles.playback`
- `particles.scrub`
- `particles.preset.list`
- `particles.applyPreset`
- `viewport.screenshot`
- `assets.keys`
- `shader.params.describe`
- `shader.params.get`
- `shader.params.set`
- `curve.get`
- `tools.open`
- `tools.reload`
- `command.describe`

## Events consumed

- `SelectionChanged`
- `SceneHierarchyChanged`
- `PropertyChanged`
- `CommandFailed`

`property.describe`/`property.get`/`property.set` are the Inspector's shared
scene commands: every scalar field (numbers, booleans, enums, Vector2 extents,
Vector4 color, curve/texture asset keys) dispatches `property.set` with the same
raw-value token encoding the Inspector uses, so edits land through the normal
scene editing path and are rejected while the simulation is playing.

`Bursts` is a `List<ParticleBurst>` collection, which the token-based
`property.set` cannot edit; the tool therefore uses the dedicated
`particles.bursts.get`/`particles.bursts.set` commands, which read and write the
typed burst list (camelCase `{ time, count }` entries) on the live component in
one validated commit. All commands except `tools.open`/`tools.reload`/
`command.describe` mutate or read the scene, so nothing in the tool writes asset
files.

## Live preview (T3)

The top panel shows the live editor viewport through the shared read-only
`viewport.screenshot` command (the ShaderPreviewService RenderTarget→PNG
pipeline): a capture toggle (default ON with an emitter selected) polls every
~250 ms and renders the ≤256px base64 thumbnail into an `<img>`. The capture is
a read-only command, so the loop keeps running while the simulation is playing;
there is no emitter-focused framing — the panel shows the whole presented scene
view, like every other consumer of that pipeline. Every capture also writes a
throwaway full-res PNG to the OS temp directory (`%TEMP%/Tesseract2D/
screenshots`), which is the command's existing behavior.

The playback row drives the selected emitter's runtime seam:

- `particles.playback` `{ entityId, componentType, action }` with `action` ∈
  `play | pause | resume | stop | restart | status` returns the live state
  (`isPlaying`, `isPaused`, `playbackTime`, `loopPeriod`). Play/restart is a
  full restart (pool cleared, bursts re-fired); pause freezes the whole
  simulation pass while the pool keeps its live particles.
- `particles.scrub` `{ entityId, componentType, time }` seeks the emitter clock
  (seconds; negative clamps to 0). The scrub slider is bounded by `loopPeriod`
  (mirrors the update system's rule: max of the last burst time and
  StartLifetime). Scrubbing only moves the emission clock — live particles are
  not resimulated, and bursts between the old clock position and the target are
  skipped.

Both commands are editor-mode-only (`RequiresEditorMode`): while the simulation
is playing the dispatcher rejects them and the tool surfaces the error like any
rejected form edit. They change no serializable scene state, so they do not mark
the scene dirty.

## Presets (T5)

A small starter library ships inside the bundle: `fire`, `smoke`, `sparks` and
`rain`, one plain camelCase JSON file each under `presets/` (the same
file-backed pattern the preferences tool's theme presets use — no database
coupling). `particles.preset.list` reads that folder and returns
`{ presets: [{ id, title, description }] }` (invalid files are skipped, and a
missing folder lists empty). The Presets section shows each preset as a card
with a one-click Apply button.

`particles.applyPreset` `{ entityId, presetId }` applies a starter emitter to
the target GameObject:

- when the entity has no `ParticleEmitterComponent`, the command creates one
  through the same `EditorSceneSession.AddComponent` path the Inspector's
  component picker uses (the response reports `componentCreated: true`);
- when one is already attached, the preset's values overwrite the emitter's
  editable fields (emission/bursts/shape, start properties + randomness,
  behavior, renderer). Runtime-only members (`isPlaying`, `playbackTime`, the
  loaded texture) and fields a preset omits are left untouched;
- presets never reference project-specific assets: the over-lifetime curve
  paths and `texturePath` ship EMPTY by design (white fallback texture, start
  values hold over lifetime). Link curves and textures afterwards through the
  form, CurveEditor and JuiceFX;
- the response reports whether the entity has a `TransformComponent`
  (`hasTransformComponent: false` means particles cannot simulate in the scene
  yet — add one from the Inspector);
- the command is `MutatesScene` (dirty marking + PropertyChanged + a
  SceneHierarchyChanged fan-out so open Inspectors see a newly created
  component), so the dispatcher rejects it while the simulation is playing,
  exactly like a rejected form edit.


## Curve passthrough + shader link-out (T4)

Over-lifetime curve fields are editable asset-key inputs (via `property.set`)
with an "open in CurveEditor" affordance (`tools.open` `curve-editor`) and a
cheap `curve.get` summary readout (key count + default mode) underneath; curve
editing itself stays in the CurveEditor tool.

The Shader section edits the `ShaderComponent` on the same GameObject — the
component `ParticleRenderSystem` groups emitter batches by. If the entity has no
`ShaderComponent` the section shows a hint and never auto-adds one. It provides:

- an Effect asset picker (text input over an `assets.keys` `effect` datalist)
  plus the legacy `Color`/`Strength` fields, all through `property.set`;
- the typed parameter list through the Inspector's
  `ShaderParametersSection` (which drives `shader.params.get`/`describe`/`set`
  with the shared per-kind controls — bool/color/float/texture2d);
- an "Open in JuiceFX" button (`tools.open` `juicefx`) for graph editing.
