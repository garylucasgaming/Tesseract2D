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

        public bool IsActive
        {
            get => _isActive;
            set => _isActive = value;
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
