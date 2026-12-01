using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    public class InputManager
    {
        private readonly IInputSource _source;
        private InputSnapshot _current;
        private InputSnapshot _previous;
        private readonly Dictionary<string, bool> _actionDown =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _actionsPressed =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _actionsReleased =
            new(StringComparer.OrdinalIgnoreCase);

        // Clean, decoupled events for services to subscribe to
        public event Action<Vector2>? OnMouseLeftDown;
        public event Action<Vector2>? OnMouseLeftUp;
        public event Action<Vector2, Vector2>? OnMouseMoved; // Pass (CurrentPos, Delta)

        public event Action<Keys> OnKeyPressDown;
        public event Action<Keys> OnKeyPressUp;
        public event Action<Keys> OnKeyHeld;

        public event Action<string>? OnActionPressed;
        public event Action<string>? OnActionReleased;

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
        public int ScrollWheelDelta => _current.ScrollWheelValue - _previous.ScrollWheelValue;
        public KeyboardState KeyboardState => _current.KeyboardState;
        public GamePadState PadState => _current.GamePadState;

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
            return ActionMap is not null &&
                ActionMap.TryGet(actionName, out var binding) &&
                binding.IsDown(_current.KeyboardState, _current.GamePadState);
        }

        public bool WasActionPressed(string actionName) => _actionsPressed.Contains(actionName);

        public bool WasActionReleased(string actionName) => _actionsReleased.Contains(actionName);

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
            _previous = _current;
            _current = _source.Capture();
            _actionsPressed.Clear();
            _actionsReleased.Clear();
            UpdateActionStates();
            RaiseMouseEvents();
            RaiseKeyboardEvents();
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
                var isDown = action.IsDown(_current.KeyboardState, _current.GamePadState);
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
                _actionDown[action.Name] =
                    action.IsDown(_current.KeyboardState, _current.GamePadState);
            }
        }
    }
}
