using Engine.Core.Serialization;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using nkast.Aether.Physics2D.Common;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components.UI
{
    public enum UISpace
    {
        Screen, World
    }

    public class UICanvasComponent : UIElementComponent, IAssetUser
    {

        private UISpace _space;
        private DrawLayer _drawLayer;
        private int _sortOrder;

        // doc 35 sec. 3.2: responsive canvas fields. Defaults reproduce the
        // legacy behavior exactly (no reference resolution, text base 48), so
        // existing scenes keep rendering identically unless authored otherwise.
        private UIAspectMode _aspectMode = UIAspectMode.None;
        private float _designResolutionX = 0f;
        private float _designResolutionY = 0f;
        private bool _pixelPerfect = false;
        private bool _safeAreaEnabled = false;
        private float _safeAreaLeft = 0f;
        private float _safeAreaTop = 0f;
        private float _safeAreaRight = 0f;
        private float _safeAreaBottom = 0f;
        private float _textScaleBase = 48f;
        private bool _textScaleRelativeToFont = false;
        [Browsable(false)]
        public bool isInitialized = false;

        // BF29: hierarchy build gating. HierarchyVersion is bumped whenever
        // anything that affects the canvas's built state changes (structure,
        // load-time style like the draw layer / font assets). LastBuiltVersion
        // records the version the current ChildElements/sprite/font set was
        // built from; while they match, LoadSprites is skipped entirely.
        [Browsable(false)]
        [Ignore]
        public long HierarchyVersion;
        [Browsable(false)]
        [Ignore]
        public long LastBuiltVersion = -1;
        [Browsable(false)]
        [Ignore]
        public long RebuildCount;
        private int _lastStructureSignature = -1;
        private bool _hasStructureSignature;

        // Load-pass gating: the ContentLoadVersion the font sweep last ran at.
        // Starts below the counter's initial 0 so the very first pass always
        // runs. Only the font loop is gated -- the BF29 rebuild path still needs
        // the full ReloadChildren/sprite-push work every rebuild.
        private int _lastFontSweptLoadVersion = -1;

        // doc 35 sec. 3.3: per-child cached label refs, rebuilt together with
        // ChildElements in ReloadChildren (index-aligned), so the render path
        // does not re-resolve LabelComponents every frame.
        private readonly List<LabelComponent?> _childLabels = new();

        // ---- doc 35 sec. 3.4: focus navigation ------------------------------
        // Opt-in per canvas: with the flag unauthored (default false) nothing
        // below runs at all -- no focus tracking, no hover sync, no navigation,
        // no focus border -- so existing scenes behave exactly as before.

        /// <summary>Enables directional/ordered focus navigation, Submit/Cancel, hover-to-focus sync and the focus border.</summary>
        public bool FocusNavigationEnabled { get; set; }

        /// <summary>Focus border color (serialized 0-255 RGB contract).</summary>
        public Vector3 FocusBorderColor { get; set; } = new Vector3(255f, 200f, 40f);

        /// <summary>Focus border thickness in screen pixels.</summary>
        public float FocusBorderThickness { get; set; } = 2f;

        /// <summary>
        /// The element currently holding this canvas's focus (runtime state;
        /// set and validated by the <c>UIInputSystem</c>, drawn by the render
        /// pass). Null when focus navigation never engaged.
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public UIElementComponent? FocusedElement;

        /// <summary>
        /// Cancelable event (doc 35 sec. 3.4): raised once per Cancel press
        /// edge (Escape / gamepad B / an authored <c>Cancel</c> action) while
        /// this canvas has focus navigation enabled.
        /// </summary>
        public GameEvent? Cancelled { get; set; } = new GameEvent();

        /// <summary>Invalidates the canvas's built sprite/label set so the next
        /// render pass rebuilds it (BF29).</summary>
        public void MarkHierarchyDirty()
        {
            HierarchyVersion++;
        }

        public UISpace Space
        {
            get => _space;
            set => _space = value;
        }

        /// <summary>
        /// Deterministic draw-order key among canvases in the same space:
        /// lower values draw first (underneath), higher values draw later
        /// (on top). Ties are broken deterministically by canvas identity.
        /// </summary>
        public int SortOrder
        {
            get => _sortOrder;
            set => _sortOrder = value;
        }

        // ---- doc 35 sec. 3.2: reference resolution / aspect / safe area ----
        // All properties below are plain serialized values (reflection
        // ComponentSerializer picks them up; no DTO change needed). Defaults
        // are inert: AspectMode.None keeps the legacy viewport/4 canvas and
        // scale-1 drawing.

        /// <summary>How the authored design resolution maps onto the viewport.</summary>
        public UIAspectMode AspectMode
        {
            get => _aspectMode;
            set => _aspectMode = value;
        }

        /// <summary>Authored design width in pixels (canvas-local coordinate space). 0 = unset.</summary>
        public float DesignResolutionX
        {
            get => _designResolutionX;
            set => _designResolutionX = value;
        }

        /// <summary>Authored design height in pixels (canvas-local coordinate space). 0 = unset.</summary>
        public float DesignResolutionY
        {
            get => _designResolutionY;
            set => _designResolutionY = value;
        }

        /// <summary>Pixel-perfect option: floor the scale to whole integers (pixel-art templates).</summary>
        public bool PixelPerfect
        {
            get => _pixelPerfect;
            set => _pixelPerfect = value;
        }

        /// <summary>Shrink the usable screen rect by the authored fractional insets before scaling/anchoring.</summary>
        public bool SafeAreaEnabled
        {
            get => _safeAreaEnabled;
            set => _safeAreaEnabled = value;
        }

        /// <summary>Safe-area left inset as a fraction of the viewport width (0..0.45).</summary>
        public float SafeAreaLeft
        {
            get => _safeAreaLeft;
            set => _safeAreaLeft = value;
        }

        /// <summary>Safe-area top inset as a fraction of the viewport height (0..0.45).</summary>
        public float SafeAreaTop
        {
            get => _safeAreaTop;
            set => _safeAreaTop = value;
        }

        /// <summary>Safe-area right inset as a fraction of the viewport width (0..0.45).</summary>
        public float SafeAreaRight
        {
            get => _safeAreaRight;
            set => _safeAreaRight = value;
        }

        /// <summary>Safe-area bottom inset as a fraction of the viewport height (0..0.45).</summary>
        public float SafeAreaBottom
        {
            get => _safeAreaBottom;
            set => _safeAreaBottom = value;
        }

        /// <summary>
        /// Base size labels scale against: textScale = TextSize / base. Default
        /// 48 keeps the historical rendering exactly; set to the font's actual
        /// size (or enable <see cref="TextScaleRelativeToFont"/>) to remove the
        /// hardcoded assumption.
        /// </summary>
        public float TextScaleBase
        {
            get => _textScaleBase;
            set => _textScaleBase = value;
        }

        /// <summary>
        /// When true, labels scale against their loaded font's own line height
        /// instead of <see cref="TextScaleBase"/> (authored font-relative
        /// sizing). Default false = legacy behavior.
        /// </summary>
        public bool TextScaleRelativeToFont
        {
            get => _textScaleRelativeToFont;
            set => _textScaleRelativeToFont = value;
        }


        public DrawLayer CanvasDrawLayer
        {
            get => _drawLayer;
            set
            {
                // BF29: the draw layer is pushed onto child sprites during
                // LoadSprites, so a change must trigger a rebuild.
                if(_drawLayer == value)
                    return;
                _drawLayer = value;
                MarkHierarchyDirty();
            }
        }

        public void LoadSprites(ContentManager cm)
        {
            // Load-pass gating (BF31 residue, mirrors SpriteRenderSystem.LoadSprites):
            // font loads used to re-run on every BF29 rebuild even when no font
            // changed. They ride the same scene-scoped SystemsManager.ContentLoadVersion
            // counter -- a rebuild alone no longer re-sweeps every child's font;
            // only a content change (e.g. a LabelComponent.FontAssetPath change,
            // which bumps the counter) does. Sprite pushes stay unguarded: the
            // isSpriteLoaded check makes them idempotent and near-free.
            var systems = gameObject?.ContextScene?.Systems;
            int fontVersionAtStart = _lastFontSweptLoadVersion;
            bool fontSweepDue = systems == null || systems.ContentLoadVersion != fontVersionAtStart;
            if(fontSweepDue && systems != null)
                _lastFontSweptLoadVersion = systems.ContentLoadVersion;
            bool fontLoadFailed = false;

            ReloadChildren();

            foreach(var child in ChildElements)
            {
                // Broaden this to check for ANY SpriteComponent, ensuring Panels get processed
                if(child.gameObject.HasComponent<SpriteComponent>())
                {
                    var sprite = child.gameObject.GetComponent<SpriteComponent>();

                    if(sprite != null)
                    {
                        sprite.SortingLayer = CanvasDrawLayer;
                        sprite.isUI = true;

                        if(!sprite.isSpriteLoaded)
                        {
                            // LoadSprite sets isSpriteLoaded itself (and only
                            // when a texture key is present); forcing it true
                            // here would flag keyless sprites as loaded.
                            sprite.LoadSprite(cm);
                        }
                    }
                }

                // doc 35 sec. 3.1: buttons keep their hover/pressed state textures
                // resolved here, where the canvas owns the ContentManager; the
                // per-frame visual application (tint + override swap) happens
                // in UIInputSystem without touching the ContentManager.
                if(child.gameObject.HasComponent<ButtonComponent>())
                {
                    var button = child.gameObject.GetComponent<ButtonComponent>();
                    button?.ResolveStateTextures(cm);
                }

                // Shared selectable layer state sprites resolve through the
                // same load pass wherever a UISelectableComponent is attached.
                var selectable = child.gameObject.GetComponent<UISelectableComponent>();
                selectable?.ResolveStateTextures(cm);

                // doc 35 sec. 3.5: widget textures (progress/slider fills,
                // toggle checked sprite) resolve through the same load pass.
                if(child is UIProgressBarComponent progressBar)
                    progressBar.ResolveWidgetTextures(cm);
                else if(child is UISliderComponent slider)
                    slider.ResolveWidgetTextures(cm);
                else if(child is UIToggleComponent toggle)
                    toggle.ResolveWidgetTextures(cm);
                else if(child is UIDropdownComponent dropdown)
                    dropdown.ResolveWidgetTextures(cm);

                //loads spritefonts (GetComponent is polymorphic, so LabelComponent
                // subclasses -- dropdowns and tooltips -- load their fonts too)
                var label = child.gameObject.GetComponent<LabelComponent>();
                if(label != null && fontSweepDue)
                {
                    try
                    {
                        // Load the SpriteFont using ContentManager (pass path relative to content or asset root)
                        string relativePath = AssetManager.GetContentRelativePath(label.FontAssetPath, AssetType.Font);

                        label.Font = cm.Load<SpriteFont>(relativePath);

                        // doc 35 sec. 3.3: font spacing/metrics are applied
                        // here, once per actual font load -- this load pass
                        // is the only writer to label fonts' Spacing, so
                        // nothing walks the hierarchy per frame to retune
                        // fonts. Idempotent (a no-op when the font already
                        // carries the label's spacing).
                        label.ApplyFontMetrics();
                    }
                    catch(Exception ex)
                    {
                        Log.Error($"[UI Error] Failed to load SpriteFont from path '{label.FontAssetPath}': {ex.Message}");
                        fontLoadFailed = true;
                    }
                }
            }

            // A failed load (e.g. content not built yet) must not pin the
            // version: roll back so the next pass retries instead of skipping
            // the failed label forever. Successful loads stay (label.Font
            // keeps them).
            if(fontLoadFailed && systems != null)
                _lastFontSweptLoadVersion = fontVersionAtStart;
        }

        public void ReloadChildren()
        {
            ChildElements.Clear();
            _childLabels.Clear();

            if(gameObject == null)
                return;

            var allDescendantGameObjects = gameObject.GetAllChildren();

            foreach(var descendant in allDescendantGameObjects)
            {
                if(descendant == null)
                    continue;

                var uiComp = descendant.GetComponent<UIElementComponent>();
                if(uiComp != null)
                {
                    ChildElements.Add(uiComp);

                    // doc 35 sec. 3.3: cache the child's label ref at build
                    // time so the render path never re-resolves components
                    // per frame. Index-aligned with ChildElements.
                    _childLabels.Add(descendant.GetComponent<LabelComponent>());

                    if(descendant.HasComponent<SpriteComponent>())
                    {
                        var sprite = descendant.GetComponent<SpriteComponent>();
                        if(sprite != null)
                        {
                            sprite.SortingLayer = CanvasDrawLayer;
                            sprite.isUI = true;
                        }
                    }
                }
            }
        }

        public void CheckAndSyncHierarchy(ContentManager cm)
        {
            // BF29: fold the live hierarchy shape into a cheap non-allocating
            // signature (unlike GetAllChildren() this only pointer-chases the
            // tree). Any drift -- child added/removed/reparented/destroyed --
            // bumps the version so the build below re-runs.
            int signature = ComputeStructureSignature();
            if(!_hasStructureSignature || signature != _lastStructureSignature)
            {
                _lastStructureSignature = signature;
                _hasStructureSignature = true;
                HierarchyVersion++;
            }

            // Safety net: a stale ChildElements entry (null game object) also
            // forces a rebuild, same as the pre-counter behavior.
            bool hasStaleElements = false;
            foreach(var child in ChildElements)
            {
                if(child == null || child.gameObject == null)
                {
                    hasStaleElements = true;
                    break;
                }
            }

            // Version gate: the rebuild pass (hierarchy walk, ChildElements
            // rebuild, sprite/font loads) runs only when something changed
            // since the last build instead of every frame.
            if(isInitialized && !hasStaleElements && HierarchyVersion == LastBuiltVersion)
                return;

            LoadSprites(cm);
            LastBuiltVersion = HierarchyVersion;
            isInitialized = true;
            RebuildCount++;
        }

        /// <summary>
        /// Non-allocating structural signature of the canvas's subtree: folds
        /// each descendant's identity and UI membership into a rolling hash.
        /// No lists are built, so the per-frame cost is pointer chasing only.
        /// </summary>
        private int ComputeStructureSignature()
        {
            if(gameObject == null)
                return 0;

            unchecked
            {
                int signature = 17;
                CollectStructureSignature(gameObject, ref signature);
                return signature;
            }
        }

        private void CollectStructureSignature(GameObject node, ref int signature)
        {
            var children = node.Children;
            if(children == null)
                return;

            foreach(var child in children)
            {
                if(child == null)
                    continue;

                unchecked
                {
                    signature = signature * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(child);
                    // doc 35 sec. 3.3: fold label membership in too -- an
                    // existing element gaining a LabelComponent (a pure
                    // component add, no shape change) must rebuild so the
                    // cached child-label refs pick it up.
                    signature = signature * 31 + (child.HasComponent<UIElementComponent>() ? 1 : 0)
                                              + (child.HasComponent<LabelComponent>() ? 2 : 0);
                }

                CollectStructureSignature(child, ref signature);
            }
        }

        private void CollectUIElements(GameObject gameObject, List<UIElementComponent> childElements)
        {
            foreach(var child in gameObject.Children)
            {
                if(child == null)
                    continue;
                if(child.HasComponent<UIElementComponent>())
                {
                    var uiComp = child.GetComponent<UIElementComponent>();
                    childElements.Add(uiComp);

                    CollectUIElements(child, childElements);
                }
            }
        }

        public void Render(SpriteBatch sb, ContentManager cm)
        {
            CheckAndSyncHierarchy(cm);

            // doc 35 sec. 3.1: a deactivated canvas draws nothing, mirroring the
            // hit-test pass which skips deactivated canvases entirely.
            if(!IsActive)
                return;

            bool shouldActAsScreenSpace = (Space == UISpace.Screen) &&
                (gameObject?.ContextScene?.Context.PlayState ?? false);
            var canvasTransform = gameObject.GetComponent<TransformComponent>();

            // doc 35 sec. 3.2: one shared per-frame layout (scale, letterbox
            // offset, safe-area rect) consumed by this render pass, the
            // UIInputSystem hit-test pass, and the drag path.
            UICanvasScreenLayout layout;
            if(canvasTransform != null)
            {
                if(Space == UISpace.Screen)
                {
                    var viewport = sb.GraphicsDevice.Viewport;
                    layout = UICanvasLayoutMath.ComputeLayout(this, viewport, shouldActAsScreenSpace);

                    if(!layout.Active)
                    {
                        // Legacy auto-size, unchanged: viewport/4.
                        canvasTransform.SizeX = viewport.Width/4;
                        canvasTransform.SizeY = viewport.Height/4;
                    }
                    else
                    {
                        // Authored reference resolution: the canvas rect is the
                        // design rect mapped to screen pixels.
                        canvasTransform.SizeX = DesignResolutionX * layout.Scale.X;
                        canvasTransform.SizeY = DesignResolutionY * layout.Scale.Y;
                    }
                }
                else
                {
                    layout = UICanvasScreenLayout.Legacy(Rectangle.Empty);
                }
            }
            else
            {
                layout = UICanvasScreenLayout.Legacy(Rectangle.Empty);
            }

            Vector2 canvasWorldPos = canvasTransform != null ? canvasTransform.WorldPosition : Vector2.Zero;

            // doc 35 sec. 3.3: indexed loop so the cached per-child label refs
            // (built with ChildElements) can be used instead of re-resolving
            // components per frame.
            for(int childIndex = 0; childIndex < ChildElements.Count; childIndex++)
            {
                var child = ChildElements[childIndex];
                if(child == null || child.gameObject == null)
                    continue;

                // doc 35 sec. 3.1: the same shared visibility definition the
                // hit-test uses -- an element hidden by its own state, or by
                // an ancestor's state, is not drawn at all. Disabled elements
                // still render (the dimmed disabled button state depends on
                // it), they just take no input.
                if(!UIElementVisibility.IsVisible(child))
                    continue;

                // Optional canvas-group opacity fold; neutral (1) without an authored group.
                float groupAlpha = UICanvasGroupComponent.GetEffectiveAlpha(child);

                var transform = child.gameObject.GetComponent<TransformComponent>();
                if(transform == null)
                    continue; // Safely check transform once at the top

                var elementCanvasOrigin = shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero;
                UICanvasLayoutMath.ResolveElementGeometry(
                    child, transform, elementCanvasOrigin, layout,
                    out Vector2 drawPosition, out Vector2 elementTopLeft, out Vector2 elementSize);

                // Stretch-anchored elements resolve a screen rect larger/smaller
                // than their authored Transform.Size; convert that back to the
                // effective local size used by the legacy render math. For
                // unstretched elements renderSize* == Transform.Size* exactly.
                bool elementStretched = UICanvasLayoutMath.HasStretch(child);
                float renderSizeX = transform.SizeX;
                float renderSizeY = transform.SizeY;
                Vector2 elementOriginVector = transform.OriginVector;
                if(elementStretched)
                {
                    float denomX = transform.ScaleX * layout.Scale.X;
                    float denomY = transform.ScaleY * layout.Scale.Y;
                    if(MathF.Abs(denomX) > 0.0001f)
                        renderSizeX = elementSize.X / denomX;
                    if(MathF.Abs(denomY) > 0.0001f)
                        renderSizeY = elementSize.Y / denomY;
                    elementOriginVector = UICanvasLayoutMath.GetOriginVectorForSize(
                        transform, new Vector2(renderSizeX, renderSizeY));
                }

                // doc 35 sec. 3.5: scroll-view content is shifted by the scroll
                // offset (the same offset the hit-test pass applies) and
                // clipped to the scroll viewport. Outside a scroll view this is
                // a cheap null walk and the clip stays null.
                var scrollOwner = UIScrollViewComponent.FindOwner(child);
                Rectangle? scrollClip = null;
                if(scrollOwner != null)
                {
                    drawPosition -= UIScrollViewComponent.GetContentOffset(scrollOwner, layout);
                    scrollClip = UIScrollViewComponent.ComputeClipRect(
                        scrollOwner, shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, layout);
                }

                // Rectangular UI masks fold the same way: each descendant is
                // clipped to the intersection of any ancestor mask rects with
                // the scroll viewport clip. Without an authored mask this is
                // null, so the legacy scroll path is byte-for-byte unchanged.
                var maskClip = UIMaskComponent.ComputeClipRect(
                    child, shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero, layout);
                Rectangle? elementClip = scrollClip;
                if(maskClip is Rectangle maskRectValue)
                    elementClip = elementClip.HasValue ? Rectangle.Intersect(elementClip.Value, maskRectValue) : maskRectValue;

                // 1. Render Sprites (Completely independent block)
                if(child.gameObject.HasComponent<SpriteComponent>())
                {
                    var sprite = child.gameObject.GetComponent<SpriteComponent>();

                    // Animation overrides win over authored state, matching
                    // SpriteRenderSystem.DrawSprites; without this the canvas
                    // path ignores runtime animation frames entirely.
                    var texture = sprite.OverrideTexture ?? sprite.Texture;
                    var sourceRectangle = sprite.OverrideSourceRectangle ?? sprite.SourceRectangle;

                    if(texture != null)
                    {
                        // Byte-backed 0-255 contract; the float Color ctor would
                        // saturate (matches SpriteRenderSystem.DrawSprites).
                        Color c = UICanvasGroupComponent.ApplyAlpha(sprite.ToRenderColor(), groupAlpha);

                        Vector2 rawDimension = sourceRectangle.HasValue
                            ? new Vector2(sourceRectangle.Value.Width, sourceRectangle.Value.Height)
                            : new Vector2(texture.Width, texture.Height);

                        // Check for valid dimensions before drawing, but don't use 'continue' here!
                        if(rawDimension.X != 0 && rawDimension.Y != 0)
                        {
                            // UIImageComponent visual modes reuse the sprite
                            // pipeline: Tiled repeats native tiles, Filled
                            // crops the source by FillAmount/FillDirection,
                            // Sliced routes to the existing nine-slice path.
                            var image = child as UIImageComponent;
                            if(image != null && image.ImageMode == UIImageMode.Tiled)
                            {
                                var destRect = new Rectangle(
                                    (int)MathF.Round(elementTopLeft.X),
                                    (int)MathF.Round(elementTopLeft.Y),
                                    (int)MathF.Round(elementSize.X),
                                    (int)MathF.Round(elementSize.Y));
                                var srcRect = sourceRectangle ?? new Rectangle(0, 0, texture.Width, texture.Height);
                                UIWidgetRendering.DrawTiled(sb, texture, srcRect, destRect, c, elementClip);
                            }
                            else if(image != null && image.ImageMode == UIImageMode.Filled)
                            {
                                var srcRect = sourceRectangle ?? new Rectangle(0, 0, texture.Width, texture.Height);
                                UIWidgetRendering.DrawFilled(sb, texture, srcRect, elementTopLeft, elementSize,
                                    image.FillDirection, image.FillAmount, c, elementClip);
                            }
                            // doc 35 sec. 3.2: nine-slice rides the existing
                            // sprite path -- the canvas draws the texture in
                            // nine pieces from the same SpriteComponent state,
                            // no parallel renderer.
                            else if((image != null && image.ImageMode == UIImageMode.Sliced) || sprite.NineSliceEnabled)
                            {
                                var destTopLeft = elementTopLeft;
                                var destSize = elementSize;
                                var destRect = new Rectangle(
                                    (int)MathF.Round(destTopLeft.X),
                                    (int)MathF.Round(destTopLeft.Y),
                                    (int)MathF.Round(destSize.X),
                                    (int)MathF.Round(destSize.Y));
                                var srcRect = sourceRectangle ?? new Rectangle(0, 0, texture.Width, texture.Height);

                                // Fully clipped nine-slices are skipped; partial
                                // overlap draws unclipped (same limitation as the
                                // scroll-view clip path).
                                if(elementClip is not Rectangle sliceClip || destRect.Intersects(sliceClip))
                                {
                                    NineSliceRenderer.Draw(sb, texture, srcRect, destRect,
                                        sprite.NineSliceLeft, sprite.NineSliceTop,
                                        sprite.NineSliceRight, sprite.NineSliceBottom, c, sprite.LayerDepth);
                                }
                            }
                            else
                            {
                                Vector2 baseScale = new Vector2(
                                    renderSizeX / rawDimension.X,
                                    renderSizeY / rawDimension.Y
                                );

                                // doc 35 sec. 3.2: multiply in the canvas layout
                                // scale so the sprite grows with the reference
                                // resolution mapping (legacy: identity).
                                Vector2 finalScale = baseScale * transform.Scale * layout.Scale;

                                // doc 35 sec. 3.5: crop the sprite to the scroll
                                // viewport's visible slice (pivot to the slice's
                                // top-left, source rect cut proportionally; the
                                // scale above stays derived from the full source,
                                // so the destination is exactly the intersect).
                                // The sprite's own position is kept separate so a
                                // sibling label keeps drawing at the element pivot.
                                var spriteDrawPosition = drawPosition;
                                bool drawSprite = true;
                                if(elementClip is Rectangle clipRect)
                                {
                                    var cropResult = UIScrollViewComponent.CropSpriteToClip(
                                        transform, drawPosition, layout, clipRect,
                                        sourceRectangle, texture.Width, texture.Height,
                                        out var croppedPosition, out var croppedSource);

                                    if(cropResult == UIScrollViewComponent.UISpriteCropResult.Skip)
                                        drawSprite = false;
                                    else
                                    {
                                        spriteDrawPosition = croppedPosition;
                                        sourceRectangle = croppedSource;
                                    }
                                }

                                if(drawSprite)
                                {
                                    sb.Draw(
                                        texture,
                                        spriteDrawPosition,
                                        sourceRectangle,
                                        c,
                                        // Same sprite-rotation offset rule as
                                        // SpriteRenderSystem.DrawSprite.
                                        transform.Rotation + sprite.Rotation,
                                        elementOriginVector,
                                        finalScale,
                                        sprite.Effects,
                                        sprite.LayerDepth
                                    );
                                }
                            }
                        }
                    }
                }

                // 2. Render Labels (Now safely outside the sprite check)
                // doc 35 sec. 3.3: the label ref comes from the build-time
                // cache; fall back to a live lookup only if the parallel list
                // is shorter than expected (defensive alignment).
                var label = childIndex < _childLabels.Count
                    ? _childLabels[childIndex]
                    : child.gameObject.GetComponent<LabelComponent>();
                if(label is UITextFieldComponent textField)
                    textField.SyncFocusState(ReferenceEquals(FocusedElement, textField));
                // Tooltips draw only through the topmost overlay pass below,
                // and windows draw their title through the widget overlay pass;
                // neither draws at its authored element rect during normal label draw.
                if(label?.Font != null && label is not UITooltipComponent && label is not UIWindowComponent)
                {
                    var font = label.Font;
                    Color c = UICanvasGroupComponent.ApplyAlpha(
                        new Color(label.TextColor.X, label.TextColor.Y, label.TextColor.Z), groupAlpha);

                    // doc 35 sec. 3.2: no hardcoded base size. The base the
                    // authored TextSize is relative to is the canvas's
                    // TextScaleBase (default 48 = historical rendering) or,
                    // with TextScaleRelativeToFont, the loaded font's own
                    // line height.
                    float textScale = UICanvasLayoutMath.ComputeTextScale(
                        label.TextSize, TextScaleBase, TextScaleRelativeToFont, font.LineSpacing);
                    Vector2 finalFontScale = new Vector2(textScale) * transform.Scale * layout.Scale;

                    // doc 35 sec. 3.3: wrap width. The authored maximum is in
                    // canvas-local units; converted to font units the
                    // transform/layout scale factors cancel (screen text width
                    // = measure * textScale * transform.Scale * layout.Scale
                    // must stay <= localWidth * transform.Scale *
                    // layout.Scale), so: fontUnits = localWidth / textScale.
                    // When no explicit MaxWidth is authored, the element
                    // transform's SizeX is the wrap width.
                    float localWrapWidth = label.MaxWidth > 0f ? label.MaxWidth : renderSizeX;
                    float maxWidthFontUnits = textScale > 0f ? localWrapWidth / textScale : 0f;

                    if(!label.HasCustomTextLayout)
                    {
                        // Sanitized + wrapped lines, cached on the label (a cache
                        // hit does no per-character work). null = draw the
                        // authored text exactly as before.
                        var lines = label.GetDrawLines(font, textScale, label.WrapText, maxWidthFontUnits);
                        if(lines == null)
                        {
                            // doc 35 sec. 3.5: scroll/mask cull — the unwrapped line
                            // is skipped when it falls entirely outside the clip
                            // rect (approximating the glyph run height with the
                            // font's line step; rotated text uses the vertical
                            // test only, matching the scroll-view clip contract).
                            bool cullLine = IsTextRunClipped(
                                elementClip, transform.Rotation, drawPosition, elementOriginVector,
                                finalFontScale, font.MeasureString(label.Text).X, font.LineSpacing * finalFontScale.Y);
                            if(!cullLine)
                            {
                                sb.DrawString(
                                    font,
                                    label.Text,
                                    drawPosition,
                                    c,
                                    transform.Rotation,
                                    elementOriginVector,
                                    finalFontScale,
                                    SpriteEffects.None,
                                    0f
                                );
                            }
                        }
                        else
                        {
                            float lineStep = font.LineSpacing * finalFontScale.Y;
                            for(int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                            {
                                // doc 35 sec. 3.5: per-line scroll/mask cull.
                                Vector2 linePosition = drawPosition + new Vector2(0f, lineIndex * lineStep);
                                if(IsTextRunClipped(
                                    elementClip, transform.Rotation, linePosition, elementOriginVector,
                                    finalFontScale, font.MeasureString(lines[lineIndex]).X, lineStep))
                                    continue;

                                sb.DrawString(
                                    font,
                                    lines[lineIndex],
                                    linePosition,
                                    c,
                                    transform.Rotation,
                                    elementOriginVector,
                                    finalFontScale,
                                    SpriteEffects.None,
                                    0f
                                );
                            }
                        }
                    }
                    else if(finalFontScale.X > 0f && finalFontScale.Y > 0f)
                    {
                        // Opt-in alignment / overflow / fit path. The element
                        // rect (elementTopLeft/elementSize) is the alignment
                        // and clipping frame; defaults never enter this branch.
                        if(label.FitToWidth && !label.WrapText)
                        {
                            float availableWidthFontUnits = elementSize.X / finalFontScale.X;
                            float fitFactor = label.GetFitScaleFactor(font, availableWidthFontUnits);
                            if(fitFactor != 1f)
                                finalFontScale *= fitFactor;
                        }

                        float elementWidthFontUnits = elementSize.X / finalFontScale.X;
                        float elementHeightFontUnits = elementSize.Y / finalFontScale.Y;
                        float wrapWidthFontUnits = label.WrapText ? maxWidthFontUnits : 0f;

                        var plan = label.GetRenderPlan(font, label.WrapText, wrapWidthFontUnits,
                            label.TextOverflow, elementWidthFontUnits, elementHeightFontUnits,
                            label.HorizontalAlignment);

                        if(plan.Lines.Length > 0)
                        {
                            float lineStep = font.LineSpacing * finalFontScale.Y;
                            float textWidth = plan.MaxLineWidthFontUnits * finalFontScale.X;
                            float textHeight = plan.Lines.Length * lineStep;
                            Vector2 alignOffset = UILabelTextLayout.ComputeAlignmentOffset(
                                elementSize.X, elementSize.Y, textWidth, textHeight,
                                label.HorizontalAlignment, label.VerticalAlignment);
                            float blockTop = elementTopLeft.Y + alignOffset.Y;

                            for(int lineIndex = 0; lineIndex < plan.Lines.Length; lineIndex++)
                            {
                                var line = plan.Lines[lineIndex];
                                if(string.IsNullOrEmpty(line.Text))
                                    continue;

                                Vector2 lineTopLeft = new Vector2(
                                    elementTopLeft.X + line.OffsetXFontUnits * finalFontScale.X,
                                    blockTop + lineIndex * lineStep);

                                // scroll/mask cull (rotated text keeps the
                                // vertical-only test from the legacy path)
                                if(IsTextRunClipped(
                                    elementClip, transform.Rotation, lineTopLeft, Vector2.Zero,
                                    finalFontScale, font.MeasureString(line.Text).X, lineStep))
                                    continue;

                                if(MathF.Abs(transform.Rotation) > 0.0001f)
                                {
                                    // Position at the element pivot with a
                                    // compensating origin so the aligned
                                    // offset rotates with the element.
                                    Vector2 localOffset = lineTopLeft - drawPosition;
                                    Vector2 origin = new Vector2(
                                        -localOffset.X / finalFontScale.X,
                                        -localOffset.Y / finalFontScale.Y);
                                    sb.DrawString(
                                        font,
                                        line.Text,
                                        drawPosition,
                                        c,
                                        transform.Rotation,
                                        origin,
                                        finalFontScale,
                                        SpriteEffects.None,
                                        0f
                                    );
                                }
                                else
                                {
                                    sb.DrawString(
                                        font,
                                        line.Text,
                                        lineTopLeft,
                                        c,
                                        0f,
                                        Vector2.Zero,
                                        finalFontScale,
                                        SpriteEffects.None,
                                        0f
                                    );
                                }
                            }
                        }
                    }
                }

                // doc 35 sec. 3.4/3.5: widget overlays (progress fill, slider
                // fill, toggle check visual, scrollbar thumb) ride the same
                // SpriteBatch after the element's own sprite/label drew.
                UIWidgetRendering.DrawWidgetOverlays(child, sb, transform, drawPosition, layout, elementClip, this);

                // doc 35 sec. 3.4: the focused element's visible indication —
                // a border through the same sprite path, no parallel renderer.
                if(FocusNavigationEnabled && ReferenceEquals(FocusedElement, child))
                {
                    UIWidgetRendering.DrawBorder(
                        sb,
                        UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice),
                        elementTopLeft, elementSize, FocusBorderThickness,
                        UICanvasGroupComponent.ApplyAlpha(SpriteColor.FromRgb255(FocusBorderColor), groupAlpha));
                }
            }

            // Tooltips are overlays: drawn last so they sit above every child
            // (including dropdown popups/focus borders), still on the same
            // SpriteBatch. Hidden tooltips draw nothing.
            DrawTooltipOverlays(sb, layout, shouldActAsScreenSpace, canvasWorldPos);
        }

        /// <summary>
        /// Draws every visible <see cref="UITooltipComponent"/> on this canvas:
        /// white-pixel background through <see cref="UIWidgetRendering.DrawRect"/>
        /// plus SpriteFont text (missing-glyph safe via the label draw cache).
        /// </summary>
        private void DrawTooltipOverlays(SpriteBatch sb, in UICanvasScreenLayout layout,
            bool shouldActAsScreenSpace, Vector2 canvasWorldPos)
        {
            for(int i = 0; i < ChildElements.Count; i++)
            {
                if(ChildElements[i] is not UITooltipComponent tooltip || tooltip.gameObject == null)
                    continue;
                if(!tooltip.IsTooltipVisible || tooltip.Font == null || string.IsNullOrEmpty(tooltip.Text))
                    continue;
                if(!UIElementVisibility.IsVisible(tooltip))
                    continue;

                var font = tooltip.Font;
                float textScale = UICanvasLayoutMath.ComputeTextScale(
                    tooltip.TextSize, TextScaleBase, TextScaleRelativeToFont, font.LineSpacing);
                Vector2 fontScale = new Vector2(textScale) * layout.Scale;
                if(fontScale.X <= 0f || fontScale.Y <= 0f)
                    continue;

                var lines = tooltip.GetDrawLines(font, textScale, false, 0f);
                string text = lines != null && lines.Length > 0 ? string.Join("\n", lines) : tooltip.Text;
                Vector2 measured = font.MeasureString(text) * fontScale;
                float padding = tooltip.Padding * layout.Scale.X;
                Vector2 topLeft;

                if(tooltip.FollowCursor)
                {
                    topLeft = tooltip.PointerPosition + tooltip.CursorOffset;
                }
                else
                {
                    var tooltipTransform = tooltip.gameObject.GetComponent<TransformComponent>();
                    if(tooltipTransform == null)
                        continue;
                    Vector2 canvasOrigin = shouldActAsScreenSpace ? canvasWorldPos : Vector2.Zero;
                    UICanvasLayoutMath.ResolveElementGeometry(tooltip, tooltipTransform, canvasOrigin, layout,
                        out _, out topLeft, out _);
                }

                float groupAlpha = UICanvasGroupComponent.GetEffectiveAlpha(tooltip);
                var bgSize = new Vector2(
                    measured.X + padding * 2f,
                    measured.Y + padding * 2f);
                Color bgColor = UICanvasGroupComponent.ApplyAlpha(
                    SpriteColor.FromRgb255(tooltip.BackgroundColor),
                    groupAlpha * tooltip.BackgroundOpacity);
                UIWidgetRendering.DrawRect(sb, UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice),
                    topLeft, bgSize, bgColor, null);

                Color textColor = UICanvasGroupComponent.ApplyAlpha(
                    SpriteColor.FromRgb255(tooltip.TextColor), groupAlpha);
                sb.DrawString(font, text, topLeft + new Vector2(padding, padding),
                    textColor, 0f, Vector2.Zero, fontScale, SpriteEffects.None, 0f);
            }
        }

        /// <summary>
        /// Conservative text cull used by the shared scroll-view/mask clip
        /// path: true when the glyph run lies entirely outside the clip rect.
        /// Rotated text keeps the legacy vertical-only test.
        /// </summary>
        private static bool IsTextRunClipped(Rectangle? clip, float rotation, Vector2 position,
            Vector2 originVector, Vector2 fontScale, float measuredWidth, float lineStep)
        {
            if(clip is not Rectangle clipRect)
                return false;

            if(clipRect.Width <= 0 || clipRect.Height <= 0)
                return true;

            if(position.Y + lineStep < clipRect.Top || position.Y > clipRect.Bottom)
                return true;

            if(rotation != 0f)
                return false;

            float left = position.X - originVector.X * fontScale.X;
            float right = left + measuredWidth * fontScale.X;
            return right < clipRect.Left || left > clipRect.Right;
        }

        // BF35: the canvas owns the child labels' SpriteFonts directly (child
        // sprites are their own SpriteComponents and enumerate their own
        // keys). Release drops the fonts and dirties the hierarchy so the next
        // build pass reloads them.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            foreach (var child in ChildElements)
            {
                var label = child.gameObject.GetComponent<LabelComponent>();
                if (label == null || string.IsNullOrWhiteSpace(label.FontAssetPath))
                    continue;

                yield return AssetManager.GetContentRelativePath(label.FontAssetPath, AssetType.Font);
            }
        }

        public void ReleaseLoadedAssets()
        {
            foreach (var child in ChildElements)
            {
                var label = child.gameObject.GetComponent<LabelComponent>();
                if (label != null)
                    label.Font = null;

                // Child sprites are separate components with their own caches.
                if (child.gameObject.HasComponent<SpriteComponent>())
                    child.gameObject.GetComponent<SpriteComponent>()?.ReleaseLoadedAssets();
            }

            // Force the next render pass to rebuild and re-load the fonts.
            MarkHierarchyDirty();
        }
    }
}          

        
     



    