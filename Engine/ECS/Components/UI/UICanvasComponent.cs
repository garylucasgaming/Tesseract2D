using Engine.Core.Serialization;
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
        // runs. Only the font loop is gated — the BF29 rebuild path still needs
        // the full ReloadChildren/sprite-push work every rebuild.
        private int _lastFontSweptLoadVersion = -1;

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
            // counter — a rebuild alone no longer re-sweeps every child's font;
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

                //loads spritefonts
                if(child.gameObject.HasComponent<LabelComponent>())
                {
                    var label = child.gameObject.GetComponent<LabelComponent>();
                    if(label != null && fontSweepDue)
                    {
                        try
                        {
                            // Load the SpriteFont using ContentManager (pass path relative to content or asset root)
                            string relativePath = AssetManager.GetContentRelativePath(label.FontAssetPath, AssetType.Font);

                            label.Font = cm.Load<SpriteFont>(relativePath);
                        }
                        catch(Exception ex)
                        {
                            Log.Error($"[UI Error] Failed to load SpriteFont from path '{label.FontAssetPath}': {ex.Message}");
                            fontLoadFailed = true;
                        }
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
            // tree). Any drift — child added/removed/reparented/destroyed —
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
                    signature = signature * 31 + (child.HasComponent<UIElementComponent>() ? 1 : 0);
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
            bool shouldActAsScreenSpace = (Space == UISpace.Screen) &&
                (gameObject?.ContextScene?.Context.PlayState ?? false);
            var canvasTransform = gameObject.GetComponent<TransformComponent>();

            if(canvasTransform != null)
            {
                if(Space == UISpace.Screen)
                {
                    var viewport = sb.GraphicsDevice.Viewport;
                    canvasTransform.SizeX = viewport.Width/4;
                    canvasTransform.SizeY = viewport.Height/4;
                }
            }

            Vector2 canvasWorldPos = canvasTransform != null ? canvasTransform.WorldPosition : Vector2.Zero;

            foreach(var child in ChildElements)
            {
                if(child == null || child.gameObject == null)
                    continue;

                var transform = child.gameObject.GetComponent<TransformComponent>();
                if(transform == null)
                    continue; // Safely check transform once at the top

                Vector2 drawPosition = shouldActAsScreenSpace
                            ? transform.WorldPosition - canvasWorldPos
                            : transform.WorldPosition;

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
                        Vector3 sv = sprite.Colour;
                        Color c = new Color(sv.X, sv.Y, sv.Z);

                        Vector2 rawDimension = sourceRectangle.HasValue
                            ? new Vector2(sourceRectangle.Value.Width, sourceRectangle.Value.Height)
                            : new Vector2(texture.Width, texture.Height);

                        // Check for valid dimensions before drawing, but don't use 'continue' here!
                        if(rawDimension.X != 0 && rawDimension.Y != 0)
                        {
                            Vector2 baseScale = new Vector2(
                                transform.SizeX / rawDimension.X,
                                transform.SizeY / rawDimension.Y
                            );

                            Vector2 finalScale = baseScale * transform.Scale;

                            sb.Draw(
                                texture,
                                drawPosition,
                                sourceRectangle,
                                c,
                                transform.Rotation,
                                transform.OriginVector,
                                finalScale,
                                sprite.Effects,
                                sprite.LayerDepth
                            );
                        }
                    }
                }

                // 2. Render Labels (Now safely outside the sprite check)
                if(child.gameObject.HasComponent<LabelComponent>())
                {
                    var label = child.gameObject.GetComponent<LabelComponent>();
                    if(label.Font != null)
                    {
                        Color c = new Color(label.TextColor.X, label.TextColor.Y, label.TextColor.Z);
                        float baseFontSize = 48f; // Assuming 48 is the base size for scaling
                        float textScale = label.TextSize / baseFontSize;
                        Vector2 finalFontScale = new Vector2(textScale) * transform.Scale;
                        sb.DrawString(
                            label.Font,
                            label.Text,
                            drawPosition,
                            c,
                            transform.Rotation,
                            transform.OriginVector,
                            finalFontScale,
                            SpriteEffects.None,
                            0f
                        );
                    }
                }
            }
        }

        // BF35: the canvas owns the child labels' SpriteFonts directly (child
        // sprites are their own SpriteComponents and enumerate their own
        // keys). Release drops the fonts and dirties the hierarchy so the next
        // build pass reloads them.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            foreach (var child in ChildElements)
            {
                if (!child.gameObject.HasComponent<LabelComponent>())
                    continue;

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
                if (child.gameObject.HasComponent<LabelComponent>())
                {
                    var label = child.gameObject.GetComponent<LabelComponent>();
                    if (label != null)
                        label.Font = null;
                }

                // Child sprites are separate components with their own caches.
                if (child.gameObject.HasComponent<SpriteComponent>())
                    child.gameObject.GetComponent<SpriteComponent>()?.ReleaseLoadedAssets();
            }

            // Force the next render pass to rebuild and re-load the fonts.
            MarkHierarchyDirty();
        }
    }
}          

        
     



    