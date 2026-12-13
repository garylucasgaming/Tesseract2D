---
name: Tesseract2D doc sync
description: Use ONLY when explicitly asked to update Tesseract2D documentation after a code change
---

# Tesseract2D doc sync

Run this skill **only when the user explicitly asks to update docs**—never automatically after code edits.

## Workflow

1. Target **only** the single doc directly affected by the change (e.g., `docs/00-status-and-scope.md`, `docs/10-known-issues.md`, or an archived queue such as `docs/archive/15-beta-todo.md`). Do not sweep unrelated docs.
2. Check exact `path:line` anchors in the touched source files and cite repo-root-relative paths (e.g., `Engine/ECS/GameScene.cs:222-225`).
3. Use accurate status badges (`Working` / `Partial` / `Stub` / `Experimental` / `Unused/WIP`) and describe actual implemented behavior rather than aspirational comments or designs.
4. Prefer concise cross-links over duplicating sections, and verify any modified links resolve.
