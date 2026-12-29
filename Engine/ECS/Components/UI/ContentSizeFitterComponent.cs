using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>How <see cref="ContentSizeFitterComponent"/> resolves one axis.</summary>
    public enum ContentSizeFitterMode
    {
        /// <summary>Leave the Transform size as authored (legacy behavior).</summary>
        Unconstrained,
        /// <summary>Size the element to its minimum size (falling back to preferred).</summary>
        MinSize,
        /// <summary>Size the element to its preferred size.</summary>
        PreferredSize
    }

    /// <summary>
    /// Layout foundation: sizes the owning element's Transform from its
    /// LayoutElement preferred/min values, or from a LabelComponent's measured
    /// text (via the loaded SpriteFont, when one is available). Both axes
    /// default to Unconstrained, so adding the component with no values
    /// authored is inert.
    ///
    /// Applied by <see cref="Engine.Core.ECS.Systems.UILayoutSystem"/>. Text is
    /// measured with SpriteFont.MeasureString only -- no TextMeshPro or dynamic
    /// font atlas assumptions; labels without a loaded font fall back to
    /// LayoutElement values / their current Transform size.
    /// </summary>
    public class ContentSizeFitterComponent : GameComponent
    {
        private ContentSizeFitterMode _horizontalFit = ContentSizeFitterMode.Unconstrained;
        private ContentSizeFitterMode _verticalFit = ContentSizeFitterMode.Unconstrained;

        /// <summary>How the element's width is fitted.</summary>
        public ContentSizeFitterMode HorizontalFit
        {
            get => _horizontalFit;
            set => _horizontalFit = value;
        }

        /// <summary>How the element's height is fitted.</summary>
        public ContentSizeFitterMode VerticalFit
        {
            get => _verticalFit;
            set => _verticalFit = value;
        }
    }
}
