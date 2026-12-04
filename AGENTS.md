# Agent instructions — Tesseract2D

Persistent guidance for AI agents working in this repository. Start with [README.md](README.md) for repo layout and [docs/00-status-and-scope.md](docs/00-status-and-scope.md) for current implementation status.

## Hard rules

1. **Verify against source, not assumptions or comments.** Many engine/editor areas are partial or stubs (`Engine.Gameplay` is a placeholder; `SceneManager` has no serialized disk-loading methods—`GameHost` handles disk loading/activation; `IsPersistent` is inert). Check `docs/00-status-and-scope.md` and cite exact `path:line` anchors[cite: 2, 5].
2. **Keep `Engine/` (`Engine.Core`) decoupled from the editor.** Do not add new engine-to-editor dependencies (`IEngineContext`/`SessionGlobals` and `Editor/Services/EditorContextManager` are the boundary; static bridges are legacy shims only)[cite: 2, 5].
3. **Never touch `GISM/`.** It is abandoned and outside the main solution.
4. **Scope is 2D only (DesktopGL for Alpha).** Do not add 3D, networking, Lua, Vulkan, or new localization features unless explicitly requested per `docs/12-future-roadmap.md`[cite: 2, 3, 5].
5. **WinForms is frozen; `MockGame` is a sentinel.** Stabilize WinForms only (no new features or cross-process sync with the Photino/React host). Never delete `MockGame` or wire gameplay into it[cite: 2, 3, 6].
6. **Do not treat old samples as format authority.** Ignore `HierarchyTest.scene` (stale JSON). Back up saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` before schema changes and use scratch copies for destructive round-trip tests[cite: 2, 7].

## Token & workflow guardrails

- **Read minimally:** Open the single most relevant doc/file first; read additional docs or source files only when needed[cite: 2].
- **Opt-in reviews and doc sync:** Do **not** run `t2d-reviewer`, `t2d-doc-auditor`, or `t2d-doc-sync` automatically after edits unless the user asks or explicitly requests a review/doc update.
- **Fast path:** For small, clear, or single-subsystem tasks, make the change, run targeted verification, and report without extra passes[cite: 2].
- **New sessions:** Start a new OpenCode session after editing `AGENTS.md`, `opencode.json`, or files in `.opencode/`[cite: 1, 2].

## Starting doc by task

| Task                                   | Read first                                          |
| -------------------------------------- | --------------------------------------------------- |
| Engine / ECS / runtime                 | `docs/00-status-and-scope.md`[cite: 2, 5]           |
| Serialization / databases / manifests  | `docs/03-projects-and-serialization.md`[cite: 2, 7] |
| WinForms editor / inspector            | `docs/07-editor-internals.md`[cite: 2]              |
| Photino / React editor boundary        | `docs/08-react-editor-boundary.md`[cite: 2]         |
| Build / `.mgcb` / `MockGame` / targets | `docs/09-build-and-content.md`[cite: 2, 3]          |
| Odd behavior / known issues            | `docs/10-known-issues.md`[cite: 2]                  |
| Scope / roadmap                        | `docs/12-future-roadmap.md`[cite: 2]                |
| Active Alpha v1 work                   | `docs/14-alpha-todo.md`[cite: 2]                    |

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
