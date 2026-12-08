# Runtime Input System — Implementation Plan

Plan for replacing the editor-only input tool's dead data flow with a full runtime input system: device-typed bindings, Button/Axis actions, a static `Input` code API, player controller components, and a reworked editor tool that edits the engine's actual runtime binding file.

Status: **Implemented (Phases 1–5).** Engine core model, runtime `Input` façade, player components, and the reworked editor tool have landed with test coverage; the manual play-pass checklist at the end of Phase 5 remains. See `docs/00-status-and-scope.md` for overall engine status.

---

## Locked decisions

- **Button + Axis** action types ship together (Axis gives the old-Unity `GetAxis` feel).
- **Editor hotkeys stay hardcoded** (`Editor/MGWindow/Services/EditorInputService.cs:159`) — the editor-hotkey story is explicitly out of scope for this plan.
- **Composite bindings included** — implemented as (a) *signed axis bindings* (A/D style negative/positive on an Axis action) and (b) *modifier chords* (Ctrl+X on keyboard bindings). No separate Unity-style 2D composite type; 2D movement = two Axis actions consumed together by the controller component.
- **Mouse delta** is an Axis source, with a per-action sensitivity scalar.
- **Full extras:** deadzones, axis inversion, focus-loss guard, binding display names, conflict warnings, action contexts, runtime rebinding **with persistence**, live **monitor tab** in the tool, gamepad **rumble**.
- **Deliberately deferred:** multi-gamepad / local co-op (the binding struct stays player-index-ready so a format break is avoided later), touch devices, key repeat.

---

## Current state (survey findings)

| Piece | Status | Location |
|---|---|---|
| `InputManager` — per-frame snapshot, edge events, action queries | Working | `Engine/Runtime/InputManager.cs:8` |
| `IInputSource` / `MonoGameInputSource` / `NullInputSource` | Working; one gamepad (Alpha contract) | `Engine/Runtime/IInputSource.cs:11` |
| `InputActionMap` / `InputActionBinding` — named actions → OR-ed Keys/Buttons | Working, keyboard + gamepad buttons only | `Engine/Runtime/InputActionMap.cs:12` |
| Runtime binding file `Content/GameplayInput.inputactions` (YAML), loaded by `SessionGlobals.UpdateInput()` | Working | `Engine/Runtime/SessionGlobals.cs:63`, `Engine/Serialization/GameplayInputActionMapSerializer.cs:29` |
| `InputActionComponent` (actionName + `OnPressed`/`OnReleased` GameEvents) + `InputActionSystem` | Working, play-mode only | `Engine/ECS/Components/InputActionComponent.cs:12`, `Engine/ECS/Systems/InputActionSystem.cs:13` |
| React "input-actions" tool + backend commands | **Edits a dead file** — `Content/InputActions.json` is consumed by nothing; engine reads the YAML instead | `Engine.Frontend/tools/builtins/input-actions/tool.json`, `Editor.Backend/Input/InputActionCommands.cs:30` |
| `GameEvent` (serialized target/method invoke, editor round-trips via inspector) | Working | `Engine/Runtime/GameEvent.cs:16` |

Key insight: there are two disconnected input files. The tool edits `Content/InputActions.json` (orphaned); the engine loads `Content/GameplayInput.inputactions`. This plan retires the orphan and repoints the tool at the engine's file.

---

## Phase 1 — Engine core model

Everything else sits on the binding model; this phase is the foundation.

- `Engine/Runtime/InputActionMap.cs`:
  - Add `InputDevice` enum (Keyboard / Mouse / Gamepad) to `InputActionBinding`.
  - Optional required-modifier set for keyboard chords.
  - Signed bindings (negative/positive) for Axis actions.
  - `InputActionType` enum (Button / Axis).
  - Per-action deadzone, invert flag, mouse-delta sensitivity.
  - Binding display-name helper (`"Gamepad:Axis0+"` → `"Left Stick Right"`).
- `Engine/Runtime/InputManager.cs` + `Engine/Runtime/IInputSource.cs`:
  - Mouse-button set in the snapshot (bindings can reference Mouse:Left/Right/Middle).
  - Mouse-delta capture per frame as an axis source.
  - Focus-loss guard: clear all pressed/edge states when the window loses focus.
  - Axis value computation (keyboard ± keys, stick axes/triggers, mouse delta).
- New `Engine/Runtime/InputActionOverrides.cs`: user rebind persistence — a profile file holding action → binding overrides, applied over the loaded map on start and after every `RebindAction`.
- `Engine/Serialization/GameplayInputActionMapSerializer.cs`: versioned YAML v2 (device / type / per-action properties), **backward-compatible load** of current files (assume Keyboard when no device tag).

Constraint: device enums and the binding model live in the runtime layer only — no `Engine.Core` → editor dependency.

## Phase 2 — Runtime API

- New static `Engine/Runtime/Input.cs`:
  - `IsDown / WasPressed / WasReleased / GetAxis / GetAxisRaw` by action name, plus raw device overloads.
  - `Rumble(...)` wrapping `GamePad.SetVibration`.
  - `PushContext / PopContext` for named action contexts (e.g. disable gameplay actions while a menu is open — a filter over the existing map).
  - `RebindAction(action, binding)` — runtime rebinding; writes through to `InputActionOverrides`.
- Session registers/unregisters its `InputManager` on create/dispose (`Engine/Runtime/SessionGlobals.cs:25`) so the static façade has a target. Instance path stays available for tests via `NullInputSource`.
- Keep `InputActionComponent` + `InputActionSystem` as the no-code GameEvent path; align its edge logic with the façade so both paths behave identically.

## Phase 3 — Player components

- `Engine/ECS/Components/CharacterControllerComponent.cs`: kinematic 2D mover (velocity, optional gravity) applied to `TransformComponent`. Collision behavior depends on what physics actually exists — verify at start of phase (`Engine.Gameplay` is a stub); Alpha ships transform-based movement regardless.
- `Engine/ECS/Components/PlayerControllerComponent.cs`: binds `HorizontalAction` / `VerticalAction` Axis actions + Button actions to movement and GameEvents; deadzone and normalization handled here.
- Register a `FrameUpdate` system in `Engine/ECS/Managers/SystemsManager.cs` following the `InputActionSystem` pattern (`:68`).

## Phase 4 — Editor tool

- **Backend** (`Editor.Backend/Input/`): new/updated commands reading and writing `Content/GameplayInput.inputactions` through the serializer — list / add / remove / rename actions, set action type, add/remove bindings (structured DTO: device + code + modifiers + sign + deadzone), read/clear user overrides. A poll command backs gamepad listen mode. DTOs only across the Photino bridge (boundary rule, `docs/08-react-editor-boundary.md`).
- **Frontend** (`Engine.Frontend/frontend/src/components/InputActionsTool.jsx` + `tools/builtins/input-actions/tool.json`):
  - Unity-style action list: type dropdown, add / remove / duplicate.
  - Device-grouped binding chips with per-binding property fields (deadzone, invert, sensitivity).
  - **Listen mode:** keyboard + mouse captured via JS `keydown`/`mousedown` in the webview, sent over the existing bridge; gamepad listening via backend poll while listen mode is active.
  - Conflict warnings when two actions share a binding.
  - **Monitor tab:** live device state and which actions are pressed (reuses the same DTO plumbing).
- Retire the dead `Content/InputActions.json` flow and the Editor/Gameplay scope concept from the DTO (`Editor.Backend/Input/InputActionDto.cs`).

## Phase 5 — Verification

- `Engine.Tests`: binding matching per device, chords, signed axes, deadzone/invert/sensitivity math, focus-loss clearing, contexts, override apply + rebind persistence, YAML v2 round-trip and legacy-format load, static façade via `NullInputSource`.
- Serialization check with the `t2d-serialization-verify` workflow on a **scratch copy** of the test project (backup rule), since this changes a YAML format.
- Manual pass: bind actions in the tool → listen mode → play mode → GameEvents fire, controller moves, monitor reflects state, rebind persists across restart.

---

## Session / workflow notes

- Phase order matters: 1 → 2 → 3 → 4. Phases 3 and 4 can run in parallel once 1–2 land.
- Start a fresh implementation session per phase (or per phase pair) to stay under the context ceiling; this plan doc is the handoff artifact.
- Doc sync (`t2d-doc-sync`) and reviews (`t2d-reviewer`) are opt-in — run only when requested.
