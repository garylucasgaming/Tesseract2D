using System;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Storage kind of one explicit <see cref="ShaderParameterValue"/>.
    /// </summary>
    public enum ShaderParameterKind
    {
        Float,
        Int,
        Bool,
        Vector2,
        Vector3,
        Vector4,
        Color,
        Texture
    }

    /// <summary>
    /// One typed, explicit shader parameter authored on a
    /// <see cref="ShaderComponent"/>. Values are plain state: <see cref="Number"/>
    /// backs Float/Int/Bool, <see cref="Vector"/> backs Vector2/3/4/Color and
    /// <see cref="TexturePath"/> backs Texture (asset key relative to the
    /// project's Textures assets folder). The GPU-facing Texture2D instance is
    /// never stored here — <see cref="ShaderComponent.LoadEffect"/> loads it
    /// through the ContentManager.
    /// </summary>
    public sealed class ShaderParameterValue
    {
        /// <summary>Parameter name; a valid HLSL identifier, unique per component.</summary>
        public string Name = string.Empty;

        public ShaderParameterKind Kind;

        /// <summary>Float/Int/Bool value (Bool: non-zero is true).</summary>
        public float Number;

        /// <summary>Vector2/3/4/Color value (xyzw).</summary>
        public Vector4 Vector = Vector4.Zero;

        /// <summary>Texture asset key relative to Textures; null for non-texture kinds.</summary>
        public string? TexturePath;
    }
}
