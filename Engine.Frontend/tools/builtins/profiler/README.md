# Profiler (built-in tool)

React panel for the engine's scope profiler (debug tools plan, Tool 1 — serves
`BF24 — Profiling pass`). It is a pure readout over the `EditorBackendHost`
command bridge; all data is collected inside the engine. Copy this folder with
its `tool.json` into a project's `Tools/` directory, change `id` and `title`,
then run `tools.reload` to make a project-local variant.

## Data flow

- The engine instruments `GameHost.Update` / `TickUpdate` / `Render` and the
  per-system update/render iteration with `Engine.Core.Diagnostics.Profiler`
  scopes, and records one `FrameSample` per frame into `FrameRecorder.Frames`.
- All of that is opt-in: nothing is recorded while the Profiler debug tool is
  off (`DebugTools.IsEnabled(DebugTool.Profiler)`, seeded from
  `TESSERACT2D_TOOL_PROFILER`).
- This panel polls `profiler.stats` (pull-based; no push events) and renders
  the section table plus the frame-window aggregates.

## Commands

| Command              | Input              | Output                                                       |
| -------------------- | ------------------ | ------------------------------------------------------------ |
| `profiler.stats`     | `{}`               | `{ enabled, sections[], frames{ retained, capacity, frameMs, deltaSeconds, maxFixedStepsRun, last } }` |
| `profiler.setEnabled`| `{ enabled: bool }`| `{ enabled }` — flips `DebugTools.SetEnabled(DebugTool.Profiler, …)` |
| `profiler.reset`     | `{}`               | same shape as `profiler.stats`, taken after clearing section aggregates and the frame ring |

`sections[]` entries: `{ name, samples, totalMs, averageMs, minMs, maxMs, p95Ms }`,
ordered by `totalMs` descending. `frames.frameMs` / `frames.deltaSeconds` are
min/avg/max/p95 aggregates over every retained frame; `frames.last` is the most
recent raw `FrameSample` (spiral-of-death signal: growing
`accumulatorRemainingMs` / large `fixedStepsRun`).

## Notes

- The in-engine top-N overlay (Tool 2) draws from the same engine data; this
  panel does not own it.
- `drawCallCount` is currently always 0: the render path has no draw-call
  counter yet, so the field is recorded but unpopulated.
- `Engine/Utilities/FrameProfiler.cs` (bucket-based, summarizes to logs via
  `TESSERACT2D_PROFILE`) predates this tool and is intentionally untouched.
