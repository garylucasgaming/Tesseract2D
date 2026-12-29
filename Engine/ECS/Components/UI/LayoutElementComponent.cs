using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Layout foundation: optional per-child sizing overrides consumed by
    /// <see cref="Engine.Core.ECS.Systems.UILayoutSystem"/> for Stack, Flow
    /// and Grid layouts. Every property defaults to "unauthored" (Min/Preferred
    /// = <see cref="Unset"/> (-1), Flexible = 0), so adding the component with
    /// no values authored leaves the child's Transform size and the legacy
    /// layout output unchanged.
    ///
    /// Sizes are expressed in the same effective layout units the existing
    /// layout system measures with (transform Size * Scale): preferred is the
    /// natural size, min is the lower bound, and flexible distributes leftover
    /// space along the layout's main axis (or fills a Grid cell on that axis).
    /// </summary>
    public class LayoutElementComponent : GameComponent
    {
        /// <summary>Sentinel for "not authored, fall back to the child's current Transform size".</summary>
        public const float Unset = -1f;

        private float _minWidth = Unset;
        private float _minHeight = Unset;
        private float _preferredWidth = Unset;
        private float _preferredHeight = Unset;
        private float _flexibleWidth = 0f;
        private float _flexibleHeight = 0f;
        private bool _ignoreLayout = false;

        /// <summary>Minimum width; negative = unauthored.</summary>
        public float MinWidth
        {
            get => _minWidth;
            set => _minWidth = value;
        }

        /// <summary>Minimum height; negative = unauthored.</summary>
        public float MinHeight
        {
            get => _minHeight;
            set => _minHeight = value;
        }

        /// <summary>Preferred width; negative = unauthored (use current Transform width).</summary>
        public float PreferredWidth
        {
            get => _preferredWidth;
            set => _preferredWidth = value;
        }

        /// <summary>Preferred height; negative = unauthored (use current Transform height).</summary>
        public float PreferredHeight
        {
            get => _preferredHeight;
            set => _preferredHeight = value;
        }

        /// <summary>Relative share of leftover main-axis space; 0 = fixed size.</summary>
        public float FlexibleWidth
        {
            get => _flexibleWidth;
            set => _flexibleWidth = value;
        }

        /// <summary>Relative share of leftover main-axis space; 0 = fixed size.</summary>
        public float FlexibleHeight
        {
            get => _flexibleHeight;
            set => _flexibleHeight = value;
        }

        /// <summary>When true, layout groups skip positioning/sizing this child.</summary>
        public bool IgnoreLayout
        {
            get => _ignoreLayout;
            set => _ignoreLayout = value;
        }
    }
}
