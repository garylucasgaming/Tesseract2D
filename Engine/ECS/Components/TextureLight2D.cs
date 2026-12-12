using System;
using System.Collections.Generic;
using System.ComponentModel;
using Engine.Core.ECS.Attributes;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Tier 1 texture light: a grayscale PNG mask drawn over the light's
    /// radius (white = full light, black = none), rotated by the entity
    /// transform. Unlike the point/spot gradients nothing is generated at
    /// runtime — the mask is an asset texture, so the LightingSystem draws
    /// it directly and never adds it to its gradient cache.
    /// </summary>
    public class TextureLight2D : GameComponent, ILight2D, IAssetUser
    {
        /// <summary>Light tint (0–1 RGB).</summary>
        [ColorPicker]
        public Vector3 Color { get; set; } = Vector3.One;

        /// <summary>Multiplier on the light's contribution.</summary>
        [Range(0f, 8f, 0.05f)]
        public float Intensity { get; set; } = 1f;

        /// <summary>Extent in world units (the mask is drawn across twice this).</summary>
        [Range(0f, 4096f, 1f)]
        public float Radius { get; set; } = 256f;

        /// <summary>Static lights skip re-accumulation until dirtied (moved, edited or enabled-toggled).</summary>
        public bool Static { get; set; }

        /// <summary>Additive lights glow on top of the lightmap; multiplicative lights multiply their region into it.</summary>
        [EnumButtons]
        public LightBlendMode BlendMode { get; set; } = LightBlendMode.Additive;

        /// <summary>Inert for texture lights: the CPU footprint / 1D-map shadow path is built for point/spot gradients only.</summary>
        public bool CastShadows { get; set; }

        /// <summary>Serialized now; evaluated in Phase 2. Empty = no modulation.</summary>
        [Curve]
        public string ModulationCurve { get; set; } = string.Empty;

        [EnumButtons]
        public LightModulationMode ModulationMode { get; set; } = LightModulationMode.Intensity;

        // The shared ILight2D surface requires FalloffPower, but a texture
        // light's falloff is authored into the mask; the field stays inert
        // (it exists so the snapshot/classification code can read every
        // light through one interface).
        [HideInInspector]
        public float FalloffPower { get; set; } = 1f;

        /// <summary>
        /// Content-relative path to the grayscale mask: white = full light,
        /// black = no light. Alpha is ignored (the lightmap accumulation
        /// blends ignore it).
        /// </summary>
        [Header("Texture")]
        [AssetRef(typeof(Texture2D))]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                IsTextureLoaded = false;
                // Clearing/changing the path drops the stale GPU texture; the
                // next LoadTexture repopulates it (or leaves the light null
                // and skipped).
                Texture = null;
            }
        }
        private string? _texturePath;

        // TRAP: Texture2D is a volatile GPU resource. Trying to serialize it deep-scans
        // XNA internal graphics state and breaks. We ignore this completely and rely
        // on TexturePath to reconstruct it during asset loading.
        [HideInInspector]
        [IgnoreAttribute]
        public Texture2D? Texture { get; set; }

        [IgnoreAttribute]
        public bool IsTextureLoaded { get; set; } = false;

        /// <summary>
        /// Loads the mask texture from the project content (same pass as
        /// SpriteComponent.LoadSprite). A missing/broken path logs the error
        /// and leaves Texture null — the light is skipped at draw time, it
        /// never throws.
        /// </summary>
        public void LoadTexture(ContentManager cm)
        {
            if(IsTextureLoaded)
                return;

            if(string.IsNullOrWhiteSpace(TexturePath))
            {
                // Nothing authored yet; a later TexturePath assignment resets
                // this flag through the setter.
                IsTextureLoaded = true;
                return;
            }

            try
            {
                // Resolve the clean, relative content path (e.g., "Assets/Textures/Lights/softglow").
                string relativePath = AssetManager.GetContentRelativePath(TexturePath!, AssetType.Texture);
                Texture = cm.Load<Texture2D>(relativePath);
            }
            catch(Exception exception)
            {
                Log.Error($"[TextureLight2D] Failed to load light mask '{TexturePath}': {exception.Message}");
                Texture = null;
            }

            IsTextureLoaded = true;
        }

        // BF35: light-mask key + release for the scene-boundary sweep.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            if (!string.IsNullOrWhiteSpace(TexturePath))
                yield return AssetManager.GetContentRelativePath(TexturePath, AssetType.Texture);
        }

        public void ReleaseLoadedAssets()
        {
            Texture = null;
            IsTextureLoaded = false;
        }
    }
}
