# Test Runner (built-in tool)

React panel for running the repository's three xUnit test projects from the
editor (debug tools plan, Tool 3). It drives `dotnet test` over the
`EditorBackendHost` command bridge with the exact same invocation as
`scripts\build.ps1:47-69` — that invocation is shared with the script via
`scripts\run-tests.ps1` so the two cannot drift apart. Copy this folder with
its `tool.json` into a project's `Tools/` directory, change `id` and `title`,
then run `tools.reload` to make a project-local variant.

## Design (long-running)

`dotnet test` takes minutes and the command bridge dispatches synchronously, so
the tool is **spawn-and-poll**, never one blocking call:

- `testrunner.run` validates the request and returns immediately after the
  backend spawns the process in a detached background task.
- `testrunner.status` is polled (1s interval) until the snapshot's `phase`
  leaves `running`.
- At most one run exists at a time; a second `testrunner.run` fails with
  `EditorCommandBlocked` until it finishes.

## Data flow

- `testrunner.run` shells out `dotnet test <csproj> -c <config> --nologo
  --results-directory artifacts/test-results --logger "trx;LogFileName=<Project>.trx"`
  — per project, never the `.sln`.
- When the process exits, the backend parses the TRX file the run produced
  (`TestRunTrxParser`): passed/failed/skipped counts plus the failing test
  names. A stale TRX from an earlier run is never reported.
- Everything is opt-in: running is gated on the engine toggle
  (`DebugTools.IsEnabled(DebugTool.TestRunner)`, seeded from
  `TESSERACT2D_TOOL_TEST_RUNNER`, OFF by default).

## Commands

| Command                 | Input                          | Output |
| ----------------------- | ------------------------------ | ------ |
| `testrunner.list`       | `{}`                           | `{ enabled, projects[] }` with `{ id, projectFile, trxFileName }` per known project |
| `testrunner.setEnabled` | `{ enabled: bool }`            | `{ enabled }` — flips `DebugTools.SetEnabled(DebugTool.TestRunner, …)` |
| `testrunner.run`        | `{ project: string, configuration?: string }` | same shape as `testrunner.status`, taken right after the spawn |
| `testrunner.status`     | `{}`                           | `{ enabled, run }` |

`run` is `{ project, phase, exitCode, success, startedAtUtc, completedAtUtc,
results, error, outputTail }` where `phase` is `idle` / `running` /
`completed` / `failed`, and `results` (absent until a TRX was parsed) is
`{ passed, failed, skipped, failedTests[] }`. `outputTail` holds the last
8 KB of combined stdout/stderr for diagnosis.

## Notes

- Known projects (`TestRunnerCatalog`): `Engine.Tests`,
  `Engine.Frontend.Tests`, `Editor.Backend.Tests` — the same relative paths
  `scripts\run-tests.ps1` receives from `scripts\build.ps1`.
- Tool 4 (Smoke Pass) will later add a "Run smoke" entry to this panel; the
  panel itself only drives `dotnet test` today.
- Run state is in-memory only: it does not survive an editor restart.
