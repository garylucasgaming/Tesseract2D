---
name: Tesseract2D health task (historical)
description: Historical workflow for the archived hardening checklist; the Beta v1 queue (formerly docs/15-beta-todo.md) closed 2026-12-13 and is archived at docs/archive/15-beta-todo.md
---

# Tesseract2D health task (historical)

`docs/11-health-todo.md` is an archive index. The full historical checklist is in `docs/archive/11-health-todo.md`. The Beta v1 queue is closed and archived at `docs/archive/15-beta-todo.md`; the Alpha v1 queue is archived at `docs/archive/14-alpha-todo.md`. Do not open new hardening items from the archive.

## Workflow

1. For a historical question, read the item in `docs/archive/11-health-todo.md`, its issue in `docs/10-known-issues.md`, and its evidence in `docs/00-status-and-scope.md`.
2. Re-verify the claim against current source before answering. Line numbers drift; search by symbol. If it is already fixed, say so and update the affected docs instead of writing code.
3. If the request is active work, route it to the current status source `docs/00-status-and-scope.md` (the Beta v1 queue is archived at `docs/archive/15-beta-todo.md`) and use the normal planning/implementation workflow instead of this skill.
4. Build the affected project individually. Use `t2d-content-build` for build and content constraints.
5. Verify with the manual saved-project workflow in the archive under **Existing verification assets**. Unit tests under `Engine.Tests` supplement this; they do not replace it.
6. Update `docs/00`, `docs/10`, and the archive only when correcting a historical claim. The Beta v1 queue is archived at `docs/archive/15-beta-todo.md` and no longer takes active status.

## Execution constraints

- WinForms is frozen. Command/dirty work landed in A2 with A3.2/A3.3 closeout, and inspector metadata is A3.2 in `docs/archive/14-alpha-todo.md`; neither belongs in deep WinForms refactors.
- P3-4 (WinForms dirty tracking) was dropped; do not resurrect it.
- P3-3 landed as an engine host policy: assembly swaps report `ReloadRequired`, and `scene.reload` reloads from disk. Frozen WinForms is not wired to that event.
- Do not add 3D, networking, Lua, Vulkan, or a separate localization system as a "bonus" fix.
