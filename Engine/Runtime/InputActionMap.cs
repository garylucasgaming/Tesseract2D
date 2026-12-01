using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// One named gameplay action and the keyboard/gamepad buttons that trigger it.
    /// Bindings are OR-ed: any listed key or pad button holds the action.
    /// </summary>
    public sealed class InputActionBinding
    {
        public InputActionBinding(
            string name,
            IEnumerable<Keys>? keys = null,
            IEnumerable<Buttons>? buttons = null)
        {
            Name = name ?? string.Empty;
            Keys = (keys ?? Enumerable.Empty<Keys>())
                .Where(key => key != Microsoft.Xna.Framework.Input.Keys.None)
                .Distinct()
                .ToArray();
            Buttons = (buttons ?? Enumerable.Empty<Buttons>())
                .Where(button => button != Microsoft.Xna.Framework.Input.Buttons.None)
                .Distinct()
                .ToArray();
        }

        public string Name { get; }
        public IReadOnlyList<Keys> Keys { get; }
        public IReadOnlyList<Buttons> Buttons { get; }

        public bool IsDown(KeyboardState keyboard, GamePadState gamePad)
        {
            for(var index = 0; index < Keys.Count; index++)
            {
                if(keyboard.IsKeyDown(Keys[index]))
                    return true;
            }

            for(var index = 0; index < Buttons.Count; index++)
            {
                if(gamePad.IsButtonDown(Buttons[index]))
                    return true;
            }

            return false;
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
