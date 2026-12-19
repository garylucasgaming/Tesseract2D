# Tesseract2D

A custom 2D game engine built on **MonoGame 3.8.x**, with **Aether Physics2D** for physics, a Unity-flavoured ECS, YAML-based serialization, and a data/database system inspired by Unity ScriptableObjects. The editor is currently a separate WinForms application that hosts a MonoGame viewport; an isolated Photino/React host with a DTO/command/event bridge and twelve built-in tools (Hierarchy, Inspector, Database, Tilemap, Console/FPS, Input Actions, Assets, Preferences, Scripts, Managers & Systems, SpriteEditor, Build) now exists in `Engine.Frontend/`. The long-term goal remains a framework-agnostic editor talking to the engine through a real API boundary. The native viewport renders the backend's live scene when a frame resolves and keeps themed placeholders only as the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:458-484`, `:486-517`). The A12 content gate was accepted 2026-12-01; A14–A17 still carry DesktopGL/scratch/pixel verification, so Alpha v1 is not released. See [Engine.Frontend/README.md](Engine.Frontend/README.md) and [docs/08-react-editor-boundary.md](docs/08-react-editor-boundary.md) for the landed paths and remaining gaps.

> **Important:** This engine is **unfinished**. Core ECS, serialization, databases, physics, the shared host loop, manifest-backed configuration, additive scene runtime, and the editor work to varying degrees; DesktopGL can boot from a project manifest but has not been visually re-verified, the other platform hosts are template stubs, and the Multiplatform tree is an isolated experiment. Read [docs/00-status-and-scope.md](docs/00-status-and-scope.md) before assuming any given subsystem or build target is production-ready.

## Documentation

| Document | Purpose |
|---|---|
| [00 — Status & Scope](docs/00-status-and-scope.md) | What works, what is stubbed, and what is aspirational |
| [01 — Architecture](docs/01-architecture.md) | Design philosophy, repository map, naming conventions and glossary |
| [02 — ECS Core](docs/02-ecs.md) | GameObjects, components, scenes, systems, managers, queries, frame flow, physics |
| [03 — Projects & Serialization](docs/03-projects-and-serialization.md) | On-disk project layout, YAML schemas, references, type resolution |
| [04 — Databases & DataComponents](docs/04-databases.md) | The ScriptableObject-analogue data system |
| [05 — Runtime](docs/05-runtime.md) | Boot flow, runtime services, and what is not yet wired up |
| [06 — Authoring Guide](docs/06-authoring-guide.md) | Writing components, systems, scripts, managers, and data in C# and YAML |
| [07 — Editor Internals (archived)](docs/archive/07-editor-internals.md) | Historical: how the removed WinForms editor touched the engine (BF32, 2026-12-11) |
| [08 — React Editor Boundary](docs/08-react-editor-boundary.md) | The Photino/React host, the sole editor: what it needs from the engine |
| [09 — Build & Content](docs/09-build-and-content.md) | Solutions, build targets, prerequisites, content pipeline |
| [10 — Known Issues](docs/10-known-issues.md) | Consolidated gotchas with source citations |
| [11 — Engine Health TODO](docs/archive/11-health-todo.md) | Archived hardening pass; no active work |
| [14 — Alpha TODO (archived)](docs/archive/14-alpha-todo.md) | Archived task list for Alpha v1 — realized 2026-12-04 |
| [15 — Beta TODO (archived)](docs/archive/15-beta-todo.md) | Beta v1 planning queue — closed 2026-12-13; all BF1–BF42 and the post-Beta residue landed |
| [21 — Engine Technical Design](docs/21-engine-technical-design.md) | Presentation-oriented narrative of the engine's technical design |
| [24 — Release Workflow](docs/24-release-workflow.md) | How editor builds are verified, installed, and released to GitHub |

[AGENTS.md](AGENTS.md) contains concise rules for AI agents working in this repository.

## Repository at a glance

```text
Engine/                  Engine.Core — the actual engine (class library, net8.0)
Engine.Content/          MonoGame content builder tool
Editor/                  Removed 2026-12-11 (BF32 — WinForms editor deleted; see docs/archive/07-editor-internals.md)
Engine.Gameplay/         Placeholder game project (nearly empty)
Engine.Desktop.Host/     Reusable DesktopGL game shell (project/content/gameplay/manifest boot)
Engine.Desktop/          Checked-in sample DesktopGL exe wrapping Engine.Desktop.Host
Engine.Frontend/         Experimental Photino/React shell + native MonoGame viewport foundation (no new engine-to-editor coupling or Engine/ source change; uses Engine.Core types through Editor.Backend for the staged gate, cameras, and DTO resolution)
Engine.Frontend.Tests/   xUnit tests for the frontend foundation theme, slot messages, and render state
Engine.Web/              Web host experiment (KNI/nkast BlazorGL)
Engine.Ios/              iOS host stub (MonoGame)
Engine.Android/          Android host stub (MonoGame)
Engine.Multiplatform/    Isolated KNI/nkast multi-platform template experiment
GISM/                    Abandoned custom markup-language experiment — ignore
SavedGameProjectData/    Hardcoded development sandbox used by the editor
Templates/               Seven playable starter projects (see the gallery below)
docs/                    This documentation
```

The real engine code lives in `Engine/`. The platform folders are mostly wrapper targets, several of which are still empty templates. See [01-architecture.md](docs/01-architecture.md) for the dependency picture and [09-build-and-content.md](docs/09-build-and-content.md) for build commands.

## Two framework stacks

- **MonoGame 3.8.x** — `Engine.Core`, the Photino/React editor, Desktop, iOS, Android, content pipeline.
- **KNI/nkast 4.2.9001** — `Engine.Web` and `Engine.Multiplatform` only. **There is no FNA in this repository.**

## Quick orientation for newcomers

1. Read [00-status-and-scope.md](docs/00-status-and-scope.md) — know what is real.
2. Read [01-architecture.md](docs/01-architecture.md) — especially the glossary of overloaded names (`GameSpace`, `PhysicsSpace`, `UISpace`).
3. Read [02-ecs.md](docs/02-ecs.md) and [04-databases.md](docs/04-databases.md) — the two central systems.
4. Use [06-authoring-guide.md](docs/06-authoring-guide.md) when writing game code.
5. Consult [10-known-issues.md](docs/10-known-issues.md) when something behaves surprisingly.
6. Read [15-beta-todo.md](docs/archive/15-beta-todo.md) for target definitions and the 2D-only / DesktopGL-only scope boundaries (Beta v1 queue closed and archived).
7. [15-beta-todo.md](docs/archive/15-beta-todo.md) is the closed Beta v1 queue (archived); the Alpha and health checklists are archived as well.
8. When planning the React editor, read [08-react-editor-boundary.md](docs/08-react-editor-boundary.md); the registry, twelve built-in manifests, and React bodies are landed, while contributed tool handlers remain design.
9. To see the experimental host foundation, run `dotnet run --project Engine.Frontend/Engine.Frontend.csproj` and read [Engine.Frontend/README.md](Engine.Frontend/README.md); it has a landed host/tool bridge but not full editor parity.

## Template gallery

Seven playable starter projects under [Templates/](Templates/), each with its own README (launch/build, controls, architecture, content authoring, known limitations, credits):

- [TopDownRpg](Templates/TopDownRpg/README.md) — top-down action RPG: town/dungeon hub loop, hero gear cycling, dialogue, quests, and chase enemies.
- [Platformer](Templates/Platformer/README.md) — side-scrolling platformer: three tilemap levels with coins, hazards, moving platforms, and a completion flow.
- [Doomlike](Templates/Doomlike/README.md) — first-person raycast shooter: one raycast level with enemies, projectiles, pickups, and an exit.
- [Survival](Templates/Survival/README.md) — top-down survival/crafting: world generation, harvesting, crafting, building, tech tree, stats, and raid enemies.
- [CardRoguelite](Templates/CardRoguelite/README.md) — deck-building card-battle roguelite: animated card fan, relic/enemy databases, and a run/battle loop.
- [Rts](Templates/Rts/README.md) — top-down RTS skirmish: selection/orders, building placement, production, crystal resources, waves, minimap, and fog.
- [IsoTactics](Templates/IsoTactics/README.md) — isometric turn-based tactics: grid cursor movement, move/attack/wait turns, range overlays, and fog of war.
