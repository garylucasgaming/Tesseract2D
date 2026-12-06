# TimelineEditor tool

Built-in tool window for authoring event-chain timelines: it writes the
engine-owned `.timeline` assets under the project's Timelines assets folder
(`Content/Assets/Timelines`). A timeline is a set of named free-form chains;
each chain is a flat sequence of `wait` actions (duration in seconds) and
`event` actions (target GameObject + component + method). It is a normal tool
bundle: copy this folder with its `tool.json` into a project's `Tools/`
directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `timeline-editor`
- `apiVersion`: `1`
- `surface`: `react` (the lane view needs custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

- `timeline.list`
- `timeline.get`
- `timeline.save`
- `hierarchy.refresh`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All four timeline/hierarchy commands are public backend commands listed by
`command.describe`; this bundle needs no private path. Timelines are asset
files only: nothing in the tool applies to the live scene. Components bind a
timeline through a `[Timeline]`-widget string field (a `.timeline` asset key
without extension) and play chains with `TimelineComponent.Play`/`Stop`, fired
by `TimelineSystem`. Blocks in a lane are positioned left-to-right by
accumulated time, so lane length reads as chain duration; `wait` actions
render as gray spacer blocks with their duration, `event` actions as labeled
blocks (target · component · method). `timeline.save` emits
`ProjectFilesChanged` so the Assets browser refreshes.
