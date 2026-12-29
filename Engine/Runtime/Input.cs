using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    /// <summary>Raw analog gamepad sources addressable without the action map.</summary>
    public enum GamepadAxis
    {
        LeftStickX,
        LeftStickY,
        RightStickX,
        RightStickY,
        TriggerLeft,
        TriggerRight,
    }

    /// <summary>
    /// Static gameplay-input façade over the active session's <see cref="InputManager"/>.
    /// The session registers its manager on create and unregisters it on dispose, so
    /// gameplay code can query input without a session reference. With no session
    /// registered every query returns false/zero and modal calls are no-ops, which
    /// keeps editor and design-time callers safe.
    /// <para>
    /// Hosts that drive an <see cref="InputManager"/> instance directly (tests, custom
    /// loops) can keep using the instance path; registration is only about which
    /// manager the static façade targets.
    /// </para>
    /// </summary>
    public static class Input
    {
        private static InputManager? _manager;

        /// <summary>The manager registered by the active session, or null.</summary>
        public static InputManager? Current => _manager;

        /// <summary>Points the façade at a session's manager; the last registration wins.</summary>
        public static void Register(InputManager manager) => _manager = manager;

        /// <summary>
        /// Removes a registration. Only succeeds when <paramref name="manager"/> is the
        /// registered one, so a disposed stale session cannot drop a newer session.
        /// </summary>
        public static bool Unregister(InputManager manager)
        {
            if(!ReferenceEquals(_manager, manager))
                return false;

            _manager = null;
            return true;
        }

        /// <summary>Drops whatever is registered; intended for test setup.</summary>
        public static void ClearRegistration() => _manager = null;

        // --- Actions ------------------------------------------------------------

        public static bool IsDown(string actionName) => _manager?.IsActionDown(actionName) ?? false;

        public static bool WasPressed(string actionName) => _manager?.WasActionPressed(actionName) ?? false;

        public static bool WasReleased(string actionName) => _manager?.WasActionReleased(actionName) ?? false;

        /// <summary>Axis value for an Axis action with its deadzone applied.</summary>
        public static float GetAxis(string actionName) => _manager?.GetActionAxis(actionName) ?? 0f;

        /// <summary>Axis value without the deadzone rescale.</summary>
        public static float GetAxisRaw(string actionName) => _manager?.GetActionAxisRaw(actionName) ?? 0f;

        // --- Raw keyboard ---------------------------------------------------------

        public static bool IsDown(Keys key) => _manager?.IsKeyDown(key) ?? false;

        public static bool WasPressed(Keys key) => _manager?.WasKeyPressed(key) ?? false;

        public static bool WasReleased(Keys key) => _manager?.WasKeyReleased(key) ?? false;

        // --- Raw mouse ----------------------------------------------------------

        public static bool IsDown(MouseButton button) => _manager?.IsMouseDown(button) ?? false;

        public static bool WasPressed(MouseButton button) => _manager?.WasMousePressed(button) ?? false;

        public static bool WasReleased(MouseButton button) => _manager?.WasMouseReleased(button) ?? false;

        /// <summary>
        /// Scroll-wheel change this frame in MonoGame wheel units (positive = wheel
        /// up, negative = wheel down; one notch is typically 120). Resets each
        /// frame with the input snapshot; zero when no session is registered, the
        /// window is unfocused, or the wheel did not move.
        /// </summary>
        public static int ScrollDelta => _manager?.ScrollWheelDelta ?? 0;

        // --- UI pointer capture ---------------------------------------------------

        /// <summary>
        /// True when this frame's pointer press edge landed inside an interactive
        /// UI element (<c>UIInputSystem</c> hit-test) and was consumed by UI.
        /// World/gameplay click consumers must skip a consumed edge, so a click
        /// on UI never also reaches the world (doc 35 §2.5). Cleared every frame
        /// with the manager's snapshot update.
        /// </summary>
        public static bool WasPointerConsumedByUI(MouseButton button) =>
            _manager?.WasPointerConsumedByUI(button) ?? false;

        // --- Raw gamepad ----------------------------------------------------------

        public static bool IsDown(Buttons button) => _manager?.IsPadDown(button) ?? false;

        public static bool WasPressed(Buttons button) => _manager?.WasPadPressed(button) ?? false;

        public static bool WasReleased(Buttons button) => _manager?.WasPadReleased(button) ?? false;

        /// <summary>Raw analog gamepad value (-1..1 sticks, 0..1 triggers).</summary>
        public static float GetGamepadAxis(GamepadAxis axis) => _manager?.GetGamepadAxis(axis) ?? 0f;

        // --- Shared device state ------------------------------------------------

        public static Vector2 MousePosition => _manager?.MousePosition ?? Vector2.Zero;

        /// <summary>Per-frame mouse movement in pixels; zero before the first capture.</summary>
        public static Vector2 MouseDelta => _manager?.MouseDelta ?? Vector2.Zero;

        /// <summary>Whether the host window had focus for the current frame; false with no session.</summary>
        public static bool HasFocus => _manager?.HasFocus ?? false;

        // --- Action contexts ------------------------------------------------------

        /// <summary>
        /// Pushes a named context over the live action map: only the listed actions
        /// stay enabled (case-insensitive). An empty list disables every gameplay
        /// action, e.g. while a menu owns the input. Nesting intersects.
        /// </summary>
        public static void PushContext(string contextName, params string[] enabledActions) =>
            _manager?.PushContext(contextName, enabledActions);

        /// <summary>Pops the most recent context; unbalanced pops are safe no-ops.</summary>
        public static void PopContext() => _manager?.PopContext();

        // --- Runtime rebinding ----------------------------------------------------

        /// <summary>
        /// Replaces an action's bindings live and persists the override to the
        /// session's rebind profile. False when no map is loaded or the action is
        /// unknown.
        /// </summary>
        public static bool RebindAction(string actionName, params InputBinding[] bindings) =>
            _manager?.RebindAction(actionName, bindings) ?? false;

        // --- Rumble ---------------------------------------------------------------

        private static PlayerIndex _rumblePlayer = PlayerIndex.One;
        private static DateTime _rumbleExpiresAt = DateTime.MinValue;

        /// <summary>
        /// Vibrates player one's gamepad for <paramref name="duration"/>; a zero or
        /// negative duration rumbles until <see cref="StopRumble"/>. Safe without a
        /// registered session (no-op when the device is absent).
        /// </summary>
        public static void Rumble(float leftMotor, float rightMotor, TimeSpan duration) =>
            Rumble(PlayerIndex.One, leftMotor, rightMotor, duration);

        /// <summary>Player-index overload; Alpha is single-gamepad so player one is the default.</summary>
        public static void Rumble(PlayerIndex playerIndex, float leftMotor, float rightMotor, TimeSpan duration)
        {
            leftMotor = Math.Clamp(leftMotor, 0f, 1f);
            rightMotor = Math.Clamp(rightMotor, 0f, 1f);
            if(!GamePad.SetVibration(playerIndex, leftMotor, rightMotor))
                return;

            _rumblePlayer = playerIndex;
            _rumbleExpiresAt = duration > TimeSpan.Zero
                ? DateTime.UtcNow + duration
                : DateTime.MaxValue;
        }

        /// <summary>Stops any rumble immediately.</summary>
        public static void StopRumble()
        {
            _rumbleExpiresAt = DateTime.MinValue;
            GamePad.SetVibration(_rumblePlayer, 0f, 0f);
        }

        /// <summary>
        /// Clears an expired timed rumble. Called by <c>SessionGlobals.UpdateInput</c>
        /// each frame; hosts without a session loop should call it themselves.
        /// </summary>
        public static void UpdateRumble()
        {
            if(_rumbleExpiresAt == DateTime.MaxValue || DateTime.UtcNow < _rumbleExpiresAt)
                return;

            _rumbleExpiresAt = DateTime.MinValue;
            GamePad.SetVibration(_rumblePlayer, 0f, 0f);
        }
    }
}
