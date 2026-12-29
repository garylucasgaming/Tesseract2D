using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using YamlDotNet.Serialization;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Physical device family a binding listens on. Device knowledge lives in the
    /// runtime layer only; the editor never gets an engine-to-editor dependency.
    /// </summary>
    public enum InputDevice
    {
        Keyboard,
        Mouse,
        Gamepad,
    }

    /// <summary>Whether an action is consumed as an on/off button or a continuous -1..1 axis.</summary>
    public enum InputActionType
    {
        Button,
        Axis,
    }

    /// <summary>Mouse buttons usable in bindings; MonoGame ships no shared enum for these.</summary>
    public enum MouseButton
    {
        Left,
        Right,
        Middle,
    }

    /// <summary>
    /// Math helpers for analog axis values. Kept pure so tests verify the
    /// deadzone/invert/sensitivity contract without hardware state.
    /// </summary>
    public static class InputAxisMath
    {
        /// <summary>
        /// Rescales an analog value into the non-deadzone range: below the deadzone → 0,
        /// at full deflection → unchanged magnitude, linear in between. A zero deadzone
        /// passes the value through untouched.
        /// </summary>
        public static float ApplyDeadzone(float value, float deadzone)
        {
            if(deadzone <= 0f)
                return value;

            if(deadzone >= 1f)
                return 0f;

            var magnitude = Math.Abs(value);
            if(magnitude <= deadzone)
                return 0f;

            var rescaled = (magnitude - deadzone) / (1f - deadzone);
            return Math.Clamp(rescaled, 0f, 1f) * Math.Sign(value);
        }
    }

    /// <summary>
    /// Everything a binding evaluates against for one frame: the captured snapshot
    /// plus the per-frame mouse delta and the owning action's sensitivity scalar.
    /// </summary>
    public readonly struct InputBindingContext
    {
        public InputBindingContext(
            InputSnapshot snapshot,
            Vector2 mouseDelta,
            float sensitivity = 1f,
            int scrollDelta = 0)
        {
            Snapshot = snapshot;
            MouseDelta = mouseDelta;
            Sensitivity = sensitivity;
            ScrollDelta = scrollDelta;
        }

        public InputSnapshot Snapshot { get; }
        public Vector2 MouseDelta { get; }

        /// <summary>Per-frame mouse wheel change in MonoGame wheel units (positive = wheel up).</summary>
        public int ScrollDelta { get; }

        /// <summary>Per-action mouse-delta sensitivity; keyboard and gamepad sources ignore it.</summary>
        public float Sensitivity { get; }
    }

    /// <summary>
    /// One device-typed code inside an action: a keyboard key, a mouse button or
    /// delta axis, or a gamepad button/stick axis/trigger. Bindings are
    /// player-index-ready for a deferred multi-gamepad phase; <see cref="PlayerIndex"/>
    /// stays unused until then.
    /// </summary>
    public sealed class InputBinding
    {
        public const string MouseLeftCode = "Left";
        public const string MouseRightCode = "Right";
        public const string MouseMiddleCode = "Middle";
        public const string MouseDeltaXCode = "DeltaX";
        public const string MouseDeltaYCode = "DeltaY";
        public const string MouseWheelUpCode = "WheelUp";
        public const string MouseWheelDownCode = "WheelDown";
        public const string GamepadTriggerLeftCode = "TriggerLeft";
        public const string GamepadTriggerRightCode = "TriggerRight";

        public InputBinding() { }

        public InputBinding(
            InputDevice device,
            string code,
            float sign = 1f,
            IEnumerable<Keys>? modifiers = null)
        {
            Device = device;
            Code = code ?? string.Empty;
            Sign = sign == 0f ? 1f : sign;
            Modifiers = (modifiers ?? Enumerable.Empty<Keys>())
                .Where(key => key != Keys.None)
                .Distinct()
                .ToList();
        }

        public InputDevice Device { get; set; } = InputDevice.Keyboard;

        /// <summary>
        /// Device-specific code: a <see cref="Keys"/> name, a mouse button/delta code,
        /// a <see cref="Buttons"/> name, a stick axis ("Axis0".."Axis3") or a trigger code.
        /// </summary>
        public string Code { get; set; } = string.Empty;

        /// <summary>Direction for axis contributions (+1 default, -1 for the negative side).</summary>
        public float Sign { get; set; } = 1f;

        /// <summary>Required chord keys (keyboard bindings only, e.g. Ctrl for Ctrl+X).</summary>
        public List<Keys> Modifiers { get; set; } = new();

        /// <summary>Reserved for a future multi-gamepad phase; always player one for now.</summary>
        [YamlIgnore]
        public int PlayerIndex { get; set; }

        public static InputBinding Key(Keys key, params Keys[] modifiers) =>
            new(InputDevice.Keyboard, key.ToString(), 1f, modifiers);

        public static InputBinding SignedKey(Keys key, float sign) =>
            new(InputDevice.Keyboard, key.ToString(), sign);

        public static InputBinding Pad(Buttons button) =>
            new(InputDevice.Gamepad, button.ToString());

        public static InputBinding PadAxis(string code, float sign = 1f) =>
            new(InputDevice.Gamepad, code, sign);

        public static InputBinding Mouse(MouseButton button) =>
            new(InputDevice.Mouse, button.ToString());

        public static InputBinding MouseAxis(string code, float sign = 1f) =>
            new(InputDevice.Mouse, code, sign);

        /// <summary>Wheel-up edge binding: active on a frame whose scroll delta is positive.</summary>
        public static InputBinding MouseWheelUp() =>
            new(InputDevice.Mouse, MouseWheelUpCode);

        /// <summary>Wheel-down edge binding: active on a frame whose scroll delta is negative.</summary>
        public static InputBinding MouseWheelDown() =>
            new(InputDevice.Mouse, MouseWheelDownCode);

        /// <summary>Stick axis code; 0/1 = left stick X/Y, 2/3 = right stick X/Y.</summary>
        public static string GamepadStickAxis(int index) => $"Axis{index}";

        public bool IsAxisLike =>
            Code.StartsWith("Axis", StringComparison.OrdinalIgnoreCase) ||
            Code.StartsWith("Delta", StringComparison.OrdinalIgnoreCase) ||
            Code.StartsWith("Trigger", StringComparison.OrdinalIgnoreCase);

        public bool IsMouseDeltaAxis =>
            Device == InputDevice.Mouse &&
            Code.StartsWith("Delta", StringComparison.OrdinalIgnoreCase);

        public bool IsMouseWheel =>
            Device == InputDevice.Mouse &&
            (string.Equals(Code, MouseWheelUpCode, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Code, MouseWheelDownCode, StringComparison.OrdinalIgnoreCase));

        public Keys KeyboardKey =>
            Enum.TryParse(Code, ignoreCase: true, out Keys key) ? key : Keys.None;

        public Buttons GamepadButton =>
            // `(Buttons)0` = MonoGame `Buttons.None` (None == 0 there); KNI's Buttons has no
        // `None` member and value 0 is unassigned (DPadUp == 1<<0), so this is bit-identical.
        Enum.TryParse(Code, ignoreCase: true, out Buttons button) ? button : (Buttons)0;

        /// <summary>Compact machine-readable form, e.g. "Gamepad:Axis0+" or "Keyboard:LeftControl+X".</summary>
        public string ToCompactString()
        {
            var code = Code;

            if(Device == InputDevice.Keyboard && Modifiers.Count > 0)
            {
                code = string.Join("+", Modifiers) + "+" + code;
            }
            else if(IsAxisLike)
            {
                code += Sign < 0f ? "-" : "+";
            }
            else if(Sign < 0f)
            {
                code += "-";
            }

            return $"{Device}:{code}";
        }

        /// <summary>Parses a compact string produced by <see cref="ToCompactString"/>.</summary>
        public static bool TryParse(string? compact, out InputBinding binding)
        {
            binding = new InputBinding();
            if(string.IsNullOrWhiteSpace(compact))
                return false;

            var separator = compact.IndexOf(':');
            if(separator <= 0)
                return false;

            var deviceText = compact[..separator].Trim();
            var code = compact[(separator + 1)..].Trim();

            var sign = 1f;
            if(code.EndsWith("+", StringComparison.Ordinal))
            {
                code = code[..^1].Trim();
            }
            else if(code.EndsWith("-", StringComparison.Ordinal))
            {
                sign = -1f;
                code = code[..^1].Trim();
            }

            if(!TryParseDevice(deviceText, out var device) || code.Length == 0)
                return false;

            var modifiers = Enumerable.Empty<Keys>();
            if(device == InputDevice.Keyboard && code.Contains('+'))
            {
                var parts = code.Split('+');
                code = parts[^1].Trim();
                modifiers = parts[..^1]
                    .Select(part => Enum.TryParse(part.Trim(), ignoreCase: true, out Keys modifier) ? modifier : Keys.None)
                    .Where(modifier => modifier != Keys.None);
            }

            if(code.Length == 0)
                return false;

            binding = new InputBinding(device, code, sign, modifiers);
            return true;
        }

        /// <summary>
        /// Human-facing label, e.g. "Gamepad:Axis0+" → "Left Stick Right",
        /// "Keyboard:LeftControl+X" → "Ctrl + X", "Mouse:Left" → "Mouse Left".
        /// </summary>
        public string GetDisplayName()
        {
            switch(Device)
            {
                case InputDevice.Keyboard:
                    return KeyboardDisplayName();
                case InputDevice.Mouse:
                    return MouseDisplayName();
                default:
                    return GamepadDisplayName();
            }
        }

        /// <summary>Whether the binding is currently satisfied in a Button (on/off) sense.</summary>
        public bool IsDown(in InputBindingContext context)
        {
            var snapshot = context.Snapshot;
            switch(Device)
            {
                case InputDevice.Keyboard:
                    if(!ChordSatisfied(snapshot.KeyboardState))
                        return false;
                    return snapshot.KeyboardState.IsKeyDown(KeyboardKey);

                case InputDevice.Mouse:
                    if(IsMouseDeltaAxis)
                        return false;
                    return MouseButtonDown(context);

                default:
                    if(TryGetGamepadAxisValue(snapshot.GamePadState, out var value))
                        return Math.Abs(value) > AnalogButtonThreshold;
                    return snapshot.GamePadState.IsButtonDown(GamepadButton);
            }
        }

        /// <summary>
        /// One binding's contribution to its action's axis value. Deadzone applies
        /// only to analog gamepad sources; keyboard is digital and mouse deltas are
        /// relative, so both bypass it.
        /// </summary>
        public float GetAxisContribution(in InputBindingContext context, float deadzone)
        {
            var snapshot = context.Snapshot;
            switch(Device)
            {
                case InputDevice.Keyboard:
                    if(!ChordSatisfied(snapshot.KeyboardState))
                        return 0f;
                    return snapshot.KeyboardState.IsKeyDown(KeyboardKey) ? Sign : 0f;

                case InputDevice.Mouse:
                    if(IsMouseDeltaAxis)
                    {
                        var delta = string.Equals(Code, MouseDeltaYCode, StringComparison.OrdinalIgnoreCase)
                            ? context.MouseDelta.Y
                            : context.MouseDelta.X;
                        return delta * context.Sensitivity * Sign;
                    }
                    return MouseButtonDown(context) ? Sign : 0f;

                default:
                    if(TryGetGamepadAxisValue(snapshot.GamePadState, out var value))
                    {
                        value = InputAxisMath.ApplyDeadzone(value, deadzone);
                        return value * Sign;
                    }
                    return snapshot.GamePadState.IsButtonDown(GamepadButton) ? Sign : 0f;
            }
        }

        /// <summary>Raw stick axis/trigger value; false when the code is not an analog gamepad source.</summary>
        public bool TryGetGamepadAxisValue(GamePadState gamePad, out float value)
        {
            value = 0f;
            if(Device != InputDevice.Gamepad)
                return false;

            if(TryGetGamepadAxisIndex(Code, out var axisIndex))
            {
                value = axisIndex switch
                {
                    0 => gamePad.ThumbSticks.Left.X,
                    1 => gamePad.ThumbSticks.Left.Y,
                    2 => gamePad.ThumbSticks.Right.X,
                    _ => gamePad.ThumbSticks.Right.Y,
                };
                return true;
            }

            if(string.Equals(Code, GamepadTriggerLeftCode, StringComparison.OrdinalIgnoreCase))
            {
                value = gamePad.Triggers.Left;
                return true;
            }

            if(string.Equals(Code, GamepadTriggerRightCode, StringComparison.OrdinalIgnoreCase))
            {
                value = gamePad.Triggers.Right;
                return true;
            }

            return false;
        }

        private bool ChordSatisfied(KeyboardState keyboard)
        {
            for(var index = 0; index < Modifiers.Count; index++)
            {
                if(keyboard.IsKeyUp(Modifiers[index]))
                    return false;
            }

            return true;
        }

        private bool MouseButtonDown(in InputBindingContext context)
        {
            if(string.Equals(Code, MouseWheelUpCode, StringComparison.OrdinalIgnoreCase))
                return context.ScrollDelta > 0;

            if(string.Equals(Code, MouseWheelDownCode, StringComparison.OrdinalIgnoreCase))
                return context.ScrollDelta < 0;

            var snapshot = context.Snapshot;
            if(string.Equals(Code, MouseLeftCode, StringComparison.OrdinalIgnoreCase))
                return snapshot.LeftButtonDown;

            if(string.Equals(Code, MouseRightCode, StringComparison.OrdinalIgnoreCase))
                return snapshot.RightButtonDown;

            if(string.Equals(Code, MouseMiddleCode, StringComparison.OrdinalIgnoreCase))
                return snapshot.MiddleButtonDown;

            return false;
        }

        private static bool TryGetGamepadAxisIndex(string code, out int axisIndex)
        {
            axisIndex = -1;
            if(!code.StartsWith("Axis", StringComparison.OrdinalIgnoreCase))
                return false;

            if(!int.TryParse(code[4..], out axisIndex))
                return false;

            return axisIndex >= 0 && axisIndex <= 3;
        }

        private static bool TryParseDevice(string text, out InputDevice device)
        {
            switch(text.ToLowerInvariant())
            {
                case "keyboard":
                    device = InputDevice.Keyboard;
                    return true;
                case "mouse":
                    device = InputDevice.Mouse;
                    return true;
                case "gamepad":
                    device = InputDevice.Gamepad;
                    return true;
                default:
                    device = InputDevice.Keyboard;
                    return false;
            }
        }

        private string KeyboardDisplayName()
        {
            var parts = new List<string>();
            foreach(var modifier in Modifiers)
                parts.Add(GetModifierDisplayName(modifier));

            parts.Add(KeyboardKey.ToString());
            return string.Join(" + ", parts);
        }

        private string MouseDisplayName()
        {
            if(IsMouseDeltaAxis)
            {
                return string.Equals(Code, MouseDeltaYCode, StringComparison.OrdinalIgnoreCase)
                    ? "Mouse Delta Y"
                    : "Mouse Delta X";
            }

            if(string.Equals(Code, MouseWheelUpCode, StringComparison.OrdinalIgnoreCase))
                return "Mouse Wheel Up";

            if(string.Equals(Code, MouseWheelDownCode, StringComparison.OrdinalIgnoreCase))
                return "Mouse Wheel Down";

            if(string.Equals(Code, MouseLeftCode, StringComparison.OrdinalIgnoreCase))
                return "Mouse Left";

            if(string.Equals(Code, MouseRightCode, StringComparison.OrdinalIgnoreCase))
                return "Mouse Right";

            if(string.Equals(Code, MouseMiddleCode, StringComparison.OrdinalIgnoreCase))
                return "Mouse Middle";

            return $"Mouse {Code}";
        }

        private string GamepadDisplayName()
        {
            if(TryGetGamepadAxisIndex(Code, out var axisIndex))
            {
                var negative = Sign < 0f;
                return axisIndex switch
                {
                    0 => negative ? "Left Stick Left" : "Left Stick Right",
                    1 => negative ? "Left Stick Down" : "Left Stick Up",
                    2 => negative ? "Right Stick Left" : "Right Stick Right",
                    _ => negative ? "Right Stick Down" : "Right Stick Up",
                };
            }

            if(string.Equals(Code, GamepadTriggerLeftCode, StringComparison.OrdinalIgnoreCase))
                return "Left Trigger";

            if(string.Equals(Code, GamepadTriggerRightCode, StringComparison.OrdinalIgnoreCase))
                return "Right Trigger";

            return "Gamepad " + SplitButtonName(GamepadButton);
        }

        private static string GetModifierDisplayName(Keys key) => key switch
        {
            Keys.LeftControl or Keys.RightControl => "Ctrl",
            Keys.LeftShift or Keys.RightShift => "Shift",
            Keys.LeftAlt or Keys.RightAlt => "Alt",
            Keys.LeftWindows or Keys.RightWindows => "Win",
            _ => key.ToString(),
        };

        private static string SplitButtonName(Buttons button)
        {
            var name = button.ToString().Replace("DPad", "DPad ");
            var builder = new StringBuilder(name.Length + 4);
            for(var index = 0; index < name.Length; index++)
            {
                if(index > 0 && char.IsUpper(name[index]) && char.IsLower(name[index - 1]))
                    builder.Append(' ');
                builder.Append(name[index]);
            }

            return builder.ToString();
        }

        /// <summary>Analog deflection treated as "held" when a stick axis sits on a Button action.</summary>
        private const float AnalogButtonThreshold = 0.5f;
    }

    /// <summary>
    /// One named gameplay action and the device-typed bindings that drive it.
    /// Button bindings are OR-ed; Axis bindings sum their signed contributions.
    /// </summary>
    public sealed class InputActionBinding
    {
        public const float DefaultDeadzone = 0.2f;

        public InputActionBinding(string name)
            : this(name, InputActionType.Button, null) { }

        /// <summary>Legacy keyboard/gamepad-button constructor; kept for v1-style callers.</summary>
        public InputActionBinding(
            string name,
            IEnumerable<Keys>? keys = null,
            IEnumerable<Buttons>? buttons = null)
            : this(name, InputActionType.Button, ToLegacyBindings(keys, buttons)) { }

        public InputActionBinding(
            string name,
            InputActionType type,
            IEnumerable<InputBinding>? bindings,
            float deadzone = DefaultDeadzone,
            bool invert = false,
            float sensitivity = 1f)
        {
            Name = name ?? string.Empty;
            Type = type;
            Bindings = (bindings ?? Enumerable.Empty<InputBinding>())
                .Where(binding => binding is not null && !string.IsNullOrWhiteSpace(binding.Code))
                .ToArray();
            Deadzone = Math.Clamp(deadzone, 0f, 0.95f);
            Invert = invert;
            Sensitivity = sensitivity;

            // Legacy views over the typed bindings, for pre-device callers.
            Keys = Bindings
                .Where(binding => binding.Device == InputDevice.Keyboard)
                .Select(binding => binding.KeyboardKey)
                .Where(key => key != Microsoft.Xna.Framework.Input.Keys.None)
                .Distinct()
                .ToArray();
            Buttons = Bindings
                .Where(binding => binding.Device == InputDevice.Gamepad && !binding.IsAxisLike)
                .Select(binding => binding.GamepadButton)
                .Where(button => button != (Microsoft.Xna.Framework.Input.Buttons)0)
                .Distinct()
                .ToArray();
        }

        public string Name { get; }
        public InputActionType Type { get; }
        public IReadOnlyList<InputBinding> Bindings { get; }

        /// <summary>Deadzone applied to analog gamepad sources (0..0.95, rescaled past it).</summary>
        public float Deadzone { get; }

        /// <summary>Negates the action's final axis value.</summary>
        public bool Invert { get; }

        /// <summary>Scales mouse-delta contributions; keyboard and gamepad sources ignore it.</summary>
        public float Sensitivity { get; }

        /// <summary>Legacy view: keyboard codes across all bindings.</summary>
        public IReadOnlyList<Keys> Keys { get; }

        /// <summary>Legacy view: gamepad button codes across all bindings.</summary>
        public IReadOnlyList<Buttons> Buttons { get; }

        public static InputActionBinding Button(string name, params InputBinding[] bindings) =>
            new(name, InputActionType.Button, bindings);

        public static InputActionBinding Axis(string name, params InputBinding[] bindings) =>
            new(name, InputActionType.Axis, bindings);

        /// <summary>Same action with a different binding set; used when applying user overrides.</summary>
        public InputActionBinding WithBindings(IEnumerable<InputBinding> bindings) =>
            new(Name, Type, bindings, Deadzone, Invert, Sensitivity);

        public bool IsDown(KeyboardState keyboard, GamePadState gamePad)
        {
            return IsDown(new InputBindingContext(
                new InputSnapshot(Vector2.Zero, false, keyboard, gamePadState: gamePad),
                Vector2.Zero,
                Sensitivity));
        }

        public bool IsDown(in InputBindingContext context)
        {
            if(Type == InputActionType.Axis)
                return Math.Abs(EvaluateAxis(context, includeDeadzone: true)) > 0f;

            for(var index = 0; index < Bindings.Count; index++)
            {
                if(Bindings[index].IsDown(context))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Sums the signed contributions of every binding, applies the invert flag and
        /// clamps to -1..1. With <paramref name="includeDeadzone"/> the action's
        /// deadzone is applied to analog gamepad sources before summing.
        /// </summary>
        public float EvaluateAxis(in InputBindingContext context, bool includeDeadzone)
        {
            if(Type == InputActionType.Button)
                return IsDown(context) ? 1f : 0f;

            var deadzone = includeDeadzone ? Deadzone : 0f;
            var value = 0f;
            for(var index = 0; index < Bindings.Count; index++)
                value += Bindings[index].GetAxisContribution(context, deadzone);

            if(Invert)
                value = -value;

            return Math.Clamp(value, -1f, 1f);
        }

        private static IEnumerable<InputBinding> ToLegacyBindings(
            IEnumerable<Keys>? keys,
            IEnumerable<Buttons>? buttons)
        {
            foreach(var key in keys ?? Enumerable.Empty<Keys>())
            {
                if(key != Microsoft.Xna.Framework.Input.Keys.None)
                    yield return InputBinding.Key(key);
            }

            foreach(var button in buttons ?? Enumerable.Empty<Buttons>())
            {
                if(button != (Microsoft.Xna.Framework.Input.Buttons)0)
                    yield return InputBinding.Pad(button);
            }
        }
    }

    /// <summary>
    /// Engine-owned action map loaded from <c>Content/GameplayInput.inputactions</c>.
    /// Lookup is case-insensitive; duplicate names keep the last binding.
    /// </summary>
    public sealed class InputActionMap
    {
        private readonly Dictionary<string, InputActionBinding> _byName;

        public InputActionMap(IEnumerable<InputActionBinding>? actions = null)
        {
            _byName = new Dictionary<string, InputActionBinding>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();

            foreach(var action in actions ?? Enumerable.Empty<InputActionBinding>())
            {
                if(action is null || string.IsNullOrWhiteSpace(action.Name))
                    continue;

                if(!_byName.ContainsKey(action.Name))
                    order.Add(action.Name);

                // Duplicate names keep the last binding, matching TryGet.
                _byName[action.Name] = action;
            }

            Actions = order.Select(name => _byName[name]).ToArray();
        }

        public IReadOnlyList<InputActionBinding> Actions { get; }

        public bool TryGet(string actionName, out InputActionBinding binding)
        {
            if(string.IsNullOrWhiteSpace(actionName))
            {
                binding = null!;
                return false;
            }

            return _byName.TryGetValue(actionName, out binding!);
        }
    }
}
