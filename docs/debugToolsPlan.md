# Debug Tools Plan

Plan for a set of engine debug tools. Each tool is a separate, independently loadable component so partial completion is useful and overhead stays opt-in.

Decisions made at planning time (2026-12-10):

- **UI target:** both in-engine overlay and React/Photino editor panel.
- **Smoke Pass:** console-first (standalone runner, exit code, CI-able); editor trigger comes later via the Test Runner panel.
- **Runtime console exposure:** included in this effort.

## Context from survey

- Tests: 3 xUnit projects (`Engine.Tests`, `Engine.Frontend.Tests`, `Editor.Backend.Tests`), run via `scripts\build.ps1:47-69` with TRX results to `artifacts\test-results`. No CI.
- No profiler, FPS counter, or debug overlay exists anywhere in the engine today; only the log system (`Engine\Utilities\Log.cs:19` → `LogBridge`).
- Hook point: `GameHost.Update/Render/TickUpdate` (`Engine\Runtime\GameHost.cs:348-394`); headless mode exists and is test-covered.
- Editor UI: WinForms is frozen (no new features), so editor-facing debug UI must go through the React/Photino tool-bundle pattern (see `ConsoleParityBundleTests` / `SimulationControlsBundleTests`) via the `EditorBackendHost.cs:41` command bridge. `ArchitectureTests.cs` enforces Engine.Core decoupling.
- `docs/15-beta-todo.md:90` has **BF24 — Profiling pass**, which gates several later items; the profiler tool directly serves it.

## Phase 0 — Shared diagnostics foundation (`Engine.Core`)

New `Engine/Core/Diagnostics/` (or matching existing namespace layout):

- `FrameStats` ring buffer — frame time, delta, entity/draw counts, fixed-step accumulator behavior.
- `Profiler` static scope API — `Profiler.Begin/End` or `Profiler.Scope(...)`, Stopwatch-based, thread-safe aggregates (min/avg/max/p95), **no-op when disabled** so release builds pay nothing.
- Tool registry/toggles so each of the 5 tools enables independently.

Constraints honored: no editor dependencies (guarded by `ArchitectureTests.cs`); data leaves the engine only via host/context readout.

## Tool 1 — Profiler (serves BF24)

- Instrument `GameHost.Update` (`GameHost.cs:348`), `TickUpdate`, `Render`, and per-system iteration.
- **React panel:** new backend tool bundle (following `SimulationControlsBundleTests` pattern) querying profiler stats over the `EditorBackendHost` command bridge.
- **In-engine:** top-N sections drawn by the overlay.
- Verify: unit tests on aggregation + one real-scene profiling session = BF24 acceptance; record findings against gated items (e.g. deferred `Has<T>`/And indexing at `docs/15-beta-todo.md:127`).

## Tool 2 — Debug Overlay

- F3-toggleable, drawn in the engine render path: FPS, frame-time graph from `FrameStats`, entity count, active scene, memory, profiler top-N.
- Off by default; a thin consumer of Phase 0 data, not a second system.

## Tool 3 — Test Runner

- Backend command spawning `dotnet test` **per project** (never the `.sln`), same flags as `scripts\build.ps1:47-69` (consider extracting shared invocation logic so script and tool don't drift), TRX to `artifacts\test-results`, parsed results (counts + failing test names) in a React panel.
- Also used to run the Frontend contract tests when needed.

## Tool 4 — Smoke Pass (console-first)

- Standalone console runner (e.g. `tools/smoke/` project or a `scripts` companion): copies a saved project to scratch, boots via `GameHost` headless mode, runs N fixed frames, asserts zero Error-severity log entries (+ optional scene serialization round-trip), exits non-zero on failure so it's CI-able later.
- Config inputs: project path, scene, frame count.
- Later: a "Run smoke" button in the Test Runner panel invoking the same runner.
- Saved projects live under `D:\GameDevelopment\TestFolderEngine\TestProject\` — use scratch copies only (AGENTS.md rule 6).

## Tool 5 — Runtime Console

- Expose `GameHost.TryExecuteCommand` (`GameHost.cs:308`) through the existing React console tool bundle so debug commands work at runtime from the editor.

## Execution order

1. Phase 0
2. Tool 1 — Profiler
3. Tool 2 — Debug Overlay
4. Tool 3 — Test Runner
5. Tool 4 — Smoke Pass
6. Tool 5 — Runtime Console

Each tool lands independently with its own tests. New session per tool (one task per session rule); no automatic reviewer/doc-sync passes unless requested.

## Open detail (settle at implementation start)

Engine→React stats readout mechanism: polled backend command vs. push via `LogBridge`-style events. Start with **polled commands** — profiler data is naturally pull-based, and the tool bundle tests lock the contract.
