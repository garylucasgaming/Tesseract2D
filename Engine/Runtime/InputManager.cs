using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    public class InputManager
    {
        private readonly IInputSource _source;
        private InputSnapshot _current;
        private InputSnapshot _previous;
        private bool _hasSnapshot;
        private readonly Dictionary<string, bool> _actionDown =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _actionsPressed =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _actionsReleased =
            new(StringComparer.OrdinalIgnoreCase);

        // UI pointer capture (doc 35 §2.5): UIInputSystem marks a pointer press
        // edge it resolved over an enabled canvas element; world/gameplay click
        // consumers query WasPointerConsumedByUI and skip the consumed edge.
        // Update() clears this at the top of every frame — SessionGlobals
        // calls Update before the system loop — so the flag is always
        // frame-aligned and a disabled UIInputSystem never leaves a stale
        // consumed state behind.
        private readonly bool[] _uiConsumedPointer = new bool[3]; // MouseButton: Left/Right/Middle

        // Typed-text plumbing for text fields: hosts can queue OS text input
        // (e.g. MonoGame Window.TextInput), otherwise Update() synthesizes
        // characters from this frame's newly pressed printable keys. Cleared
        // each frame; the focused text field reads TypedText once.
        private readonly StringBuilder _pendingTextInput = new();
        private string _typedText = "";

        // Clean, decoupled events for services to subscribe to
        public event Action<Vector2>? OnMouseLeftDown;
        public event Action<Vector2>? OnMouseLeftUp;
        public event Action<Vector2, Vector2>? OnMouseMoved; // Pass (CurrentPos, Delta)

        public event Action<Keys> OnKeyPressDown;
        public event Action<Keys> OnKeyPressUp;
        public event Action<Keys> OnKeyHeld;

        public event Action<string>? OnActionPressed;
        public event Action<string>? OnActionReleased;

        /// <summary>
        /// Path of the per-project user rebind profile, set by the session when the
        /// action map is loaded. Null means rebinding still applies live but is not
        /// persisted (headless/rootless sessions).
        /// </summary>
        public string? OverridesProfilePath { get; set; }

        /// <summary>One pushed context: only the actions it lists stay enabled.</summary>
        private sealed class ContextFilter
        {
            public ContextFilter(string name, IEnumerable<string> enabledActions)
            {
                Name = name;
                Enabled = new HashSet<string>(enabledActions, StringComparer.OrdinalIgnoreCase);
            }

            public string Name { get; }
            public HashSet<string> Enabled { get; }
        }

        private readonly List<ContextFilter> _contexts = new();

        /// <summary>
        /// Pushes a named context that disables every action except
        /// <paramref name="enabledActions"/> (case-insensitive). An empty list
        /// disables all gameplay actions. Nesting intersects: an action must be
        /// enabled by every pushed context.
        /// </summary>
        public void PushContext(string contextName, params string[] enabledActions)
        {
            _contexts.Add(new ContextFilter(contextName, enabledActions ?? Array.Empty<string>()));
            OnContextsChanged();
        }

        /// <summary>
        /// Pops the most recent context. Popping with no pushed context is a safe
        /// no-op so unbalanced pop calls cannot throw.
        /// </summary>
        public void PopContext()
        {
            if(_contexts.Count == 0)
                return;

            _contexts.RemoveAt(_contexts.Count - 1);
            OnContextsChanged();
        }

        private void OnContextsChanged()
        {
            // A modal transition must not fire press/release edges: clear the edge
            // sets and re-baseline held state, mirroring the focus guard.
            _actionsPressed.Clear();
            _actionsReleased.Clear();
            RebaselineActions();
        }

        private bool IsActionEnabled(string actionName)
        {
            for(var index = 0; index < _contexts.Count; index++)
            {
                if(!_contexts[index].Enabled.Contains(actionName))
                    return false;
            }

            return true;
        }

        public InputManager(IInputSource? source = null)
        {
            _source = source ?? new MonoGameInputSource();
        }

        public InputSnapshot Current => _current;
        public InputSnapshot Previous => _previous;

        public Vector2 MousePosition => _current.MousePosition;
        public Vector2 PreviousMousePosition => _previous.MousePosition;
        public bool IsLeftButtonDown => _current.LeftButtonDown;
        public bool PreviousLeftButtonDown => _previous.LeftButtonDown;
        public bool IsRightButtonDown => _current.RightButtonDown;
        public bool IsMiddleButtonDown => _current.MiddleButtonDown;
        public int ScrollWheelValue => _current.ScrollWheelValue;

        /// <summary>
        /// Per-frame wheel change in MonoGame wheel units (positive = wheel up;
        /// one notch is typically 120). Zero before the first capture or while
        /// the window is unfocused.
        /// </summary>
        public int ScrollWheelDelta => _hasSnapshot && _current.HasFocus
            ? _current.ScrollWheelValue - _previous.ScrollWheelValue
            : 0;
        public KeyboardState KeyboardState => _current.KeyboardState;
        public GamePadState PadState => _current.GamePadState;

        /// <summary>Per-frame mouse movement in pixels; zeroed on the first frame and around focus changes.</summary>
        public Vector2 MouseDelta { get; private set; }

        /// <summary>Text typed this frame (queued OS text when present, else newly pressed printable keys).</summary>
        public string TypedText => _typedText;

        /// <summary>
        /// Queues OS/text-service characters for the next <see cref="Update"/>.
        /// Hosts may forward MonoGame's <c>Window.TextInput</c> payload here; when
        /// non-empty on a frame it replaces keyboard synthesis for that frame.
        /// </summary>
        public void QueueTextInput(string? text)
        {
            if(!string.IsNullOrEmpty(text))
                _pendingTextInput.Append(text);
        }

        /// <summary>Whether the host window reported input focus for the current frame.</summary>
        /// <remarks>
        /// A manager that has never captured a frame reports focused ("unknown",
        /// not "unfocused"): during an editor stop → host swap the new session is
        /// registered as the static <see cref="Input"/> façade target before its
        /// first capture, and a stale false here made scripts read a focus loss
        /// that never happened (Doomlike auto-pause leaked an input context onto
        /// the new session's manager).
        /// </remarks>
        public bool HasFocus => !_hasSnapshot || _current.HasFocus;

        /// <summary>
        /// Engine-owned gameplay actions. Null means no map was authored/loaded and
        /// every action query returns false.
        /// </summary>
        public InputActionMap? ActionMap { get; private set; }

        public void SetActionMap(InputActionMap? actionMap)
        {
            ActionMap = actionMap;
            _actionsPressed.Clear();
            _actionsReleased.Clear();
            RebaselineActions();
        }

        public bool IsActionDown(string actionName)
        {
            if(ActionMap is null || !_hasSnapshot || !_current.HasFocus)
                return false;

            if(!ActionMap.TryGet(actionName, out var action) || !IsActionEnabled(action.Name))
                return false;

            return action.IsDown(BuildContext(action));
        }

        public bool WasActionPressed(string actionName) => _actionsPressed.Contains(actionName);

        public bool WasActionReleased(string actionName) => _actionsReleased.Contains(actionName);

        /// <summary>
        /// Axis value for an Axis action with the action's deadzone applied to its
        /// analog gamepad sources; keyboard and mouse-delta sources bypass the
        /// deadzone. Button actions read 0/1.
        /// </summary>
        public float GetActionAxis(string actionName) => EvaluateActionAxis(actionName, includeDeadzone: true);

        /// <summary>Axis value without the deadzone rescale; sticks and triggers report raw deflection.</summary>
        public float GetActionAxisRaw(string actionName) => EvaluateActionAxis(actionName, includeDeadzone: false);

        private float EvaluateActionAxis(string actionName, bool includeDeadzone)
        {
            if(ActionMap is null || !_hasSnapshot || !_current.HasFocus)
                return 0f;

            if(!ActionMap.TryGet(actionName, out var action) || !IsActionEnabled(action.Name))
                return 0f;

            return action.EvaluateAxis(BuildContext(action), includeDeadzone);
        }

        private InputBindingContext BuildContext(InputActionBinding action) =>
            new(_current, MouseDelta, action.Sensitivity, ScrollWheelDelta);

        /// <summary>
        /// Re-baselines held actions at a play/stop boundary. The next capture then
        /// reports no new press for a key that was already held during the transition.
        /// </summary>
        public void FlushActions()
        {
            _actionsPressed.Clear();
            _actionsReleased.Clear();
            RebaselineActions();
        }

        public void Update()
        {
            // UI pointer capture is per-frame state: clear before any system
            // can mark (or query) this frame's press.
            Array.Clear(_uiConsumedPointer);

            _hasPrevious = _hasSnapshot;
            _previous = _current;
            _current = _source.Capture();
            _actionsPressed.Clear();
            _actionsReleased.Clear();

            if(!_hasSnapshot)
            {
                // First capture: no previous frame, so no delta and no spurious edges.
                _hasSnapshot = true;
                MouseDelta = Vector2.Zero;
                UpdateActionStates();
            }
            else if(!_current.HasFocus)
            {
                // Focus-loss guard: the window cannot see real input while unfocused,
                // so drop every held/edge action state silently instead of firing
                // released events or leaving stale held bindings.
                MouseDelta = Vector2.Zero;
                ClearActionStates();
            }
            else if(!_previous.HasFocus)
            {
                // Focus regained this frame: re-baseline so a key held while unfocused
                // does not fire a fresh press edge.
                MouseDelta = Vector2.Zero;
                RebaselineActions();
            }
            else
            {
                MouseDelta = _current.MousePosition - _previous.MousePosition;
                UpdateActionStates();
            }

            UpdateTypedText();

            RaiseMouseEvents();
            RaiseKeyboardEvents();
        }

        private void UpdateTypedText()
        {
            string queued = _pendingTextInput.ToString();
            _pendingTextInput.Clear();

            if(!_current.HasFocus)
            {
                _typedText = "";
                return;
            }

            // Input sources may also deliver text directly in the snapshot (for
            // example browser paste events forwarded by the editor WebView).
            string fromSource = _current.TextInput;
            if(queued.Length > 0 || !string.IsNullOrEmpty(fromSource))
            {
                _typedText = queued + fromSource;
                return;
            }

            _typedText = SynthesizeTypedText();
        }

        private string SynthesizeTypedText()
        {
            if(!_hasSnapshot)
                return "";

            // Mirror WasKeyPressed's edge guard: a key held while unfocused or
            // across a focus-regain must not synthesize a fresh character.
            if(_hasPrevious && !_previous.HasFocus)
                return "";

            KeyboardState current = _current.KeyboardState;
            if(current.IsKeyDown(Keys.LeftControl) || current.IsKeyDown(Keys.RightControl) ||
               current.IsKeyDown(Keys.LeftAlt) || current.IsKeyDown(Keys.RightAlt))
                return "";

            bool shift = current.IsKeyDown(Keys.LeftShift) || current.IsKeyDown(Keys.RightShift);
            StringBuilder sb = new();

            foreach(var key in current.GetPressedKeys())
            {
                bool isNewPress = !_hasPrevious || _previous.KeyboardState.IsKeyUp(key);
                if(!isNewPress)
                    continue;

                char? typed = MapKeyToChar(key, shift);
                if(typed.HasValue)
                    sb.Append(typed.Value);
            }

            return sb.ToString();
        }

        private static char? MapKeyToChar(Keys key, bool shift)
        {
            if(key >= Keys.A && key <= Keys.Z)
            {
                char lower = (char)('a' + (key - Keys.A));
                return shift ? char.ToUpperInvariant(lower) : lower;
            }

            if(key >= Keys.D0 && key <= Keys.D9)
            {
                int digit = key - Keys.D0;
                const string shifted = ")!@#$%^&*(";
                return shift ? shifted[digit] : (char)('0' + digit);
            }

            if(key >= Keys.NumPad0 && key <= Keys.NumPad9)
                return (char)('0' + (key - Keys.NumPad0));

            return key switch
            {
                Keys.Space => ' ',
                Keys.OemPeriod => shift ? '>' : '.',
                Keys.OemComma => shift ? '<' : ',',
                Keys.OemMinus => shift ? '_' : '-',
                Keys.OemPlus => shift ? '+' : '=',
                Keys.OemQuestion => shift ? '?' : '/',
                Keys.OemSemicolon => shift ? ':' : ';',
                Keys.OemQuotes => shift ? '"' : '\'',
                Keys.OemOpenBrackets => shift ? '{' : '[',
                Keys.OemCloseBrackets => shift ? '}' : ']',
                Keys.OemPipe => shift ? '|' : '\\',
                Keys.OemTilde => shift ? '~' : '`',
                Keys.Decimal => '.',
                Keys.Add => '+',
                Keys.Subtract => '-',
                Keys.Multiply => '*',
                Keys.Divide => '/',
                _ => null,
            };
        }

        // Preserved for callers that update one device family directly.
        public void UpdateKeyboardState() => Update();

        public void UpdateMouseState() => Update();

        private void RaiseMouseEvents()
        {
            Vector2 currentPos = _current.MousePosition;
            Vector2 previousPos = _previous.MousePosition;

            if(_current.LeftButtonDown && !_previous.LeftButtonDown)
            {
                OnMouseLeftDown?.Invoke(currentPos);
            }

            if(!_current.LeftButtonDown && _previous.LeftButtonDown)
            {
                OnMouseLeftUp?.Invoke(currentPos);
            }

            if(currentPos != previousPos)
            {
                Vector2 delta = currentPos - previousPos;
                OnMouseMoved?.Invoke(currentPos, delta);
            }
        }

        private void RaiseKeyboardEvents()
        {
            KeyboardState current = _current.KeyboardState;
            KeyboardState previous = _previous.KeyboardState;

            foreach(var key in previous.GetPressedKeys())
            {
                if(current.IsKeyUp(key))
                {
                    OnKeyPressUp?.Invoke(key);
                }
            }

            foreach(var key in current.GetPressedKeys())
            {
                if(previous.IsKeyDown(key))
                {
                    OnKeyHeld?.Invoke(key);
                }
                else
                {
                    OnKeyPressDown?.Invoke(key);
                }
            }
        }

        private void UpdateActionStates()
        {
            if(ActionMap is null)
                return;

            foreach(var action in ActionMap.Actions)
            {
                // Modal contexts suppress edges silently for disabled actions; the
                // push/pop transition itself re-baselines instead.
                if(!IsActionEnabled(action.Name))
                    continue;

                var isDown = action.IsDown(BuildContext(action));
                _actionDown.TryGetValue(action.Name, out var wasDown);
                _actionDown[action.Name] = isDown;

                if(isDown && !wasDown)
                {
                    _actionsPressed.Add(action.Name);
                    OnActionPressed?.Invoke(action.Name);
                }
                else if(!isDown && wasDown)
                {
                    _actionsReleased.Add(action.Name);
                    OnActionReleased?.Invoke(action.Name);
                }
            }
        }

        private void RebaselineActions()
        {
            _actionDown.Clear();
            if(ActionMap is null)
                return;

            foreach(var action in ActionMap.Actions)
            {
                _actionDown[action.Name] = action.IsDown(BuildContext(action));
            }
        }

        private void ClearActionStates()
        {
            foreach(var name in _actionDown.Keys)
            {
                _actionDown[name] = false;
            }
        }

        // --- Raw device queries -------------------------------------------------
        //
        // The façade's raw overloads read these so they share the snapshot guard and
        // the focus guard with the action path. Edge queries require the previous
        // frame to have had focus (matching the re-baseline rule: a key held while
        // unfocused never fires a fresh press or a spurious release); the very first
        // capture has no previous frame, so it behaves like the action path and
        // reports fresh presses for keys already held.

        private bool _hasPrevious;

        public bool IsKeyDown(Keys key) =>
            _hasSnapshot && _current.HasFocus && _current.KeyboardState.IsKeyDown(key);

        public bool WasKeyPressed(Keys key) =>
            _hasSnapshot && _current.HasFocus && _current.KeyboardState.IsKeyDown(key) &&
            (!_hasPrevious || (_previous.HasFocus && _previous.KeyboardState.IsKeyUp(key)));

        public bool WasKeyReleased(Keys key) =>
            _hasSnapshot && _hasPrevious && _current.HasFocus && _previous.HasFocus &&
            _current.KeyboardState.IsKeyUp(key) && _previous.KeyboardState.IsKeyDown(key);

        public bool IsMouseDown(MouseButton button) => button switch
        {
            MouseButton.Left => _hasSnapshot && _current.HasFocus && _current.LeftButtonDown,
            MouseButton.Right => _hasSnapshot && _current.HasFocus && _current.RightButtonDown,
            MouseButton.Middle => _hasSnapshot && _current.HasFocus && _current.MiddleButtonDown,
            _ => false,
        };

        public bool WasMousePressed(MouseButton button) =>
            _hasSnapshot && _current.HasFocus && IsMouseDown(button) &&
            (!_hasPrevious || (_previous.HasFocus && !WasMouseDown(_previous, button)));

        public bool WasMouseReleased(MouseButton button) =>
            _hasSnapshot && _hasPrevious && _current.HasFocus && _previous.HasFocus &&
            !IsMouseDown(button) && WasMouseDown(_previous, button);

        // --- UI pointer capture (doc 35 §2.5) ------------------------------------
        // UIInputSystem marks a press edge resolved over an enabled canvas
        // element; world/gameplay click consumers must skip a consumed edge so
        // a click on UI never also reaches the world. State is cleared by
        // Update() each frame, so these are frame-aligned by construction.

        /// <summary>Flags this frame's <paramref name="button"/> press edge as consumed by UI hit-testing.</summary>
        public void MarkPointerConsumedByUI(MouseButton button)
        {
            var index = (int)button;
            if(index >= 0 && index < _uiConsumedPointer.Length)
                _uiConsumedPointer[index] = true;
        }

        /// <summary>True when UIInputSystem consumed this frame's <paramref name="button"/> press edge.</summary>
        public bool WasPointerConsumedByUI(MouseButton button)
        {
            var index = (int)button;
            return index >= 0 && index < _uiConsumedPointer.Length && _uiConsumedPointer[index];
        }

        private static bool WasMouseDown(in InputSnapshot snapshot, MouseButton button) => button switch
        {
            MouseButton.Left => snapshot.LeftButtonDown,
            MouseButton.Right => snapshot.RightButtonDown,
            MouseButton.Middle => snapshot.MiddleButtonDown,
            _ => false,
        };

        public bool IsPadDown(Buttons button) =>
            _hasSnapshot && _current.HasFocus && _current.GamePadState.IsButtonDown(button);

        public bool WasPadPressed(Buttons button) =>
            _hasSnapshot && _current.HasFocus && _current.GamePadState.IsButtonDown(button) &&
            (!_hasPrevious || (_previous.HasFocus && _previous.GamePadState.IsButtonUp(button)));

        public bool WasPadReleased(Buttons button) =>
            _hasSnapshot && _hasPrevious && _current.HasFocus && _previous.HasFocus &&
            _current.GamePadState.IsButtonUp(button) && _previous.GamePadState.IsButtonDown(button);

        /// <summary>Raw analog gamepad source; zero when unfocused or before the first capture.</summary>
        public float GetGamepadAxis(GamepadAxis axis)
        {
            if(!_hasSnapshot || !_current.HasFocus)
                return 0f;

            return axis switch
            {
                GamepadAxis.LeftStickX => _current.GamePadState.ThumbSticks.Left.X,
                GamepadAxis.LeftStickY => _current.GamePadState.ThumbSticks.Left.Y,
                GamepadAxis.RightStickX => _current.GamePadState.ThumbSticks.Right.X,
                GamepadAxis.RightStickY => _current.GamePadState.ThumbSticks.Right.Y,
                GamepadAxis.TriggerLeft => _current.GamePadState.Triggers.Left,
                GamepadAxis.TriggerRight => _current.GamePadState.Triggers.Right,
                _ => 0f,
            };
        }

        // --- Runtime rebinding --------------------------------------------------

        /// <summary>
        /// Replaces an action's bindings at runtime and persists the override to the
        /// session's rebind profile. Returns false when the map is not loaded or the
        /// action is unknown; persistence failures are logged, not thrown.
        /// </summary>
        public bool RebindAction(string actionName, IEnumerable<InputBinding> bindings)
        {
            if(ActionMap is null || !ActionMap.TryGet(actionName, out var action))
                return false;

            var replacement = action.WithBindings(bindings);
            var actions = new List<InputActionBinding>(ActionMap.Actions.Count);
            foreach(var existing in ActionMap.Actions)
            {
                actions.Add(string.Equals(existing.Name, action.Name, StringComparison.OrdinalIgnoreCase)
                    ? replacement
                    : existing);
            }

            // SetActionMap clears edge state and re-baselines, so a held button whose
            // binding changed does not fire spurious press/release events.
            SetActionMap(new InputActionMap(actions));
            PersistOverride(action.Name, replacement);
            return true;
        }

        private void PersistOverride(string actionName, InputActionBinding replacement)
        {
            var path = OverridesProfilePath;
            if(string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                var profile = InputActionOverrides.Load(path);
                var entry = profile.Actions.FirstOrDefault(overrideEntry =>
                    overrideEntry is not null &&
                    string.Equals(overrideEntry.Name, actionName, StringComparison.OrdinalIgnoreCase));
                if(entry is null)
                {
                    entry = new InputActionOverrideEntry { Name = actionName };
                    profile.Actions.Add(entry);
                }

                entry.Bindings = replacement.Bindings.ToList();
                InputActionOverrides.Save(profile, path);
            }
            catch(Exception exception)
            {
                Log.Error($"[Input] Failed to persist rebind for '{actionName}' to {path}: {exception.Message}");
            }
        }
    }
}
