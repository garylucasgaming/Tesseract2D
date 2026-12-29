using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components.UI
{

    public class ListBoxItemComponent : PanelComponent, IUIFocusable, IUIFocusActivatable, IUISelectableVisual
    {
        private bool _isSelected = false;
        private int _index = -1;
        private UISelectableComponent? _selectable;

        // Legacy selection highlight tint (byte-contract blue) expressed as a
        // multiplier over the item's base tint, applied through the shared
        // selectable layer when no UISelectableComponent is attached.
        private readonly UISelectableComponent _fallbackSelectable = new()
        {
            SelectedColor = new Vector3(51f / 255f, 102f / 255f, 204f / 255f)
        };

        /// <summary>
        /// Optional shared selectable visual layer (attached to the same
        /// GameObject) driving hover/pressed/disabled/selected visuals. When
        /// absent, selection keeps the legacy blue highlight tint through the
        /// same shared layer defaults.
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public UISelectableComponent? Selectable
        {
            get => _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            set => _selectable = value;
        }

        /// <summary>List-box items participate in focus navigation by default.</summary>
        public bool IsFocusable { get; set; } = true;

        /// <summary>Focus Submit activates selection through the same path as a pointer click.</summary>
        public void ActivateByFocus() => OnClick();

        [Browsable(false)]
        public LabelComponent? Label
        {
            get; set;
        }

        [Browsable(false)]
        public ListBoxComponent? ParentListBox { get; set; } = null;

        public event Action<ListBoxItemComponent>? ItemClicked;

        [Browsable(false)]
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                UpdateVisualState();
            }
        }

        public string Text
        {
            get => Label?.Text ?? string.Empty;
            set
            {
                if(Label != null)
                {
                    Label.Text = value;
                }
            }
        }

        public float TextSize
        {
            get => Label?.TextSize ?? 12;
            set
            {
                if(Label != null)
                {
                    Label.TextSize = value;
                }
            }
        }

        public int Index
        {
            get => _index;
            set => _index = value;
        }

        public object? DataContext { get; set; } = null;

        public override void OnEnabled()
        {
            base.OnEnabled();

            if(gameObject.HasComponent<LabelComponent>())
            {
                Label = gameObject.GetComponent<LabelComponent>();
            }
            else
            {
                Label = gameObject.AddComponent<LabelComponent>();
                
            }


            InitLabel();
            UpdateVisualState();
        }

        public void InitLabel()
        {
            if(Label != null)
            {
                Label.FontAssetPath = "defaultFont";
                Label.gameObject.GetComponent<TransformComponent>().Scale = new Vector2(1f, 1f);

            }
        }

        public void UpdateVisualState(float deltaTime = 0f)
        {
            var selectable = Selectable;
            if(selectable == null)
            {
                _fallbackSelectable.IsSelected = _isSelected;
                selectable = _fallbackSelectable;
            }
            else
            {
                selectable.IsSelected = _isSelected;
            }

            var sprite = Sprite ?? gameObject?.GetComponent<SpriteComponent>();
            selectable.Apply(sprite, isHovered, isClicked, !isEnabled || !IsActive, _isSelected, deltaTime);
        }

        public void RefreshSelectableVisual(float deltaTime) => UpdateVisualState(deltaTime);

        // Call this from your input/mouse interaction system when clicked
        public void OnClick()
        {
            ItemClicked?.Invoke(this);
            if(ParentListBox != null)
            {
                ParentListBox.SelectedIndex = Index;
            }
        }
    }

}
