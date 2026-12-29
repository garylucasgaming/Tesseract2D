using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components.UI
{
    public abstract class UIElementComponent : GameComponent
    {

        private bool _isActive = true;
        private UIAnchorMode _anchorMode = UIAnchorMode.None;
        private bool _raycastTarget = true;

        // Layout foundation: stretch anchored sizing. When an axis is
        // stretched the element's rect is pinned to both edges of its parent
        // rect (the canvas screen rect for top-level elements, or the nearest
        // UI parent element's resolved rect) inset by the matching margins.
        // Both flags default false and margins default 0, leaving the legacy
        // 9-point anchor pin / authored-size path bit-for-bit unchanged.
        private bool _stretchHorizontal = false;
        private bool _stretchVertical = false;
        private float _stretchMarginLeft = 0f;
        private float _stretchMarginRight = 0f;
        private float _stretchMarginTop = 0f;
        private float _stretchMarginBottom = 0f;

        public bool IsActive
        {
            get => _isActive;
            set => _isActive = value;
        }

        /// <summary>
        /// Whether this element participates in pointer hit-testing. Defaults
        /// to true; non-interactive presentation elements such as labels
        /// default to false so they never steal pointer input from controls
        /// drawn beneath them.
        /// </summary>
        public bool RaycastTarget
        {
            get => _raycastTarget;
            set => _raycastTarget = value;
        }

        /// <summary>
        /// doc 35 sec. 3.2: which point of the canvas's screen rect (safe-area
        /// rect when the owning canvas enables safe area) this element's pivot
        /// is pinned to. The authored position is then an offset from that
        /// point. <c>None</c> (default) keeps positions relative to the canvas
        /// top-left exactly as before, so existing scenes are unaffected.
        /// </summary>
        public UIAnchorMode AnchorMode
        {
            get => _anchorMode;
            set => _anchorMode = value;
        }

        /// <summary>Stretch the element horizontally between the parent rect's left and right edges.</summary>
        public bool StretchHorizontal
        {
            get => _stretchHorizontal;
            set => _stretchHorizontal = value;
        }

        /// <summary>Stretch the element vertically between the parent rect's top and bottom edges.</summary>
        public bool StretchVertical
        {
            get => _stretchVertical;
            set => _stretchVertical = value;
        }

        /// <summary>Left inset (authored canvas-local units) applied when <see cref="StretchHorizontal"/> is enabled.</summary>
        public float StretchMarginLeft
        {
            get => _stretchMarginLeft;
            set => _stretchMarginLeft = value;
        }

        /// <summary>Right inset (authored canvas-local units) applied when <see cref="StretchHorizontal"/> is enabled.</summary>
        public float StretchMarginRight
        {
            get => _stretchMarginRight;
            set => _stretchMarginRight = value;
        }

        /// <summary>Top inset (authored canvas-local units) applied when <see cref="StretchVertical"/> is enabled.</summary>
        public float StretchMarginTop
        {
            get => _stretchMarginTop;
            set => _stretchMarginTop = value;
        }

        /// <summary>Bottom inset (authored canvas-local units) applied when <see cref="StretchVertical"/> is enabled.</summary>
        public float StretchMarginBottom
        {
            get => _stretchMarginBottom;
            set => _stretchMarginBottom = value;
        }


        [Browsable(false)]
        public List<UIElementComponent> ChildElements = new List<UIElementComponent>();

        /// <summary>
        /// BF29: a load-time-affecting style change on this element (e.g. a
        /// label's font asset path) invalidates the owning canvas so its built
        /// sprite/font set refreshes on the next render. Pure draw-time state
        /// (text, colors, sizes) is read live by the render loop and must NOT
        /// bump the version, or per-frame label updates would rebuild every
        /// frame again.
        /// </summary>
        public void MarkOwnerCanvasDirty()
        {
            var ancestor = gameObject?.Parent;
            while(ancestor != null)
            {
                var canvas = ancestor.GetComponent<UICanvasComponent>();
                if(canvas != null)
                {
                    canvas.MarkHierarchyDirty();
                }
                ancestor = ancestor.Parent;
            }
        }


        [Browsable(false)]
        public virtual bool isHovered
        {
            get; set;
        }

        [Browsable(false)]
        public virtual bool isClicked
        {
            get; set;
        }


        public GameEvent? Hovered { get; set; } = new GameEvent();
        public GameEvent? HoverExit { get; set; } = new GameEvent();

        public GameEvent? Clicked { get; set; } = new GameEvent();
        public GameEvent? Released { get; set; } = new GameEvent();


    }
}
