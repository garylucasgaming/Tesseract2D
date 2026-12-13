# Agent instructions — Tesseract2D

Persistent guidance for AI agents working in this repository. Start with [README.md](README.md) for repo layout and [docs/00-status-and-scope.md](docs/00-status-and-scope.md) for current implementation status.

## Hard rules

1. **Verify against source, not assumptions or comments.** Many engine/editor areas are partial or stubs (`Engine.Gameplay` is a placeholder; `SceneManager` has no serialized disk-loading methods—`GameHost` handles disk loading/activation; `IsPersistent` is inert). Check `docs/00-status-and-scope.md` and cite exact `path:line` anchors[cite: 2, 5].
2. **Keep `Engine/` (`Engine.Core`) decoupled from the editor.** Do not add new engine-to-editor dependencies (`IEngineContext`/`SessionGlobals` and `Editor/Services/EditorContextManager` are the boundary; static bridges are legacy shims only)[cite: 2, 5].
3. **Never touch `GISM/`.** It is abandoned and outside the main solution.
4. **Scope is 2D only (DesktopGL for Alpha).** Do not add 3D, networking, Lua, Vulkan, or new localization features unless explicitly requested per `docs/archive/15-beta-todo.md`[cite: 2, 3, 5].
5. **WinForms is frozen; `MockGame` is a sentinel.** Stabilize WinForms only (no new features or cross-process sync with the Photino/React host). Never delete `MockGame` or wire gameplay into it[cite: 2, 3, 6].
6. **Do not treat old samples as format authority.** Ignore `HierarchyTest.scene` (stale JSON). Back up saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` before schema changes and use scratch copies for destructive round-trip tests[cite: 2, 7].

## Token & workflow guardrails

- **Read minimally:** Open the single most relevant doc/file first; read additional docs or source files only when needed[cite: 2].

- **Opt-in reviews and doc sync:** Do **not** run `t2d-reviewer`, `t2d-doc-auditor`, or `t2d-doc-sync` automatically after edits unless the user asks or explicitly requests a review/doc update.

- **Fast path:** For small, clear, or single-subsystem tasks, make the change, run targeted verification, and report without extra passes[cite: 2].

- **New sessions:** Start a new OpenCode session after editing `AGENTS.md`, `opencode.json`, or files in `.opencode/`[cite: 1, 2].

- **Batch shell commands:** Never run 5–10 separate `Shell` calls when one PowerShell snippet or single command can answer the question at once.

- **Read files directly instead of shelling out:** Use the built-in `Read` / `Grep` tools instead of spawning `Shell` (`Get-Content`, `Select-String`) to inspect text or JSON files.

## Status and to-do doc conventions

- `docs/00-status-and-scope.md` is the **single canonical status source**. Other docs should point to it instead of repeating subsystem status paragraphs.
- `docs/archive/15-beta-todo.md` is the archived Beta v1 queue — closed 2026-12-13: all BF1–BF42 landed and the unscheduled refactor backlog (the former `docs/13-refactor-todo.md`, consolidated into it 2026-12-10) was completed; the only item still parked there is the `TrackedContentManager` cache-key normalizer, blocked on MonoGame (external dependency). `docs/archive/14-alpha-todo.md` is the archived Alpha v1 queue (historical, no new work). `docs/archive/11-health-todo.md` is historical and must not gain active work.
- To-do item shape: `### [ ] A# — title`, one **Status** line (criterion, what landed, what remains), then 1–3 bullets with target files/`path:line` anchors and verification. Keep each bullet to 1–3 lines; no multi-paragraph history or repeated suite totals.
- Completed items collapse to one line (`- [x] A# — title — outcome`) under an Archived heading. Accepted items keep their acceptance date.
- Do not hardcode volatile test totals or tool counts unless a test/contract enforces them; link to the suite or record instead.
- Every relative Markdown link must resolve. Deleted/archived docs use their real path (for example `docs/archive/11-health-todo.md`), and links to missing design/plan folders are removed.
- When changing the canonical viewport/A12 contract phrases, update `Engine.Frontend.Tests/DocumentationSyncTests.cs` and `LiveViewportContractTests.cs` in the same change.

## Context discipline

Tool output stays in the transcript for the rest of the session and is re-sent on every later step, so every avoidable token is paid for many times over. Follow these rules:

- **No full-file reads over ~150 lines.** `Grep` for the symbol/string first, then `Read` a targeted range with `offset`/`limit` (e.g., 60–120 lines). Never read an entire 500+ line file "for context".
- **Never re-read a file already in context.** After an `Edit`, re-read only the changed span if verification is actually needed. Do not re-read to "confirm" or rebuild a mental model you already have.
- **Every `Grep` must be narrow.** Set `include` (e.g., `*.cs`), a specific `path`, and `limit` ≤ 25. A broad grep over `docs/` can cost 15k tokens in one call.
- **Cap build/test output.** Use `-v q --nologo --no-restore`, then pipe to the last ~40 lines or filter for `error|warning`. If the full log matters, write it to `D:\Temp\opencode\` and grep that file instead of dumping it into chat.
- **Diff in two passes.** `git diff --stat` / `git show --stat` first; only request the diff for files that matter.
- **One task per session.** Start a new session (or `/compact`) at phase boundaries (audit → plan → implement → review). Do not run 300+ step marathons; long sessions sit near the context ceiling and every step pays full price.
- **Delegate bulk reading to a subagent.** When a task needs many files surveyed, have a subagent read them and return a short summary rather than pulling tens of thousands of tokens into the main transcript.

## Starting doc by task

| Task                                   | Read first                                          |
| -------------------------------------- | --------------------------------------------------- |
| Engine / ECS / runtime                 | `docs/00-status-and-scope.md`[cite: 2, 5]           |
| Serialization / databases / manifests  | `docs/03-projects-and-serialization.md`[cite: 2, 7] |
| Archived WinForms editor (historical) | `docs/archive/07-editor-internals.md`               |
| Photino / React editor boundary        | `docs/08-react-editor-boundary.md`[cite: 2]         |
| Build / `.mgcb` / `MockGame` / targets | `docs/09-build-and-content.md`[cite: 2, 3]          |
| Odd behavior / known issues            | `docs/10-known-issues.md`[cite: 2]                  |
| Scope & Beta plan (archived)           | `docs/archive/15-beta-todo.md`[cite: 2]             |

## Project skills & subagents

Load at most **one** matching skill when the task calls for it[cite: 2]:

- `t2d-engine-context`: `Engine/` code, ECS, components, or runtime[cite: 2, 5]
- `t2d-content-build`: builds, `.mgcb`, `MockGame`, or platform targets[cite: 2, 3]
- `t2d-serialization-verify`: YAML serialization, DTOs, scenes, databases, or manifests[cite: 2, 7]
- `t2d-doc-sync`: updating docs after code changes (only when requested)[cite: 2, 4]
- `t2d-health-task`: historical hardening items in `docs/archive/11-health-todo.md` only[cite: 2, 6]

Read-only subagents (`t2d-reviewer`, `t2d-doc-auditor`) are available only when explicitly requested for an independent audit/review[cite: 1, 2].

## Build & verification

- Build individual projects with .NET 8 (e.g., affected `.csproj`); avoid running `dotnet build Tesseract2D.sln` on Windows if .NET 9 mobile workloads are missing[cite: 2, 3, 5].
- Run `Engine.Tests` or open a copy of the saved projects in `D:\GameDevelopment\TestFolderEngine\TestProject\` when verifying runtime/serialization changes ONLY when explicitly requested[cite: 2, 7].
