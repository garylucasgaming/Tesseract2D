using System;
using System.ComponentModel;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Reflection;
using Engine.Core.Utilities;
using Engine.Core.Runtime;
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

    public class SpriteComponent : GameComponent
    {
         public bool isUI
        {
            get; set;
        } = false;
        private string _texturePath;
        private Color _colour = Color.White;

        // TRAP: Texture2D is a volatile GPU resource. Trying to serialize it deep-scans 
        // XNA internal graphics state and breaks. We ignore this completely and rely 
        // on TexturePath to reconstruct it during asset loading.
        [Browsable(false)]
        
        public Texture2D? Texture
        {
            get; set;
        }

        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                isSpriteLoaded = false;
            }
        }

        [Browsable(false)]
        [IgnoreAttribute]
        public bool isSpriteLoaded { get; set; } = false;

        // The serializer naturally skips MulticastDelegates, but explicitly tagging it keeps intent clear.
        
        public Action<SpriteComponent>? onSpriteChanged;

        // Allows using a single master spritesheet for tiles/items/creatures
        [Browsable(false)]
        public Rectangle? SourceRectangle { get; set; } = null;
        [Browsable(true)]
        public string ? SpriteSheetPath { get; set; }

        /// <summary>
        /// Authored slice into the bound <see cref="SpriteSheetPath"/> sheet
        /// (row-major, 0-based); -1 draws the whole texture.
        /// </summary>
        [Browsable(true)]
        public int SliceIndex { get; set; } = -1;

        /// <summary>
        /// Runtime-only push surface for the animation system: overrides win over
        /// the authored texture/slice without touching serialized state. Cleared
        /// by <see cref="ResetToDefault"/>.
        /// </summary>
        [Browsable(false)]
        [IgnoreAttribute]
        public Texture2D? OverrideTexture { get; set; }

        [Browsable(false)]
        [IgnoreAttribute]
        public Rectangle? OverrideSourceRectangle { get; set; }

        /// <summary>Clears the animation system's runtime overrides.</summary>
        public void ResetToDefault()
        {
            OverrideTexture = null;
            OverrideSourceRectangle = null;
        }

      
        [Browsable(true)]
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

        

        
        public DrawLayer SortingLayer { get; set; } = DrawLayer.Default;

        //  MonoGame depth sorting requires a float between 0.0f and 1.0f
        [Browsable(true)]
        public float LayerDepth { get; set; } = 0.0f;

        [Browsable(true)]
        public SpriteEffects Effects { get; set; } = SpriteEffects.None;

        //Custom pivot overrides for precise tile/grid placement
        [Browsable(true)]
        public bool UseSpriteOrigin { get; set; } = false;

        [Browsable(true)]
        public Vector2 SprteOrigin { get; set; } = Vector2.Zero;


        public void LoadSprite(ContentManager cm)
        {
            if(TexturePath != null)
            {
                Spritesheet? sheet = null;
                if(!string.IsNullOrWhiteSpace(SpriteSheetPath))
                {
                    // Live scene context over the static Current (host-dependent).
                    sheet = Runtime.Spritesheet.TryLoad(cm, SpriteSheetPath, gameObject?.ContextScene?.Context);
                    sheet?.LoadTexture(cm);
                }

                if (sheet is { IsTextureLoaded: true })
                {
                    // The bound sheet is authoritative: its texture fills the
                    // sprite, and an authored SliceIndex cuts one cell out.
                    Texture = sheet.Texture;
                    SourceRectangle = SliceIndex >= 0 ? sheet.CellRectangle(SliceIndex) : null;
                }
                else
                {
                    // Resolve the clean, relative content path (e.g., "Assets/Textures/Enemies/goblin")
                    string relativePath = AssetManager.GetContentRelativePath(TexturePath, AssetType.Texture);

                    // MonoGame handles appending the .xnb extension and finding the file[cite: 18]
                    Texture = cm.Load<Texture2D>(relativePath);
                    SourceRectangle = null;
                }

                isSpriteLoaded = true;
            }
        }
    }
}