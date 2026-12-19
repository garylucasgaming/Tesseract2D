using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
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
        // doc 35 sec. 3.2: the canvas's screen layout captured at drag start,
        // so the drag can map mouse deltas back to authored coordinates.
        private UICanvasScreenLayout _dragLayout;

        // doc 35 sec. 3.4: reusable per-canvas focus candidate list (element +
        // this frame's hit-test rect through the shared layout math). Cleared
        // per canvas; filled only while the canvas opts into focus navigation.
        private readonly List<UIFocusCandidate> _focusCandidates = new();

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
            // space captured at drag start), then resolve the release -- the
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

                // doc 35 sec. 3.2: one shared per-frame layout (reference
                // resolution scale, letterbox offset, safe-area rect) matching
                // the render pass exactly. In world/preview space this is the
                // identity mapping.
                var canvasLayout = UICanvasLayoutMath.ComputeLayout(canvas, _viewport, shouldActAsScreenSpace);

                // 1. Resolve mouse position: If it's acting as true screen space, use raw mouse pos. 
                // If it's in editor preview mode (stopped), it's rendering in world space, so we must use camera space!
                Vector2 mousePos = shouldActAsScreenSpace
                    ? rawMousePos
                    : _camera.ScreenToWorld(rawMousePos, _viewport);

                // doc 35 sec. 3.4: per-canvas focus state for this frame.
                bool focusNav = canvas.FocusNavigationEnabled;
                UIElementComponent? hoverFocusTarget = null;
                if(focusNav)
                    _focusCandidates.Clear();

                foreach(var uiComp in canvas.ChildElements)
                {
                    if(uiComp == null || uiComp.gameObject == null)
                        continue;

                    // doc 35 sec. 3.1: the shared visibility definition the
                    // render pass uses, folded with the enabled chain (own
                    // state + ancestor state), so an element hidden by an
                    // inactive parent -- or disabled itself or through its
                    // ancestry -- is not hit-tested.
                    bool isVisible = UIElementVisibility.IsInteractive(uiComp);

                    if(!isVisible)
                    {
                        // An element that just became hidden or disabled ends
                        // its interactive state instead of keeping stale
                        // hover/press flags (doc 35 sec. 3.1): no invisible
                        // element stays "hovered", and a press it can no
                        // longer own releases like the visible path does.
                        if(uiComp.isHovered)
                        {
                            uiComp.isHovered = false;
                            uiComp.HoverExit?.Invoke();
                        }

                        if(uiComp.isClicked && !isLeftDown)
                        {
                            uiComp.isClicked = false;
                            uiComp.Released?.Invoke();
                        }
                        else
                        {
                            uiComp.isClicked = false;
                        }

                        // Buttons rest their visuals when hidden or disabled,
                        // so a button that just lost hover/press (or got
                        // disabled) never keeps a stale hover/pressed look.
                        if(uiComp is ButtonComponent hiddenButton)
                            hiddenButton.UpdateVisualState();
                        continue;
                    }

                    var transform = uiComp.gameObject.GetComponent<TransformComponent>();
                    if(transform == null)
                        continue;

                    // 2. Match the exact draw position calculation from UICanvasComponent
                    // (doc 35 sec. 3.2: routed through the same shared helper,
                    // so reference-resolution scaling and anchors cannot drift
                    // between the render and hit-test passes).
                    Vector2 drawPosition = UICanvasLayoutMath.GetElementDrawPosition(
                        uiComp, transform, shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, canvasLayout);

                    // doc 35 sec. 3.5: scroll-view content shifts by the same
                    // content offset the render pass applies, so hover/click
                    // hit-testing follows scrolled content.
                    var scrollOwner = UIScrollViewComponent.FindOwner(uiComp);
                    if(scrollOwner != null)
                        drawPosition -= UIScrollViewComponent.GetContentOffset(scrollOwner, canvasLayout);

                    // 3. Calculate bounding box accounting for Origin and Scale
                    // (plus the canvas layout scale).
                    UICanvasLayoutMath.GetElementRect(transform, drawPosition, canvasLayout, out var topLeft, out var size);

                    bool isInside = mousePos.X >= topLeft.X && mousePos.X <= topLeft.X + size.X &&
                                    mousePos.Y >= topLeft.Y && mousePos.Y <= topLeft.Y + size.Y;

                    // 4. Handle Hover State & Event
                    bool wasHovered = uiComp.isHovered;
                    uiComp.isHovered = isInside;

                    if(isInside && !wasHovered)
                    {
                        uiComp.Hovered?.Invoke();

                        // doc 35 sec. 3.4: mouse-to-focus sync — hovering a
                        // focusable element moves focus to it.
                        if(focusNav && UIFocusNavigation.IsFocusable(uiComp, uiComp.gameObject))
                            hoverFocusTarget = uiComp;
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

                        // UI pointer capture (doc 35 sec.2.5): the press edge
                        // landed inside an enabled canvas element, so it is
                        // UI-owned. World/gameplay click consumers query
                        // Input.WasPointerConsumedByUI and skip the consumed
                        // edge -- a click on UI must never also reach the world.
                        _inputManager.MarkPointerConsumedByUI(MouseButton.Left);

                        // doc 35 sec. 3.5: a click on a toggle flips its
                        // checked state (and fires Toggled once per change).
                        if(uiComp is UIToggleComponent clickedToggle)
                            clickedToggle.SetChecked(!clickedToggle.Checked);

                        // Drag start: press inside an element carrying an
                        // enabled UIDragDropComponent (and no drag is live --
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
                                _dragLayout = canvasLayout;
                                _grabOffset = mousePos - drawPosition;
                                drag.SetDragging(true);
                                drag.DragStarted?.Invoke();
                            }
                        }
                    }

                    // doc 35 sec. 3.5: slider dragging — while the pointer is
                    // down on the slider, the value follows the pointer along
                    // the fill axis (fires ValueChanged on actual changes).
                    if(uiComp is UISliderComponent slider && isInside && isLeftDown)
                        slider.ApplyPointer(mousePos, topLeft, size);

                    if(!isLeftDown && wasClicked)
                    {
                        uiComp.Released?.Invoke();
                    }

                    // doc 35 sec. 3.1: refresh the button's presentation now that
                    // this frame's hover/press flags are final.
                    if(uiComp is ButtonComponent visibleButton)
                        visibleButton.UpdateVisualState();

                    // doc 35 sec. 3.4: remember this frame's focusable
                    // candidates with their hit-test rects.
                    if(focusNav && UIFocusNavigation.IsFocusable(uiComp, uiComp.gameObject))
                        _focusCandidates.Add(new UIFocusCandidate { Element = uiComp, TopLeft = topLeft, Size = size });
                }

                // doc 35 sec. 3.5: mouse wheel scrolls the topmost-drawn scroll
                // view containing the pointer (wheel up = toward the content's
                // beginning, matching the OS convention).
                int wheelDelta = _inputManager.ScrollWheelDelta;
                if(wheelDelta != 0)
                {
                    for(var i = canvas.ChildElements.Count - 1; i >= 0; i--)
                    {
                        if(canvas.ChildElements[i] is not UIScrollViewComponent scrollView || !scrollView.isEnabled)
                            continue;

                        var scrollViewTransform = scrollView.gameObject?.GetComponent<TransformComponent>();
                        if(scrollViewTransform == null)
                            continue;

                        Vector2 scrollViewDrawPosition = UICanvasLayoutMath.GetElementDrawPosition(
                            scrollView, scrollViewTransform, shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, canvasLayout);

                        if(UICanvasLayoutMath.IsInsideRect(scrollViewTransform, scrollViewDrawPosition, canvasLayout, mousePos))
                        {
                            scrollView.ScrollBy(-wheelDelta * scrollView.WheelScrollAmount);
                            break;
                        }
                    }
                }

                // doc 35 sec. 3.4: focus navigation, Submit/Cancel and the
                // hover sync decision, per canvas (uses this frame's
                // candidate rects).
                if(focusNav)
                    UpdateCanvasFocus(canvas, hoverFocusTarget);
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
            // silently -- the editor preview must not keep moving (or resolve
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

                // doc 35 sec. 3.2: under an authored reference resolution the
                // drag writes transforms in authored canvas-local coordinates,
                // so the screen-space target is mapped back through the
                // layout captured at drag start (legacy: identity).
                if(_dragSpaceIsScreen)
                    drawPosition = UICanvasLayoutMath.ScreenToAuthored(drawPosition, _dragLayout);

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

                Vector2 drawPosition = UICanvasLayoutMath.GetElementDrawPosition(
                    candidate, candidateTransform,
                    _dragSpaceIsScreen ? _dragCanvasWorldPos : Vector2.Zero, _dragLayout);

                UICanvasLayoutMath.GetElementRect(candidateTransform, drawPosition, _dragLayout, out var topLeft, out var size);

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

        // --- doc 35 sec. 3.4: focus navigation ----------------------------------

        /// <summary>
        /// Per-canvas focus update: validates the current focus, applies the
        /// mouse-to-focus sync, then consumes navigation/Submit/Cancel edges
        /// through the EXISTING action-map facilities (an authored action with
        /// a <see cref="UIInputActions"/> name owns that input; otherwise the
        /// built-in keyboard/gamepad fallback applies).
        /// </summary>
        private void UpdateCanvasFocus(UICanvasComponent canvas, UIElementComponent? hoverFocusTarget)
        {
            // Focus cannot rest on an element the shared visibility definition
            // no longer calls interactive, or one that left this canvas
            // (hidden/disabled/removed/reparented).
            var focused = canvas.FocusedElement;
            if(focused != null && (!UIElementVisibility.IsInteractive(focused) || !BelongsToCanvas(focused, canvas)))
            {
                canvas.FocusedElement = null;
                focused = null;
            }

            // Mouse-to-focus sync (§3.4): hovering a focusable element moves
            // focus to it; clicking still works exactly as before.
            if(hoverFocusTarget != null && !ReferenceEquals(hoverFocusTarget, focused))
            {
                canvas.FocusedElement = hoverFocusTarget;
                focused = hoverFocusTarget;
            }

            var candidates = _focusCandidates;

            bool navUp = WasUIActionPressed(UIInputActions.NavigateUp, Keys.Up, Keys.None, Buttons.DPadUp);
            bool navDown = WasUIActionPressed(UIInputActions.NavigateDown, Keys.Down, Keys.None, Buttons.DPadDown);
            bool navLeft = WasUIActionPressed(UIInputActions.NavigateLeft, Keys.Left, Keys.None, Buttons.DPadLeft);
            bool navRight = WasUIActionPressed(UIInputActions.NavigateRight, Keys.Right, Keys.None, Buttons.DPadRight);
            bool tabPressed = _inputManager.WasKeyPressed(Keys.Tab);
            bool tabBackward = tabPressed &&
                (_inputManager.IsKeyDown(Keys.LeftShift) || _inputManager.IsKeyDown(Keys.RightShift));

            if(navUp || navDown || navLeft || navRight || tabPressed)
            {
                int currentIndex = UIFocusNavigation.IndexOf(candidates, focused);

                if(focused == null || currentIndex < 0)
                {
                    // First navigation edge enters focus at the first (or
                    // last, for Shift+Tab) focusable element in draw order.
                    if(candidates.Count > 0)
                        canvas.FocusedElement = candidates[UIFocusNavigation.PickOrdered(candidates, -1, !tabBackward)].Element;
                }
                else if(tabPressed)
                {
                    canvas.FocusedElement = candidates[UIFocusNavigation.PickOrdered(candidates, currentIndex, !tabBackward)].Element;
                }
                else
                {
                    var direction = navUp ? UIFocusDirection.Up
                        : navDown ? UIFocusDirection.Down
                        : navLeft ? UIFocusDirection.Left
                        : UIFocusDirection.Right;

                    // A focused slider consumes the directional edge along its
                    // own fill axis (§3.5): the arrows adjust its value.
                    if(focused is UISliderComponent slider && slider.TryConsumeDirection(direction))
                    {
                        // consumed by the slider
                    }
                    else
                    {
                        int? next = UIFocusNavigation.PickDirectional(direction, candidates, currentIndex);
                        if(next != null)
                            canvas.FocusedElement = candidates[next.Value].Element;
                    }
                }
            }

            // Submit (§3.4): activates the focused element through the same
            // events a click fires (buttons pulse Clicked now; Released fires
            // when the pulse frame closes via the regular hit-test pass).
            if(WasUIActionPressed(UIInputActions.Submit, Keys.Enter, Keys.Space, Buttons.A) &&
               canvas.FocusedElement is IUIFocusActivatable activatable)
            {
                activatable.ActivateByFocus();
            }

            // Cancel (§3.4): a cancelable event, once per press edge, while
            // this canvas has focus navigation enabled. Templates' existing
            // "Cancel" actions are adopted as-is.
            if(WasUIActionPressed(UIInputActions.Cancel, Keys.Escape, Keys.None, Buttons.B))
                canvas.Cancelled?.Invoke();
        }

        /// <summary>
        /// One UI input edge check: an authored action with
        /// <paramref name="actionName"/> fully owns the input; with no such
        /// action the keyboard/gamepad fallback applies.
        /// </summary>
        private bool WasUIActionPressed(string actionName, Keys fallbackKey, Keys fallbackKey2, Buttons fallbackPad)
        {
            if(_inputManager.ActionMap != null && _inputManager.ActionMap.TryGet(actionName, out _))
                return _inputManager.WasActionPressed(actionName);

            if(fallbackKey != Keys.None && _inputManager.WasKeyPressed(fallbackKey))
                return true;

            if(fallbackKey2 != Keys.None && _inputManager.WasKeyPressed(fallbackKey2))
                return true;

            return fallbackPad != Buttons.None && _inputManager.WasPadPressed(fallbackPad);
        }

        private static bool BelongsToCanvas(UIElementComponent element, UICanvasComponent canvas)
        {
            var node = element.gameObject?.Parent;
            while(node != null)
            {
                if(ReferenceEquals(node, canvas.gameObject))
                    return true;

                node = node.Parent;
            }

            return false;
        }
    }
}
