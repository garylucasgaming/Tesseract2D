namespace Editor.Backend.Input;

/// <summary>
/// One device-typed binding as it crosses the Photino bridge. Values are strings,
/// floats and string lists only: no <c>InputBinding</c>, <c>Keys</c>, <c>Buttons</c>,
/// or other engine type crosses the boundary
/// (<see cref="Editor.Backend.Input"/> converts on both sides). <see cref="Label"/>
/// mirrors the engine's <c>InputBinding.GetDisplayName</c> and <see cref="Compact"/>
/// its <c>ToCompactString</c> ("Gamepad:Axis0+", "Keyboard:LeftControl+X"), so the
/// webview never recomputes engine semantics.
/// </summary>
public sealed record InputBindingDto(
    string Device,
    string Code,
    float Sign,
    IReadOnlyList<string> Modifiers,
    string Label,
    string Compact);

/// <summary>
/// One named gameplay action from the engine's runtime map. <see cref="Type"/> is
/// "Button" or "Axis"; deadzone, invert and sensitivity are the per-action axis
/// properties the engine applies. No scope concept: there is exactly one action
/// map, <c>Content/GameplayInput.inputactions</c>.
/// </summary>
public sealed record InputActionDto(
    string Name,
    string Type,
    float Deadzone,
    bool Invert,
    float Sensitivity,
    IReadOnlyList<InputBindingDto> Bindings);

/// <summary>
/// A binding shared by more than one action. <see cref="InputActionConflictDto.Binding"/>
/// is the compact machine form ("Gamepad:Axis0+"); <see cref="Label"/> is its
/// display form; <see cref="Actions"/> lists every action that binds it.
/// </summary>
public sealed record InputActionConflictDto(string Binding, string Label, IReadOnlyList<string> Actions);

/// <summary>
/// Public list result for the runtime action map. The path is project-relative
/// with forward slashes; the on-disk format is the engine serializer's current
/// version (2) once the tool saves — legacy v1 files load unchanged and are
/// upgraded transparently on first edit.
/// </summary>
public sealed record InputActionListDto(
    string ConfigPath,
    IReadOnlyList<InputActionDto> Actions,
    IReadOnlyList<InputActionConflictDto> Conflicts);

/// <summary>
/// One user override entry: the action's authored bindings are replaced wholesale
/// by this set at runtime when the overrides profile is applied.
/// </summary>
public sealed record InputOverrideEntryDto(string Name, IReadOnlyList<InputBindingDto> Bindings);

/// <summary>
/// The user rebind profile at <c>Config/InputActionOverrides.yaml</c>.
/// <see cref="InputOverridesDto.Exists"/> is false when no profile file is present.
/// </summary>
public sealed record InputOverridesDto(
    string ProfilePath,
    bool Exists,
    IReadOnlyList<InputOverrideEntryDto> Actions);

/// <summary>
/// One-shot gamepad snapshot for the monitor tab and gamepad listen mode.
/// Buttons are the MonoGame <c>Buttons</c> names currently down; sticks and
/// triggers are raw -1..1 (sticks) / 0..1 (triggers) values.
/// </summary>
public sealed record InputGamepadStateDto(
    bool Connected,
    IReadOnlyList<string> Buttons,
    float LeftX,
    float LeftY,
    float RightX,
    float RightY,
    float TriggerLeft,
    float TriggerRight);

/// <summary>One action currently driven by the engine: buttons report 1/0, axes their -1..1 value.</summary>
public sealed record InputMonitorActionDto(string Name, float Value);

/// <summary>
/// Most interesting gamepad event since the last poll, used to resolve gamepad
/// listen mode (the webview cannot see gamepads). Null while the pad is idle.
/// </summary>
public sealed record InputActivityDto(string Device, string Code, float Sign, string Label);

/// <summary>Poll result for the monitor tab and gamepad listen mode.</summary>
public sealed record InputMonitorDto(
    InputGamepadStateDto Gamepad,
    IReadOnlyList<InputMonitorActionDto> PressedActions,
    InputActivityDto? Activity);
