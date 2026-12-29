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

        // Active window title-bar drag state (UIWindowComponent). Separate from
        // drag-and-drop so moving a window never resolves drop targets.
        private UIWindowComponent? _activeWindowDrag;
        private UICanvasComponent? _windowDragCanvas;
        private Vector2 _windowDragCanvasWorldPos;
        private bool _windowDragSpaceIsScreen;
        private Vector2 _windowDragGrabOffset;
        private UICanvasScreenLayout _windowDragLayout;

        // doc 35 sec. 3.4: reusable per-canvas focus candidate list (element +
        // this frame's hit-test rect through the shared layout math). Cleared
        // per canvas; filled only while the canvas opts into focus navigation.
        private readonly List<UIFocusCandidate> _focusCandidates = new();

        // Pointer capture: the element whose press started the current pointer
        // down, if any. It stays the press target until the button is released
        // even when the pointer leaves its rect, so Released is reliable.
        private UIElementComponent? _capturedElement;

        // Focused text fields get first crack at typed text; only the first
        // focused field on this frame receives it (per-canvas focus is
        // independent, but typed characters are a single stream).
        private bool _typedTextConsumedThisFrame;

        // Per-frame canvas snapshot (layout, pointer position in the canvas's
        // hit-test space) reused by the topmost-hit pass and the state pass.
        private struct CanvasFrame
        {
            public UICanvasComponent Canvas;
            public bool ScreenSpace;
            public UICanvasScreenLayout Layout;
            public Vector2 MousePos;
            public Vector2 CanvasWorldPos;
        }

        private readonly List<CanvasFrame> _canvasFrames = new();
        private readonly List<(GameObject Go, UICanvasComponent Canvas)> _sortedCanvases = new();
        private readonly HashSet<UIScrollViewComponent> _physicsScrollViews = new();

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
            _typedTextConsumedThisFrame = false;

            // Check if the game simulation is actively running
            bool isPlaying = ContextScene?.Context.PlayState ?? false;

            // Live drag first: move the source element with the mouse (in the
            // space captured at drag start), then resolve the release -- the
            // moved transform is what this frame's hover/click pass sees.
            UpdateActiveDrag(rawMousePos, isLeftDown);
            UpdateActiveWindowDrag(rawMousePos, isLeftDown);

            // Build this frame's active-canvas snapshots in deterministic draw
            // order (world space drawn before screen space, SortOrder ascending,
            // stable identity tie-break).
            _sortedCanvases.Clear();
            foreach(var canvasGo in gameObjects)
            {
                if(canvasGo == null)
                    continue;

                var canvas = canvasGo.GetComponent<UICanvasComponent>();
                if(canvas == null || !canvas.IsActive)
                    continue;

                _sortedCanvases.Add((canvasGo, canvas));
            }

            _sortedCanvases.Sort((a, b) =>
            {
                int spaceA = a.Canvas.Space == UISpace.World ? 0 : 1;
                int spaceB = b.Canvas.Space == UISpace.World ? 0 : 1;
                int cmp = spaceA.CompareTo(spaceB);
                if(cmp != 0)
                    return cmp;

                cmp = a.Canvas.SortOrder.CompareTo(b.Canvas.SortOrder);
                if(cmp != 0)
                    return cmp;

                cmp = a.Go.Id.CompareTo(b.Go.Id);
                if(cmp != 0)
                    return cmp;

                return string.CompareOrdinal(a.Go.Name, b.Go.Name);
            });

            _canvasFrames.Clear();
            foreach(var (canvasGo, canvas) in _sortedCanvases)
            {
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

                _canvasFrames.Add(new CanvasFrame
                {
                    Canvas = canvas,
                    ScreenSpace = shouldActAsScreenSpace,
                    Layout = canvasLayout,
                    MousePos = mousePos,
                    CanvasWorldPos = canvasWorldPos
                });
            }

            // Opt-in scroll physics advances once per frame before hit-testing
            // and rendering, so scrolled content and pointer geometry agree.
            AdvanceScrollPhysics(deltaTime);

            // A fresh press edge starts a new pointer ownership cycle.
            if(isLeftPressedThisFrame)
                _capturedElement = null;

            // Open modal window: the topmost-drawn visible modal owns pointer
            // input for the frame. Null when no modal window is authored, which
            // keeps the legacy topmost-only path byte-for-byte unchanged.
            UIWindowComponent? modalWindow = null;
            UICanvasComponent? modalCanvas = null;
            for(int frameIndex = _canvasFrames.Count - 1; frameIndex >= 0 && modalWindow == null; frameIndex--)
            {
                var frame = _canvasFrames[frameIndex];
                var children = frame.Canvas.ChildElements;
                for(int childIndex = children.Count - 1; childIndex >= 0; childIndex--)
                {
                    if(children[childIndex] is UIWindowComponent candidate &&
                       candidate.IsOpen && candidate.IsModal &&
                       UIElementVisibility.IsVisible(candidate))
                    {
                        modalWindow = candidate;
                        modalCanvas = frame.Canvas;
                        break;
                    }
                }
            }

            // Topmost-only hit-test: scan canvases topmost-first (reverse of
            // draw order), then each canvas's children topmost-first (reverse
            // ChildElements). The first interactive raycast target whose rect
            // -- clipped to its scroll viewport -- contains the pointer wins;
            // nothing drawn underneath it receives hover/click or consumption.
            UIElementComponent? hitTarget = null;
            for(int frameIndex = _canvasFrames.Count - 1; frameIndex >= 0 && hitTarget == null; frameIndex--)
            {
                var frame = _canvasFrames[frameIndex];
                if(modalWindow != null && !ReferenceEquals(frame.Canvas, modalCanvas))
                    continue;
                var children = frame.Canvas.ChildElements;
                for(int childIndex = children.Count - 1; childIndex >= 0; childIndex--)
                {
                    var uiComp = children[childIndex];
                    if(uiComp == null || uiComp.gameObject == null)
                        continue;
                    if(modalWindow != null && !UIWindowComponent.IsElementInsideWindow(uiComp, modalWindow))
                        continue;
                    if(!UIElementVisibility.IsInteractive(uiComp) || !AllowsRaycast(uiComp))
                        continue;

                    var transform = uiComp.gameObject.GetComponent<TransformComponent>();
                    if(transform == null)
                        continue;

                    ComputeElementHitGeometry(uiComp, transform, in frame,
                        out _, out var hitTopLeft, out var hitSize, out bool isInside);
                    if(!isInside && uiComp is UIDropdownComponent)
                        isInside = IsPointerInsideDropdownPopup(uiComp, transform, in frame, hitTopLeft, hitSize);
                    if(isInside)
                    {
                        hitTarget = uiComp;
                        break;
                    }
                }
            }

            // A press outside the modal window (including outside its canvas)
            // is swallowed as UI input so it never leaks to the world behind.
            if(isLeftPressedThisFrame && modalWindow != null &&
               (hitTarget == null || !UIWindowComponent.IsElementInsideWindow(hitTarget, modalWindow)))
            {
                _inputManager.MarkPointerConsumedByUI(MouseButton.Left);
            }

            bool capturedSeen = false;
            foreach(var frame in _canvasFrames)
            {
                var canvas = frame.Canvas;
                bool shouldActAsScreenSpace = frame.ScreenSpace;
                var canvasLayout = frame.Layout;
                Vector2 mousePos = frame.MousePos;
                Vector2 canvasWorldPos = frame.CanvasWorldPos;

                // doc 35 sec. 3.4: per-canvas focus state for this frame.
                bool focusNav = canvas.FocusNavigationEnabled;
                UIElementComponent? hoverFocusTarget = null;
                if(focusNav)
                    _focusCandidates.Clear();

                // A fresh press edge outside an open dropdown closes its popup
                // (clicking the dropdown itself is handled in the press pass).
                if(isLeftPressedThisFrame)
                {
                    foreach(var closeCandidate in canvas.ChildElements)
                    {
                        if(closeCandidate is UIDropdownComponent openDropdown && openDropdown.IsOpen &&
                           !ReferenceEquals(closeCandidate, hitTarget))
                            openDropdown.Close();
                    }
                }

                foreach(var uiComp in canvas.ChildElements)
                {
                    if(uiComp == null || uiComp.gameObject == null)
                        continue;

                    bool wasCaptured = ReferenceEquals(_capturedElement, uiComp);
                    if(wasCaptured)
                        capturedSeen = true;

                    // doc 35 sec. 3.1: the shared visibility definition the
                    // render pass uses, folded with the enabled chain (own
                    // state + ancestor state), so an element hidden by an
                    // inactive parent -- or disabled itself or through its
                    // ancestry -- is not hit-tested.
                    bool isVisible = UIElementVisibility.IsInteractive(uiComp);
                    if(modalWindow != null &&
                       (!ReferenceEquals(canvas, modalCanvas) ||
                        !UIWindowComponent.IsElementInsideWindow(uiComp, modalWindow)))
                        isVisible = false;

                    if(!isVisible || !AllowsRaycast(uiComp))
                    {
                        // An element that just became hidden/disabled (or had
                        // raycast disabled) ends its interactive state instead
                        // of keeping stale hover/press flags (doc 35 sec. 3.1):
                        // no invisible element stays "hovered", and a press it
                        // can no longer own releases like the visible path does.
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

                        if(ReferenceEquals(_capturedElement, uiComp))
                            _capturedElement = null;

                        // Widgets rest their shared selectable visuals when
                        // hidden or disabled, so an element that just lost
                        // hover/press (or got disabled) never keeps a stale
                        // hover/pressed look.
                        if(uiComp is IUISelectableVisual hiddenSelectable)
                            hiddenSelectable.RefreshSelectableVisual(0f);

                        if(uiComp is UIDropdownComponent hiddenDropdown)
                            hiddenDropdown.Close();

                        if(uiComp is UIScrollViewComponent hiddenScrollView)
                        {
                            hiddenScrollView.EndScrollbarDrag();
                            hiddenScrollView.StopScrollInertia();
                        }

                        // Keyboard focus navigation still includes interactive
                        // non-raycast elements (e.g. a focusable label) with
                        // their rects; only pointer input is skipped.
                        if(focusNav && isVisible && IsFocusableElement(uiComp))
                        {
                            var skippedTransform = uiComp.gameObject.GetComponent<TransformComponent>();
                            if(skippedTransform != null)
                            {
                                ComputeElementHitGeometry(uiComp, skippedTransform, in frame,
                                    out _, out var skippedTopLeft, out var skippedSize, out _);
                                _focusCandidates.Add(new UIFocusCandidate { Element = uiComp, TopLeft = skippedTopLeft, Size = skippedSize });
                            }
                        }
                        continue;
                    }

                    var transform = uiComp.gameObject.GetComponent<TransformComponent>();
                    if(transform == null)
                        continue;

                    // 2. Match the exact draw position calculation from UICanvasComponent
                    // (doc 35 sec. 3.2: routed through the same shared helper,
                    // so reference-resolution scaling and anchors cannot drift
                    // between the render and hit-test passes), plus scroll-view
                    // content offset and viewport clip (doc 35 sec. 3.5).
                    ComputeElementHitGeometry(uiComp, transform, in frame,
                        out Vector2 drawPosition, out var topLeft, out var size, out bool _);

                    // 4. Handle Hover State & Event: only the topmost-drawn
                    // element under the pointer is hovered.
                    bool isHoverTarget = ReferenceEquals(hitTarget, uiComp);
                    bool wasHovered = uiComp.isHovered;
                    uiComp.isHovered = isHoverTarget;

                    if(isHoverTarget && !wasHovered)
                    {
                        uiComp.Hovered?.Invoke();

                        // doc 35 sec. 3.4: mouse-to-focus sync — hovering a
                        // focusable element moves focus to it.
                        if(focusNav && IsFocusableElement(uiComp))
                            hoverFocusTarget = uiComp;
                    }
                    else if(!isHoverTarget && wasHovered)
                    {
                        uiComp.HoverExit?.Invoke();
                    }

                    if(uiComp is UIDropdownComponent hoverDropdown && hoverDropdown.IsOpen)
                    {
                        hoverDropdown.HandlePointerHover(mousePos, topLeft, size,
                            hoverDropdown.GetPopupRowHeight(transform, canvasLayout));
                    }

                    // 5. Handle Click State & Event. Pointer capture keeps the
                    // element whose press started the current pointer-down as
                    // the sole press target until release, even when the
                    // pointer leaves its rect; otherwise only the topmost hit
                    // target can become pressed.
                    bool isPressTarget = wasCaptured || (_capturedElement == null && isHoverTarget);
                    bool isInsideAndPressed = isLeftDown && isPressTarget;

                    bool wasClicked = uiComp.isClicked;
                    uiComp.isClicked = isInsideAndPressed;

                    bool startedPress = isLeftPressedThisFrame && isHoverTarget && _capturedElement == null;
                    if(startedPress)
                    {
                        _capturedElement = uiComp;
                        capturedSeen = true;
                        uiComp.Clicked?.Invoke();

                        // UI pointer capture (doc 35 sec.2.5): the press edge
                        // landed inside an enabled canvas element, so it is
                        // UI-owned. World/gameplay click consumers query
                        // Input.WasPointerConsumedByUI and skip the consumed
                        // edge -- a click on UI must never also reach the world.
                        _inputManager.MarkPointerConsumedByUI(MouseButton.Left);

                        // Window chrome: the close button closes on press; the
                        // title bar starts a move drag when enabled (play mode
                        // only, matching the drag-drop play guard).
                        if(uiComp is UIWindowComponent pressedWindow)
                        {
                            float windowScaleY = MathF.Abs(transform.ScaleY * canvasLayout.Scale.Y);
                            if(pressedWindow.IsPointInCloseButton(mousePos, topLeft, size, windowScaleY))
                            {
                                pressedWindow.Close();
                            }
                            else if(isPlaying && pressedWindow.DragEnabled && _activeWindowDrag == null &&
                                    pressedWindow.IsPointInTitleBar(mousePos, topLeft, size, windowScaleY))
                            {
                                _activeWindowDrag = pressedWindow;
                                _windowDragCanvas = canvas;
                                _windowDragCanvasWorldPos = canvasWorldPos;
                                _windowDragSpaceIsScreen = shouldActAsScreenSpace;
                                _windowDragLayout = canvasLayout;
                                _windowDragGrabOffset = mousePos - drawPosition;
                                pressedWindow.SetDragging(true);
                            }
                        }

                        // doc 35 sec. 3.5: a click on a toggle flips its
                        // checked state (and fires Toggled once per change).
                        if(uiComp is UIToggleComponent clickedToggle)
                            clickedToggle.SetChecked(!clickedToggle.Checked);

                        // List-box item press selects it in its owning list
                        // through the same path as a script-driven OnClick.
                        if(uiComp is ListBoxItemComponent pressedListItem)
                            pressedListItem.OnClick();

                        // Dropdown press: header toggles the popup, an option
                        // row selects and closes (clicks outside were closed above).
                        if(uiComp is UIDropdownComponent pressedDropdown)
                        {
                            pressedDropdown.HandlePointerPress(mousePos, topLeft, size,
                                pressedDropdown.GetPopupRowHeight(transform, canvasLayout));
                        }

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
                    // down on the slider (including captured drags outside its
                    // rect), the value follows the pointer along the fill axis
                    // (fires ValueChanged on actual changes).
                    if(uiComp is UISliderComponent slider && isInsideAndPressed)
                        slider.ApplyPointer(mousePos, topLeft, size);

                    // Scrollbar dragging: press on the track/thumb captures the
                    // scroll view (pointer capture keeps the drag live outside
                    // the rect); the value maps the pointer along the track.
                    if(uiComp is UIScrollViewComponent scrollView && isInsideAndPressed)
                    {
                        if(startedPress)
                            scrollView.BeginScrollbarDrag(mousePos, topLeft, size);
                        if(scrollView.IsDraggingScrollbar)
                            scrollView.ApplyScrollbarDrag(mousePos, topLeft, size);
                    }

                    if(!isLeftDown && wasClicked)
                    {
                        if(uiComp is UIScrollViewComponent releasedScrollView)
                            releasedScrollView.EndScrollbarDrag();
                        uiComp.Released?.Invoke();
                    }

                    if(!isLeftDown && ReferenceEquals(_capturedElement, uiComp))
                        _capturedElement = null;

                    // doc 35 sec. 3.1: refresh the element's shared selectable
                    // presentation now that this frame's hover/press flags are final.
                    if(uiComp is IUISelectableVisual visibleSelectable)
                        visibleSelectable.RefreshSelectableVisual(deltaTime);

                    // doc 35 sec. 3.4: remember this frame's focusable
                    // candidates with their hit-test rects.
                    if(focusNav && IsFocusableElement(uiComp))
                        _focusCandidates.Add(new UIFocusCandidate { Element = uiComp, TopLeft = topLeft, Size = size });
                }

                // Tooltip hover timing / follow-cursor state (inert unless a
                // UITooltipComponent is authored on this canvas).
                UpdateCanvasTooltips(canvas, in frame, deltaTime);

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

                        var nestedScrollOwner = UIScrollViewComponent.FindOwner(scrollView);
                        if(nestedScrollOwner != null)
                        {
                            var nestedClip = UIScrollViewComponent.ComputeClipRect(
                                nestedScrollOwner, shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, canvasLayout);
                            if(!(mousePos.X >= nestedClip.Left && mousePos.X < nestedClip.Right &&
                                 mousePos.Y >= nestedClip.Top && mousePos.Y < nestedClip.Bottom))
                                continue;
                        }

                        UICanvasLayoutMath.ResolveElementGeometry(
                            scrollView, scrollViewTransform,
                            shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, canvasLayout,
                            out _, out var scrollViewTopLeft, out var scrollViewSize);

                        if(mousePos.X >= scrollViewTopLeft.X && mousePos.X <= scrollViewTopLeft.X + scrollViewSize.X &&
                           mousePos.Y >= scrollViewTopLeft.Y && mousePos.Y <= scrollViewTopLeft.Y + scrollViewSize.Y)
                        {
                            bool shift = _inputManager.IsKeyDown(Keys.LeftShift) || _inputManager.IsKeyDown(Keys.RightShift);
                            float wheelAmount = -wheelDelta * scrollView.WheelScrollAmount;
                            bool horizontal = scrollView.HorizontalScrollEnabled && (shift || scrollView.MaxScroll <= 0f);
                            if(scrollView.ScrollPhysicsEnabled)
                                scrollView.ApplyWheelScroll(horizontal ? wheelAmount : 0f, horizontal ? 0f : wheelAmount, deltaTime);
                            else if(horizontal)
                                scrollView.ScrollByX(wheelAmount);
                            else
                                scrollView.ScrollBy(wheelAmount);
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

            // A captured element that left every active canvas mid-press can
            // no longer receive a release; drop the stale capture (firing
            // Released if the button was already up).
            if(_capturedElement != null && !capturedSeen)
            {
                if(_capturedElement is UIScrollViewComponent staleScrollView)
                    staleScrollView.EndScrollbarDrag();
                if(!isLeftDown && _capturedElement.isClicked)
                {
                    _capturedElement.isClicked = false;
                    _capturedElement.Released?.Invoke();
                }
                _capturedElement = null;
            }

            _previousLeftMouseButtonState = isLeftDown;
        }

        /// <summary>
        /// Steps scroll physics for every active, interactive scroll view on
        /// active canvases. Only views that opted into
        /// <see cref="UIScrollViewComponent.ScrollPhysicsEnabled"/> do work.
        /// </summary>
        private void AdvanceScrollPhysics(float deltaTime)
        {
            if(deltaTime <= 0f)
                return;

            _physicsScrollViews.Clear();
            for(var frameIndex = 0; frameIndex < _canvasFrames.Count; frameIndex++)
            {
                var children = _canvasFrames[frameIndex].Canvas.ChildElements;
                for(var childIndex = 0; childIndex < children.Count; childIndex++)
                {
                    if(children[childIndex] is UIScrollViewComponent scrollView &&
                       scrollView.ScrollPhysicsEnabled && scrollView.isEnabled &&
                       UIElementVisibility.IsInteractive(scrollView))
                        _physicsScrollViews.Add(scrollView);
                }
            }

            foreach(var scrollView in _physicsScrollViews)
                scrollView.StepScrollPhysics(deltaTime);

            _physicsScrollViews.Clear();
        }

        /// <summary>
        /// Advances each <see cref="UITooltipComponent"/> on the canvas: the
        /// tooltip's resolved target (explicit Target, else UI parent, else
        /// own element) must be hovered, and the show-delay timer accumulates
        /// delta time until it elapses. Pointer position is recorded for
        /// follow-cursor placement. Does nothing when no tooltips are authored.
        /// </summary>
        private static void UpdateCanvasTooltips(UICanvasComponent canvas, in CanvasFrame frame, float deltaTime)
        {
            var children = canvas.ChildElements;
            for(int i = 0; i < children.Count; i++)
            {
                if(children[i] is not UITooltipComponent tooltip || tooltip.gameObject == null)
                    continue;

                bool canShow = UIElementVisibility.IsInteractive(tooltip);
                bool targetHovered = false;
                if(canShow)
                {
                    var target = tooltip.ResolveTargetElement();
                    targetHovered = target != null && target.isHovered;
                }

                tooltip.SetPointerPosition(frame.MousePos);
                tooltip.AdvanceHover(deltaTime, canShow && targetHovered);
            }
        }

        /// <summary>
        /// Shared hit-test geometry: draw position (offset by any owning
        /// scroll view's content offset), unscaled-free screen rect, and
        /// whether the pointer lies inside both the rect and the scroll
        /// viewport clip rect (when inside a scroll view).
        /// </summary>
        private static void ComputeElementHitGeometry(UIElementComponent uiComp, TransformComponent transform,
            in CanvasFrame frame, out Vector2 drawPosition, out Vector2 topLeft, out Vector2 size, out bool isInside)
        {
            Vector2 canvasOrigin = frame.ScreenSpace ? frame.CanvasWorldPos : Vector2.Zero;

            // 2. Match the exact draw position calculation from UICanvasComponent
            // (doc 35 sec. 3.2: routed through the same shared helper, so
            // reference-resolution scaling and anchors cannot drift between
            // the render and hit-test passes).
            UICanvasLayoutMath.ResolveElementGeometry(
                uiComp, transform, canvasOrigin, frame.Layout,
                out drawPosition, out topLeft, out size);

            // doc 35 sec. 3.5: scroll-view content shifts by the same content
            // offset the render pass applies, so hover/click hit-testing
            // follows scrolled content, and is clipped to the viewport.
            var scrollOwner = UIScrollViewComponent.FindOwner(uiComp);
            Rectangle? scrollClip = null;
            if(scrollOwner != null)
            {
                var contentOffset = UIScrollViewComponent.GetContentOffset(scrollOwner, frame.Layout);
                drawPosition -= contentOffset;
                topLeft -= contentOffset;
                scrollClip = UIScrollViewComponent.ComputeClipRect(scrollOwner, canvasOrigin, frame.Layout);
            }

            isInside = frame.MousePos.X >= topLeft.X && frame.MousePos.X <= topLeft.X + size.X &&
                       frame.MousePos.Y >= topLeft.Y && frame.MousePos.Y <= topLeft.Y + size.Y;

            if(isInside && scrollClip is Rectangle clipRect)
            {
                isInside = frame.MousePos.X >= clipRect.Left && frame.MousePos.X < clipRect.Right &&
                           frame.MousePos.Y >= clipRect.Top && frame.MousePos.Y < clipRect.Bottom;
            }

            // Rectangular UI masks clip pointer hit-testing exactly like the
            // render pass clips drawing; null when no mask is authored.
            if(isInside)
            {
                var maskClip = UIMaskComponent.ComputeClipRect(uiComp, canvasOrigin, frame.Layout);
                if(maskClip is Rectangle maskRect)
                {
                    isInside = frame.MousePos.X >= maskRect.Left && frame.MousePos.X < maskRect.Right &&
                               frame.MousePos.Y >= maskRect.Top && frame.MousePos.Y < maskRect.Bottom;
                }
            }
        }

        /// <summary>
        /// Hit-test for an open dropdown's popup rows, which draw below the
        /// element's own rect. Applies the same scroll-view/mask clips as the
        /// header hit geometry.
        /// </summary>
        private static bool IsPointerInsideDropdownPopup(UIElementComponent uiComp, TransformComponent transform,
            in CanvasFrame frame, Vector2 topLeft, Vector2 size)
        {
            if(uiComp is not UIDropdownComponent dropdown || !dropdown.IsOpen)
                return false;

            Vector2 canvasOrigin = frame.ScreenSpace ? frame.CanvasWorldPos : Vector2.Zero;
            Rectangle? clip = null;
            var scrollOwner = UIScrollViewComponent.FindOwner(uiComp);
            if(scrollOwner != null)
                clip = UIScrollViewComponent.ComputeClipRect(scrollOwner, canvasOrigin, frame.Layout);
            var maskClip = UIMaskComponent.ComputeClipRect(uiComp, canvasOrigin, frame.Layout);
            if(maskClip is Rectangle maskRect)
                clip = clip.HasValue ? Rectangle.Intersect(clip.Value, maskRect) : maskRect;

            if(clip is Rectangle clipRect &&
               (frame.MousePos.X < clipRect.Left || frame.MousePos.X >= clipRect.Right ||
                frame.MousePos.Y < clipRect.Top || frame.MousePos.Y >= clipRect.Bottom))
                return false;

            float rowHeight = dropdown.GetPopupRowHeight(transform, frame.Layout);
            return dropdown.TryHitTestOption(frame.MousePos, topLeft, size, rowHeight, out _);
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

                UICanvasLayoutMath.ResolveElementGeometry(
                    candidate, candidateTransform,
                    _dragSpaceIsScreen ? _dragCanvasWorldPos : Vector2.Zero, _dragLayout,
                    out _, out var topLeft, out var size);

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

        /// <summary>
        /// Moves the live window drag's transform with the pointer and ends the
        /// drag on release (or when play mode/window state invalidates it).
        /// Mirrors the UIDragDrop coordinate mapping captured at drag start.
        /// </summary>
        private void UpdateActiveWindowDrag(Vector2 rawMousePos, bool isLeftDown)
        {
            if(_activeWindowDrag == null)
                return;

            if(!(ContextScene?.Context.PlayState ?? false))
            {
                EndWindowDrag();
                return;
            }

            var window = _activeWindowDrag;
            var windowGo = window.gameObject;
            if(_windowDragCanvas == null || windowGo == null ||
               !window.isEnabled || !window.IsOpen || !window.DragEnabled)
            {
                EndWindowDrag();
                return;
            }

            var transform = windowGo.GetComponent<TransformComponent>();
            if(transform == null)
            {
                EndWindowDrag();
                return;
            }

            Vector2 mousePos = _windowDragSpaceIsScreen
                ? rawMousePos
                : _camera.ScreenToWorld(rawMousePos, _viewport);

            Vector2 drawPosition = mousePos - _windowDragGrabOffset;
            if(_windowDragSpaceIsScreen)
                drawPosition = UICanvasLayoutMath.ScreenToAuthored(drawPosition, _windowDragLayout);

            transform.WorldPosition = _windowDragSpaceIsScreen
                ? drawPosition + _windowDragCanvasWorldPos
                : drawPosition;

            if(!isLeftDown)
                EndWindowDrag();
        }

        private void EndWindowDrag()
        {
            _activeWindowDrag?.SetDragging(false);
            _activeWindowDrag = null;
            _windowDragCanvas = null;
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
                if(focused is UIDropdownComponent invalidDropdown)
                    invalidDropdown.Close();
                canvas.FocusedElement = null;
                focused = null;
            }

            // Remember the focus that entered this frame so a dropdown that
            // loses focus (hover sync, Tab, directional nav) closes its popup.
            var focusBeforeUpdate = focused;

            // Mouse-to-focus sync (§3.4): hovering a focusable element moves
            // focus to it; clicking still works exactly as before.
            if(hoverFocusTarget != null && !ReferenceEquals(hoverFocusTarget, focused))
            {
                canvas.FocusedElement = hoverFocusTarget;
                focused = hoverFocusTarget;
            }

            var candidates = _focusCandidates;
            var navOptions = canvas.gameObject?.GetComponent<UIFocusNavigationComponent>();
            if(navOptions != null && !navOptions.isEnabled)
                navOptions = null;

            // Optional first-focus selection: when authored on the canvas,
            // nothing focused focuses the first focusable candidate in draw order.
            if(navOptions != null && navOptions.AutoFocusFirst && canvas.FocusedElement == null)
            {
                int first = UIFocusNavigation.PickFirst(candidates);
                if(first >= 0)
                {
                    canvas.FocusedElement = candidates[first].Element;
                    focused = canvas.FocusedElement;
                }
            }

            // A focused text field gets first crack at typed text, editing keys,
            // arrows, Enter and Escape. Only the edges it consumed are withheld
            // from general focus navigation/Submit/Cancel below.
            bool fieldConsumesDirectional = false;
            bool fieldConsumesSubmit = false;
            bool fieldConsumesCancel = false;
            if(focused is UITextFieldComponent focusedTextField && focusedTextField.isEnabled)
            {
                var fieldResult = UpdateFocusedTextField(focusedTextField);
                fieldConsumesDirectional = fieldResult.ConsumesDirectional;
                fieldConsumesSubmit = fieldResult.ConsumesSubmit;
                fieldConsumesCancel = fieldResult.ConsumesCancel;
            }

            bool navUp = !fieldConsumesDirectional && WasUIActionPressed(UIInputActions.NavigateUp, Keys.Up, Keys.None, Buttons.DPadUp);
            bool navDown = !fieldConsumesDirectional && WasUIActionPressed(UIInputActions.NavigateDown, Keys.Down, Keys.None, Buttons.DPadDown);
            bool navLeft = !fieldConsumesDirectional && WasUIActionPressed(UIInputActions.NavigateLeft, Keys.Left, Keys.None, Buttons.DPadLeft);
            bool navRight = !fieldConsumesDirectional && WasUIActionPressed(UIInputActions.NavigateRight, Keys.Right, Keys.None, Buttons.DPadRight);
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
                    // own fill axis (§3.5): the arrows adjust its value. An open
                    // dropdown consumes Up/Down to move its highlight, and a
                    // closed one steps its selection.
                    if(focused is UISliderComponent slider && slider.TryConsumeDirection(direction))
                    {
                        // consumed by the slider
                    }
                    else if(focused is UIDropdownComponent dropdown && dropdown.TryConsumeDirection(direction))
                    {
                        // consumed by the dropdown
                    }
                    else
                    {
                        bool wrapAround = navOptions != null && navOptions.WrapAround;
                        int? next = UIFocusNavigation.PickDirectional(direction, candidates, currentIndex,
                            wrapAround, focused.gameObject);
                        if(next != null)
                            canvas.FocusedElement = candidates[next.Value].Element;
                    }
                }
            }

            // Submit (§3.4): activates the focused element through the same
            // events a click fires (buttons pulse Clicked now; Released fires
            // when the pulse frame closes via the regular hit-test pass).
            if(!fieldConsumesSubmit &&
               WasUIActionPressed(UIInputActions.Submit, Keys.Enter, Keys.Space, Buttons.A) &&
               canvas.FocusedElement is IUIFocusActivatable activatable)
            {
                activatable.ActivateByFocus();
            }

            // An open dropdown consumes Cancel to close its popup instead of
            // raising the canvas-level cancel event.
            bool dropdownConsumesCancel = false;
            if(focused is UIDropdownComponent focusedDropdown && focusedDropdown.IsOpen &&
               WasUIActionPressed(UIInputActions.Cancel, Keys.Escape, Keys.None, Buttons.B))
            {
                focusedDropdown.Close();
                dropdownConsumesCancel = true;
            }

            // Cancel (§3.4): a cancelable event, once per press edge, while
            // this canvas has focus navigation enabled. Templates' existing
            // "Cancel" actions are adopted as-is.
            if(!fieldConsumesCancel && !dropdownConsumesCancel &&
               WasUIActionPressed(UIInputActions.Cancel, Keys.Escape, Keys.None, Buttons.B))
                canvas.Cancelled?.Invoke();

            if(!ReferenceEquals(canvas.FocusedElement, focusBeforeUpdate) &&
               focusBeforeUpdate is UIDropdownComponent closedDropdown)
                closedDropdown.Close();
        }

        private struct TextFieldInputResult
        {
            public bool ConsumesDirectional;
            public bool ConsumesSubmit;
            public bool ConsumesCancel;
        }

        /// <summary>
        /// Routes this frame's typed text and editing/control keys into the
        /// focused text field and reports which general focus-navigation edges
        /// must be withheld. Tab is deliberately not handled here so it still
        /// cycles focus away from the field.
        /// </summary>
        private TextFieldInputResult UpdateFocusedTextField(UITextFieldComponent field)
        {
            string typed = "";
            if(!_typedTextConsumedThisFrame)
            {
                typed = _inputManager.TypedText;
                if(!string.IsNullOrEmpty(typed))
                {
                    field.InsertText(typed);
                    _typedTextConsumedThisFrame = true;
                }
            }

            bool shift = _inputManager.IsKeyDown(Keys.LeftShift) || _inputManager.IsKeyDown(Keys.RightShift);
            bool ctrl = _inputManager.IsKeyDown(Keys.LeftControl) || _inputManager.IsKeyDown(Keys.RightControl);

            bool directional = false;
            if(_inputManager.WasKeyPressed(Keys.Left))
            {
                field.MoveCaretLeft(shift, ctrl);
                directional = true;
            }
            if(_inputManager.WasKeyPressed(Keys.Right))
            {
                field.MoveCaretRight(shift, ctrl);
                directional = true;
            }
            if(_inputManager.WasKeyPressed(Keys.Up))
            {
                field.MoveCaretToStart(shift);
                directional = true;
            }
            if(_inputManager.WasKeyPressed(Keys.Down))
            {
                field.MoveCaretToEnd(shift);
                directional = true;
            }
            if(_inputManager.WasKeyPressed(Keys.Home))
            {
                field.MoveCaretToStart(shift);
                directional = true;
            }
            if(_inputManager.WasKeyPressed(Keys.End))
            {
                field.MoveCaretToEnd(shift);
                directional = true;
            }

            if(_inputManager.WasKeyPressed(Keys.Back))
                field.Backspace();
            if(_inputManager.WasKeyPressed(Keys.Delete))
                field.DeleteForward();

            bool selectAll = ctrl && _inputManager.WasKeyPressed(Keys.A);
            if(selectAll)
                field.SelectAll();

            // Clipboard shortcuts follow the same focused-field path as Ctrl+A.
            // Clipboard.TryGetText/TrySetText never throw; a missing/denied
            // clipboard is a silent no-op (cut keeps its selection so data is
            // not lost when the copy side fails).
            bool clipboardAction = false;
            if(ctrl && _inputManager.WasKeyPressed(Keys.C))
            {
                if(field.HasSelection && Clipboard.TrySetText(field.SelectedText))
                    clipboardAction = true;
            }
            if(ctrl && _inputManager.WasKeyPressed(Keys.X))
            {
                if(field.HasSelection && Clipboard.TrySetText(field.SelectedText))
                {
                    field.DeleteForward();
                    clipboardAction = true;
                }
            }
            if(ctrl && _inputManager.WasKeyPressed(Keys.V))
            {
                if(Clipboard.TryGetText(out var clipboardText) && !string.IsNullOrEmpty(clipboardText))
                {
                    field.InsertText(clipboardText);
                    clipboardAction = true;
                }
            }

            bool submit = _inputManager.WasKeyPressed(Keys.Enter);
            if(submit)
                field.Submit();

            bool cancel = _inputManager.WasKeyPressed(Keys.Escape);
            if(cancel)
                field.CancelEditing();

            bool typedSomething = !string.IsNullOrEmpty(typed);
            return new TextFieldInputResult
            {
                // Typed characters also claim the edge from authored navigation/
                // submit actions bound to the same letter/space keys.
                ConsumesDirectional = directional || typedSomething || selectAll || clipboardAction,
                ConsumesSubmit = submit || typedSomething,
                ConsumesCancel = cancel,
            };
        }

        private static bool AllowsRaycast(UIElementComponent element)
        {
            return element.RaycastTarget && UICanvasGroupComponent.AllowsRaycasts(element);
        }

        private static bool IsFocusableElement(UIElementComponent element)
        {
            if(element is UITextFieldComponent textField)
                return textField.IsFocusable;

            return UIFocusNavigation.IsFocusable(element, element.gameObject);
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
