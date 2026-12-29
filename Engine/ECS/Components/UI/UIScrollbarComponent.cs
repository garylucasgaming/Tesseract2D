using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>Axis(es) a <see cref="UIScrollbarComponent"/> draws its thumb on.</summary>
    public enum UIScrollbarOrientation
    {
        Vertical,
        Horizontal,
        Both
    }

    /// <summary>
    /// Optional serialized scrollbar configuration attached to the same
    /// GameObject as a <see cref="UIScrollViewComponent"/>. When present and
    /// enabled it overrides the scroll view's legacy scrollbar appearance and
    /// can enable the horizontal thumb (the scroll view must also opt into
    /// horizontal scrolling via <see cref="UIScrollViewComponent.HorizontalScrollEnabled"/>).
    /// Absent or disabled => the scroll view keeps its legacy scrollbar behavior.
    /// </summary>
    public class UIScrollbarComponent : GameComponent
    {
        /// <summary>Which scrollbar axis(es) this configuration shows. Default vertical (legacy).</summary>
        public UIScrollbarOrientation Orientation { get; set; } = UIScrollbarOrientation.Vertical;

        /// <summary>Thumb/track thickness in authored local units (clamped 1..64).</summary>
        public float Thickness { get; set; } = 4f;

        /// <summary>Minimum thumb length in screen pixels.</summary>
        public float MinThumbSize { get; set; } = 8f;

        /// <summary>Whether pressing the track/thumb starts a drag.</summary>
        public bool Draggable { get; set; } = true;

        /// <summary>Draw the full scrollbar track behind the thumb.</summary>
        public bool ShowTrack { get; set; }

        /// <summary>Thumb color (0-255 RGB).</summary>
        public Vector3 ThumbColor { get; set; } = new Vector3(255f, 255f, 255f);

        /// <summary>Track color (0-255 RGBA).</summary>
        public Vector4 TrackColor { get; set; } = new Vector4(255f, 255f, 255f, 96f);

        /// <summary>Global show/hide for the bars configured by this component.</summary>
        public bool ShowScrollbar { get; set; } = true;

        public bool ShowsVertical => Orientation is UIScrollbarOrientation.Vertical or UIScrollbarOrientation.Both;

        public bool ShowsHorizontal => Orientation is UIScrollbarOrientation.Horizontal or UIScrollbarOrientation.Both;
    }
}
