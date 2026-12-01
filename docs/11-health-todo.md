# 11 — Engine Health TODO (Archived)

**Status:** `Archived`. The hardening pass is closed. P0-1 through P0-10, P1-1 through P1-10, P2-1 through P2-5, and P3-1 through P3-3 were completed; the remaining entries were deferred, carried forward, or historical evidence rather than active health work.

Active work for the current target is tracked in [14 — Current TODO: Alpha v1](14-alpha-todo.md). Target features and scope decisions remain in [12 — Target Roadmap](12-future-roadmap.md).

## Where the remaining items went

| Former item | Current destination |
|---|---|
| P2-6 — centralize dirty state and commands | [14-alpha-todo.md](14-alpha-todo.md), A2 landed; A3.2/A3.3 closeout |
| P2-7 — unify inspector metadata | [14-alpha-todo.md](14-alpha-todo.md), A3.2 property schema |
| P3-5 — retire or implement platform stubs | Deferred in [14-alpha-todo.md](14-alpha-todo.md); Beta target in [12-future-roadmap.md](12-future-roadmap.md) §5 |
| P3-6 — content configuration drift | [14-alpha-todo.md](14-alpha-todo.md), A12 content gate |
| P1-10 deferred collision-callback signature | [13-refactor-todo.md](13-refactor-todo.md) §2A; no active Alpha item |

## Historical material

The full prioritized checklist, verification asset inventory, acceptance notes, and execution-order diagram are preserved at [docs/archive/11-health-todo.md](archive/11-health-todo.md). Do not edit the archive; add current-target work to [14-alpha-todo.md](14-alpha-todo.md) and target features to [12-future-roadmap.md](12-future-roadmap.md) instead.

The portable fixture inventory is still useful for serializer verification and remains available in the archive under **Existing verification assets**. The author's saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` are now maintained Alpha integration fixtures: back them up and make additive changes when formats change, while using scratch copies for destructive round-trip tests. Current fixture state is summarized in [00-status-and-scope.md](00-status-and-scope.md) and [14-alpha-todo.md](14-alpha-todo.md).

## See also

- [14-alpha-todo.md](14-alpha-todo.md) — active task list for the current target
- [12-future-roadmap.md](12-future-roadmap.md) — target features and scope decisions
- [13-refactor-todo.md](13-refactor-todo.md) — non-scheduled refactor inventory
- [archive/11-health-todo.md](archive/11-health-todo.md) — historical hardening checklist
