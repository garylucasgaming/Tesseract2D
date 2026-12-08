# AnimationTree tool

Built-in tool window for authoring animation state machines: it writes the
engine-owned `.animtree` assets under the project's AnimTrees assets folder
(`Content/Assets/AnimTrees`), one tree per file. It is a normal tool bundle:
copy this folder with its `tool.json` into a project's `Tools/` directory,
change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `animation-tree`
- `apiVersion`: `1`
- `surface`: `react` (the pan/zoom state canvas and animated previews need custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`, `property:read`

## Commands used

- `animtree.list`
- `animtree.get`
- `animtree.open`
- `animtree.save`
- `animtree.validate`
- `graph.nodeTypes`
- `spritesheet.keys`
- `spritesheet.get`
- `component.types.list`
- `property.describe`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All animation tree commands are public backend commands listed by
`command.describe`; this bundle needs no private path. Trees are asset files
only: nothing in the tool applies to the live scene. Each **state** node is
bound to a `.sprsheet` asset and shows an animated film-strip preview computed
in the frontend (the sheet texture is served by `spritesheet.get`; frame
stepping uses the same headless grid math as the sprite editor). Per-cell
GameEvents are authored in the state inspector — the cell event list is the
source of truth, and the *Expose cell ports* toggle additionally renders each
event-bearing cell as a typed `event` output port (visual only; `event` ports
do not connect to anything). **Transitions** are the flow edges between states:
the edge inspector edits the GameEvent trigger name, data conditions
(component type / property / operator / value dropdowns fed by
`component.types.list` + `property.describe` — the same schema the Inspector
uses), the exit-time fraction and the priority. The entry state is implicit:
select a state and press "Set as entry". `animtree.save` emits
`ProjectFilesChanged` so the Assets browser refreshes, and validation issues
from `animtree.validate` are surfaced inline.
