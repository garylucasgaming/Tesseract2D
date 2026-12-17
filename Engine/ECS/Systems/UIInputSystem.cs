using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Systems
{
    public class UIInputSystem : GameSystem
    {


        private readonly InputManager _inputManager;
        private Camera2D _camera;
        private Viewport _viewport;
        private bool _previousLeftMouseButtonState;

        // Active drag state (UIDragDropComponent): the source element, the
        // canvas it lives in, the grab offset and the space mode captured at
        // drag start. Null while no drag is live.
        private UIDragDropComponent? _activeDrag;
        private UICanvasComponent? _dragCanvas;
        private Vector2 _dragCanvasWorldPos;
        private bool _dragSpaceIsScreen;
        private Vector2 _grabOffset;

        public override IComponentQuery RequiredComponents
        {
            get;set;
        }

        public UIInputSystem(InputManager im, Camera2D cam, Viewport view)
        {
            RequiredComponents = Query.Has<UICanvasComponent>();
            _inputManager = im;
            _camera = cam;
            _viewport = view;
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;

        }


        public void SetViewport(Viewport port)
        {
            _viewport = port;
        }


        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            Vector2 rawMousePos = _inputManager.MousePosition;
            bool isLeftDown = _inputManager.IsLeftButtonDown;
            bool isLeftPressedThisFrame = isLeftDown && !_previousLeftMouseButtonState;

            // Check if the game simulation is actively running
            bool isPlaying = ContextScene?.Context.PlayState ?? false;

            // Live drag first: move the source element with the mouse (in the
            // space captured at drag start), then resolve the release — the
            // moved transform is what this frame's hover/click pass sees.
            UpdateActiveDrag(rawMousePos, isLeftDown);

            foreach(var canvasGo in gameObjects)
            {
                var canvas = canvasGo.GetComponent<UICanvasComponent>();
                if(canvas == null || !canvas.IsActive)
                    continue;

                var canvasTransform = canvasGo.GetComponent<TransformComponent>();
                Vector2 canvasWorldPos = canvasTransform != null ? canvasTransform.WorldPosition : Vector2.Zero;

                // Determine if this canvas acts as true screen space or world/preview space right now
                bool shouldActAsScreenSpace = (canvas.Space == UISpace.Screen) && isPlaying;

                // 1. Resolve mouse position: If it's acting as true screen space, use raw mouse pos. 
                // If it's in editor preview mode (stopped), it's rendering in world space, so we must use camera space!
                Vector2 mousePos = shouldActAsScreenSpace
                    ? rawMousePos
                    : _camera.ScreenToWorld(rawMousePos, _viewport);

                foreach(var uiComp in canvas.ChildElements)
                {
                    if(uiComp == null || !uiComp.isEnabled || uiComp.gameObject == null)
                        continue;

                    var transform = uiComp.gameObject.GetComponent<TransformComponent>();
                    if(transform == null)
                        continue;

                    // 2. Match the exact draw position calculation from UICanvasComponent
                    Vector2 drawPosition = shouldActAsScreenSpace
                        ? transform.WorldPosition - canvasWorldPos
                        : transform.WorldPosition;

                    // 3. Calculate bounding box accounting for Origin and Scale
                    Vector2 topLeft = drawPosition - transform.OriginVector;
                    Vector2 size = new Vector2(transform.SizeX * transform.ScaleX, transform.SizeY * transform.ScaleY);

                    bool isInside = mousePos.X >= topLeft.X && mousePos.X <= topLeft.X + size.X &&
                                    mousePos.Y >= topLeft.Y && mousePos.Y <= topLeft.Y + size.Y;

                    // 4. Handle Hover State & Event
                    bool wasHovered = uiComp.isHovered;
                    uiComp.isHovered = isInside;

                    if(isInside && !wasHovered)
                    {
                        uiComp.Hovered?.Invoke();
                    }
                    else if(!isInside && wasHovered)
                    {
                        uiComp.HoverExit?.Invoke();
                    }

                    // 5. Handle Click State & Event
                    bool wasClicked = uiComp.isClicked;
                    uiComp.isClicked = isInside && isLeftDown;

                    if(isInside && isLeftPressedThisFrame)
                    {
                        uiComp.Clicked?.Invoke();

                        // Drag start: press inside an element carrying an
                        // enabled UIDragDropComponent (and no drag is live —
                        // one press edge starts at most one drag). Play-mode
                        // only: editor preview must never move authored UI
                        // transforms (the PathFollowerSystem play guard).
                        if(isPlaying && _activeDrag == null)
                        {
                            var drag = uiComp.gameObject.GetComponent<UIDragDropComponent>();
                            if(drag != null && drag.isEnabled)
                            {
                                _activeDrag = drag;
                                _dragCanvas = canvas;
                                _dragCanvasWorldPos = canvasWorldPos;
                                _dragSpaceIsScreen = shouldActAsScreenSpace;
                                _grabOffset = mousePos - drawPosition;
                                drag.SetDragging(true);
                                drag.DragStarted?.Invoke();
                            }
                        }
                    }

                    if(!isLeftDown && wasClicked)
                    {
                        uiComp.Released?.Invoke();
                    }
                }
            }

            _previousLeftMouseButtonState = isLeftDown;
        }

        /// <summary>
        /// Moves the live drag's element with the mouse and resolves the
        /// release: the drop target is the topmost-drawn sibling
        /// <see cref="UIDropTargetComponent"/> element whose rect contains the
        /// release point (<see cref="UICanvasComponent.ChildElements"/> order
        /// is draw order, so resolution iterates reversed). Fires
        /// <see cref="UIDragDropComponent.Dropped"/> on the source (with
        /// <see cref="UIDragDropComponent.LastDropTarget"/> set first) and
        /// <see cref="UIDropTargetComponent.ReceivedDrop"/> on the target.
        /// </summary>
        private void UpdateActiveDrag(Vector2 rawMousePos, bool isLeftDown)
        {
            if(_activeDrag == null)
                return;

            // Play-mode gate: a Play/Stop transition mid-drag ends it
            // silently — the editor preview must not keep moving (or resolve
            // a drop for) an authored UI transform.
            if(!(ContextScene?.Context.PlayState ?? false))
            {
                _activeDrag.SetDragging(false);
                _activeDrag = null;
                return;
            }

            var source = _activeDrag;
            var sourceGo = source.gameObject;
            if(_dragCanvas == null || sourceGo == null || !source.isEnabled)
            {
                // The canvas/source died mid-drag: end silently.
                source.SetDragging(false);
                _activeDrag = null;
                return;
            }

            Vector2 mousePos = _dragSpaceIsScreen
                ? rawMousePos
                : _camera.ScreenToWorld(rawMousePos, _viewport);

            var transform = sourceGo.GetComponent<TransformComponent>();
            if(transform != null)
            {
                Vector2 drawPosition = mousePos - _grabOffset;
                transform.WorldPosition = _dragSpaceIsScreen
                    ? drawPosition + _dragCanvasWorldPos
                    : drawPosition;
            }

            if(isLeftDown)
                return;

            // Release: hit-test the canvas's drop-target siblings with the
            // same origin/scale rect math as the hover/click pass. Iterated
            // REVERSED: ChildElements order is draw order (the canvas render
            // loop draws it front-to-back, UICanvasComponent.cs render pass),
            // so the topmost-drawn target wins when rects overlap.
            source.SetDragging(false);
            _activeDrag = null;

            GameObject? dropTarget = null;
            for(var i = _dragCanvas.ChildElements.Count - 1; i >= 0; i--)
            {
                var candidate = _dragCanvas.ChildElements[i];
                if(candidate == null || !candidate.isEnabled || candidate.gameObject == null
                   || candidate.gameObject == sourceGo)
                    continue;

                var dropComp = candidate.gameObject.GetComponent<UIDropTargetComponent>();
                if(dropComp == null || !dropComp.isEnabled)
                    continue;

                var candidateTransform = candidate.gameObject.GetComponent<TransformComponent>();
                if(candidateTransform == null)
                    continue;

                Vector2 drawPosition = _dragSpaceIsScreen
                    ? candidateTransform.WorldPosition - _dragCanvasWorldPos
                    : candidateTransform.WorldPosition;

                Vector2 topLeft = drawPosition - candidateTransform.OriginVector;
                Vector2 size = new Vector2(
                    candidateTransform.SizeX * candidateTransform.ScaleX,
                    candidateTransform.SizeY * candidateTransform.ScaleY);

                if(mousePos.X >= topLeft.X && mousePos.X <= topLeft.X + size.X &&
                   mousePos.Y >= topLeft.Y && mousePos.Y <= topLeft.Y + size.Y)
                {
                    dropTarget = candidate.gameObject;
                    break;
                }
            }

            source.SetDropTarget(dropTarget);
            source.Dropped?.Invoke();

            if(dropTarget != null)
            {
                var dropComp = dropTarget.GetComponent<UIDropTargetComponent>();
                if(dropComp != null)
                {
                    dropComp.SetDraggedElement(sourceGo);
                    dropComp.ReceivedDrop?.Invoke();
                }
            }
        }
    }
}
