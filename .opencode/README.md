# OpenCode project configuration

This directory is **agent tooling**, not engine code. Nothing here is compiled into Tesseract2D.

> After changing `AGENTS.md`, `opencode.json`, or files under `.opencode/`, start a new OpenCode session so changes take effect[cite: 1, 2].

## Layout

```text
.opencode/
├── agents/                 # named subagents with isolated context and permissions
├── skills/                 # on-demand workflows (SKILL.md + supporting files)
└── commands/               # slash commands
```[cite: 1]

## Local agents

| ID | Mode | Purpose |
|---|---|---|
| `t2d-reviewer` | `subagent` | Read-only review of changes when explicitly requested (golden-rule violations, engine→editor coupling, source/doc drift). |
| `t2d-doc-auditor` | `subagent` | Read-only audit of docs against source when explicitly requested. |

Both deny `edit` and `shell`[cite: 1]. Do not run them automatically after routine edits.

## Local skills

| ID | Use when |
|---|---|
| `t2d-engine-context` | Editing `Engine/` code, ECS, components, or runtime[cite: 1] |
| `t2d-content-build` | Building projects, adding content, touching `.mgcb`, `MockGame`, or platform targets[cite: 1] |
| `t2d-serialization-verify` | Changing YAML serialization, DTOs, scenes, databases, or manifests[cite: 1] |
| `t2d-doc-sync` | Updating docs after a code change **only when explicitly requested**[cite: 1] |
| `t2d-health-task` | Historical workflow for the archived hardening checklist (`docs/archive/11-health-todo.md`); Beta v1 queue closed and archived at `docs/archive/15-beta-todo.md`[cite: 1] |

## Token & workflow guardrails

- Third-party skill packs have been removed; keep `.opencode/skills/` focused on project-specific workflows[cite: 1].
- Read only the single most relevant doc/file for a task rather than pre-loading large doc bundles[cite: 2].
- Use subagents and doc-sync skills only when explicitly requested or genuinely needed[cite: 1, 2].
- Start a fresh OpenCode session between distinct tasks so conversation history does not climb to ~100k+ tokens per step.
```
