using System;
using System.Collections.Generic;
using System.ComponentModel;
using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Reflection;
using Engine.Core.Utilities;
using Engine.Core.Runtime;
using Engine.Core.ECS.Managers;
using Microsoft.Xna.Framework.Content; // Added for [GISMIgnore]

namespace Engine.Core.ECS.Components
{


   
    public enum DrawLayer
    {
        Background = 0,
        Default = 1,
        Foreground = 2,
        UI = 3
    }

    public class SpriteComponent : GameComponent, IAssetUser
    {
        [DisplayName("Is UI")]
         public bool isUI
        {
            get; set;
        } = false;
        private string _texturePath;
        private string? _normalMapPath;
        private Color _colour = Color.White;

        // TRAP: Texture2D is a volatile GPU resource. Trying to serialize it deep-scans 
        // XNA internal graphics state and breaks. We ignore this completely and rely 
        // on TexturePath to reconstruct it during asset loading.
        [HideInInspector]
        [IgnoreAttribute]
        public Texture2D? Texture
        {
            get; set;
        }

        [Header("Texture")]
        [AssetRef(typeof(Texture2D))]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                isSpriteLoaded = false;
                // Load-gating: a changed texture key must force the next
                // load pass to run even though the version comparison is
                // content-agnostic.
                MarkLoadVersionDirty();
            }
        }

        // Tier 2 lighting (LIGHTING_PLAN.md decision 7): optional tangent-space
        // normal map drawn into the LightingSystem's screen-space normals render
        // target. RGB-direct unpack (decision 13); textures whose path contains
        // "normal" import without alpha premultiplication (DynamicBuilder), so
        // semi-transparent regions keep raw normal directions.
        [Header("Normal Map")]
        [AssetRef(typeof(Texture2D))]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? NormalMapPath
        {
            get => _normalMapPath;
            set
            {
                _normalMapPath = value;
                isNormalMapLoaded = false;
                MarkLoadVersionDirty();
                // Clearing/changing the path drops the stale GPU texture; the
                // next LoadSprite repopulates it (or leaves flat normals).
                NormalMap = null;
            }
        }

        // TRAP: same GPU-resource rule as Texture — never serialized; rebuilt
        // from NormalMapPath during asset loading.
        [HideInInspector]
        [IgnoreAttribute]
        public Texture2D? NormalMap { get; set; }

        [IgnoreAttribute]
        public bool isNormalMapLoaded { get; set; } = false;

        [IgnoreAttribute]
        public bool isSpriteLoaded { get; set; } = false;

        // Runtime-only callback: explicitly ignored so the serializer never
        // warns about it (it does not naturally skip delegates on export).
        [HideInInspector]
        [IgnoreAttribute]
        public Action<SpriteComponent>? onSpriteChanged;

        // Allows using a single master spritesheet for tiles/items/creatures
        [HideInInspector]
        public Rectangle? SourceRectangle { get; set; } = null;

        [AssetRef(typeof(Spritesheet))]
        public string ? SpriteSheetPath { get; set; }

        /// <summary>
        /// Authored slice into the bound <see cref="SpriteSheetPath"/> sheet
        /// (row-major, 0-based); -1 draws the whole texture.
        /// </summary>
        [Min(-1)]
        public int SliceIndex { get; set; } = -1;

        /// <summary>
        /// Runtime-only push surface for the animation system: overrides win over
        /// the authored texture/slice without touching serialized state. Cleared
        /// by <see cref="ResetToDefault"/>.
        /// </summary>
        [IgnoreAttribute]
        public Texture2D? OverrideTexture { get; set; }

        [IgnoreAttribute]
        public Rectangle? OverrideSourceRectangle { get; set; }

        /// <summary>Clears the animation system's runtime overrides.</summary>
        public void ResetToDefault()
        {
            OverrideTexture = null;
            OverrideSourceRectangle = null;
        }

        // Load-gating: a (re)enabled sprite may need its assets (re)loaded, so
        // enabling bumps the scene's load version like a key change does.
        public override void OnEnabled()
        {
            base.OnEnabled();
            MarkLoadVersionDirty();
        }

        // Bumps the owning scene's load version (SystemsManager.ContentLoadVersion)
        // so SpriteRenderSystem.LoadSprites re-runs its pass. No-op when the
        // component is not attached to a scene yet (pre-attach construction /
        // deserialization) — the AddComponent registration bump covers that.
        private void MarkLoadVersionDirty()
        {
            gameObject?.ContextScene?.Systems?.MarkContentLoadDirty();
        }

      
        [Range(0, 255, 1)]
        [VectorLabels("R", "G", "B")]
        public Vector3 Colour {
            get
            {
               var c = new Vector3(_colour.R, _colour.G, _colour.B);
                return c;
            }
            set
            {

                
                _colour.R = (byte)value.X;
                _colour.G = (byte) value.Y;
                _colour.B = (byte) value.Z;
            } 
        }

        

        
        [EnumButtons]
        public DrawLayer SortingLayer { get; set; } = DrawLayer.Default;

        //  MonoGame depth sorting requires a float between 0.0f and 1.0f
        [Range(0, 1, 0.01f)]
        [Precision(2)]
        public float LayerDepth { get; set; } = 0.0f;

        [FlagsMask]
        public SpriteEffects Effects { get; set; } = SpriteEffects.None;

        //Custom pivot overrides for precise tile/grid placement
        public bool UseSpriteOrigin { get; set; } = false;

        public Vector2 SprteOrigin { get; set; } = Vector2.Zero;


        public void LoadSprite(ContentManager cm)
        {
            // A bound sheet loads first regardless of TexturePath so a
            // sheet-only sprite (no flat texture) still renders.
            Spritesheet? sheet = null;
            if(!string.IsNullOrWhiteSpace(SpriteSheetPath))
            {
                // Live scene context over the static Current (host-dependent).
                sheet = Runtime.Spritesheet.TryLoad(cm, SpriteSheetPath, gameObject?.ContextScene?.Context);
                if(sheet != null)
                {
                    try
                    {
                        sheet.LoadTexture(cm);
                    }
                    catch(Exception exception)
                    {
                        // The .sprsheet parsed but its texture is missing or
                        // unbuilt: degrade to the flat texture / retry instead
                        // of throwing out of the load pass (an exception here
                        // used to abort the whole sprite sweep every frame).
                        Log.Error($"[SpriteComponent] Sheet '{SpriteSheetPath}' texture failed to load: {exception.Message}");
                        sheet = null;
                    }
                }
            }

            if (sheet is { IsTextureLoaded: true })
            {
                // The bound sheet is authoritative: its texture fills the
                // sprite, and the slice cuts one cell out (-1 = first cell).
                Texture = sheet.Texture;
                SourceRectangle = null;
                try
                {
                    SourceRectangle = sheet.CellRectangle(Math.Max(0, SliceIndex));
                }
                catch(Exception exception)
                {
                    Log.Warning($"[SpriteComponent] Slice {SliceIndex} out of range for sheet '{SpriteSheetPath}' ({exception.Message}); rendering full texture.");
                }

                isSpriteLoaded = true;
            }
            else if(TexturePath != null)
            {
                if(sheet != null)
                {
                    // The bound sheet failed to load; degrade to the flat
                    // texture when one is authored, never throw out of here.
                    Log.Warning($"[SpriteComponent] Sheet '{SpriteSheetPath}' failed to load; falling back to texture '{TexturePath}'.");
                }

                // Resolve the clean, relative content path (e.g., "Assets/Textures/Enemies/goblin")
                string relativePath = AssetManager.GetContentRelativePath(TexturePath, AssetType.Texture);

                // MonoGame handles appending the .xnb extension and finding the file[cite: 18]
                Texture = cm.Load<Texture2D>(relativePath);
                SourceRectangle = null;

                isSpriteLoaded = true;
            }

            // Sheet-only sprite whose sheet failed and no flat texture authored:
            // isSpriteLoaded stays false on purpose — the render system's load
            // pass retries it (see SpriteRenderSystem.LoadSprites) so a
            // transient failure (host swap, content root not ready yet)
            // self-heals instead of leaving the sprite invisible forever.

            // Tier 2: the normal map loads alongside the sprite so the
            // LightingSystem normals pass can pick it up the same frame. A
            // missing/broken normal map degrades to "flat normals" (logged),
            // never kills the sprite.
            if(!string.IsNullOrWhiteSpace(NormalMapPath) && !isNormalMapLoaded)
            {
                try
                {
                    string normalRelativePath = AssetManager.GetContentRelativePath(NormalMapPath!, AssetType.Texture);
                    NormalMap = cm.Load<Texture2D>(normalRelativePath);
                }
                catch(Exception exception)
                {
                    Log.Error($"[SpriteComponent] Failed to load normal map '{NormalMapPath}': {exception.Message}");
                    NormalMap = null;
                }

                isNormalMapLoaded = true;
            }
        }

        // BF35: the scene-boundary asset sweep enumerates this sprite's content
        // keys (sprite texture + normal map) and drops the cached instances so
        // a re-activation reloads instead of serving disposed GPU textures.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            if (!string.IsNullOrWhiteSpace(TexturePath))
                yield return AssetManager.GetContentRelativePath(TexturePath, AssetType.Texture);

            if (!string.IsNullOrWhiteSpace(NormalMapPath))
                yield return AssetManager.GetContentRelativePath(NormalMapPath, AssetType.Texture);
        }

        public void ReleaseLoadedAssets()
        {
            Texture = null;
            SourceRectangle = null;
            isSpriteLoaded = false;
            NormalMap = null;
            isNormalMapLoaded = false;
            // Scene-boundary asset sweep: the released textures must be
            // re-fetched by the next load pass.
            MarkLoadVersionDirty();
        }
    }
}