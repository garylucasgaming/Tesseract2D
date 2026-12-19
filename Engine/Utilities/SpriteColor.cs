using System;
using Microsoft.Xna.Framework;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Centralized conversion from the engine's serialized 0–255 byte RGB color
    /// contract (<see cref="Engine.Core.ECS.Components.SpriteComponent.Colour"/>,
    /// map tints, unit row tints) to the normalized 0–1 floats MonoGame's
    /// <see cref="Color(float, float, float)"/> constructor expects. That ctor
    /// multiplies each channel by 255 and clamps, so byte-backed values such as
    /// (255, 118, 105) passed directly saturate to white and lose the authored
    /// tint. World, UI, and raycast renderers must all route sprite tints
    /// through this helper instead of constructing <see cref="Color"/> from the
    /// raw Vector3.
    /// </summary>
    public static class SpriteColor
    {
        /// <summary>Converts 0–255 byte-space RGB into a normalized render Color (full alpha).</summary>
        public static Color FromRgb255(float r, float g, float b)
            => new(
                (byte)Math.Clamp(r, 0f, 255f),
                (byte)Math.Clamp(g, 0f, 255f),
                (byte)Math.Clamp(b, 0f, 255f));

        /// <summary>Converts a 0–255 byte-space RGB triple into a normalized render Color (full alpha).</summary>
        public static Color FromRgb255(Vector3 rgb)
            => FromRgb255(rgb.X, rgb.Y, rgb.Z);
    }
}
