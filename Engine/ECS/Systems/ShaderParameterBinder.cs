using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Engine-set built-in uniform values for one frame. Built-ins are applied
    /// by <see cref="ShaderParameterBinder"/> only when the effect declares the
    /// parameter; they can never be overridden by authored parameter values.
    /// </summary>
    public sealed class ShaderBuiltIns
    {
        /// <summary>Seconds of accumulated frame time (EngineTime, float).</summary>
        public float Time;

        /// <summary>Current render-target size in pixels (EngineScreenSize, float2).</summary>
        public Vector2 ScreenSize;

        /// <summary>
        /// Device viewport origin in bottom-up window coordinates — the same
        /// space SV_POSITION (gl_FragCoord on DesktopGL) reports — so screen
        /// UVs built from Position.xy divide out the letterbox offset
        /// (EngineViewportOrigin, float2). Zero in render-target-bound paths
        /// (the shader preview binds its RT without a viewport offset).
        /// </summary>
        public Vector2 ViewportOrigin;

        /// <summary>
        /// The engine's accumulated lightmap (B5 Tier 2). Applied to the
        /// reserved EngineLightMap sampler when the effect declares it;
        /// null keeps the white fallback so declared-but-unbound effects
        /// render fully lit (locked lighting decision 16).
        /// </summary>
        public Texture2D? LightMap;

        /// <summary>
        /// EngineLightMap is the B5 lighting-renderer sampler name; the engine
        /// binds the accumulated lightmap through the LightMap field above.
        /// </summary>
        public const string LightMapName = "EngineLightMap";
    }

    /// <summary>
    /// Pure canonical batch-group signature for a parameter list: sorted by
    /// name (ordinal), invariant-culture values, texture asset keys included.
    /// Two ShaderComponents with the same effect and the same signature share
    /// one SpriteBatch sub-batch; a differing value (or normal map) splits it.
    /// </summary>
    public static class ShaderParameterSignature
    {
        public static string Compute(IEnumerable<ShaderParameterValue>? parameters)
        {
            if (parameters == null)
                return string.Empty;

            var parts = new List<string>();
            foreach(var parameter in parameters)
            {
                if(parameter == null || string.IsNullOrWhiteSpace(parameter.Name))
                    continue;

                parts.Add(parameter.Name.Trim() + "=" + Format(parameter));
            }

            if(parts.Count == 0)
                return string.Empty;

            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        private static string Format(ShaderParameterValue parameter) => parameter.Kind switch
        {
            ShaderParameterKind.Float => "f:" + parameter.Number.ToString("R", CultureInfo.InvariantCulture),
            ShaderParameterKind.Int => "i:" + ((int)parameter.Number).ToString(CultureInfo.InvariantCulture),
            ShaderParameterKind.Bool => "b:" + (parameter.Number != 0 ? "1" : "0"),
            ShaderParameterKind.Vector2 => "v2:" + FormatVector(parameter.Vector.X, parameter.Vector.Y),
            ShaderParameterKind.Vector3 => "v3:" + FormatVector(parameter.Vector.X, parameter.Vector.Y, parameter.Vector.Z),
            ShaderParameterKind.Color => "c4:" + FormatVector(parameter.Vector.X, parameter.Vector.Y, parameter.Vector.Z, parameter.Vector.W),
            ShaderParameterKind.Vector4 => "v4:" + FormatVector(parameter.Vector.X, parameter.Vector.Y, parameter.Vector.Z, parameter.Vector.W),
            ShaderParameterKind.Texture => "t:" + (parameter.TexturePath ?? string.Empty),
            _ => "f:" + parameter.Number.ToString("R", CultureInfo.InvariantCulture)
        };

        private static string FormatVector(params float[] components)
            => string.Join(",", components.Select(c => c.ToString("R", CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// Applies one ShaderComponent's parameter surface onto a compiled effect:
    /// explicit typed parameters by name → legacy Color/Strength fields →
    /// engine built-ins (last, so they stay engine-authoritative). Parameters
    /// the effect does not declare are skipped silently; type mismatches are
    /// logged and never kill the frame. The same binder drives
    /// <see cref="SpriteRenderSystem"/> and the shader preview so behavior
    /// cannot diverge between the two paths.
    /// </summary>
    public static class ShaderParameterBinder
    {
        public static void Apply(
            Effect? effect,
            IEnumerable<ShaderParameterValue>? parameters,
            IReadOnlyDictionary<string, Texture2D>? textures,
            ShaderBuiltIns? builtIns,
            Vector4? legacyColor = null,
            float? legacyStrength = null,
            Texture2D? fallbackTexture = null)
        {
            if(effect == null)
                return;

            var explicitNames = new HashSet<string>(StringComparer.Ordinal);

            if(parameters != null)
            {
                foreach(var parameter in parameters)
                {
                    if(parameter == null || string.IsNullOrWhiteSpace(parameter.Name))
                        continue;

                    explicitNames.Add(parameter.Name);
                    SetTyped(effect, parameter, textures, fallbackTexture);
                }
            }

            // Legacy Color/Strength fields stay for compatibility; an explicit
            // parameter with the same name overrides them.
            if(!explicitNames.Contains("Color") && legacyColor.HasValue)
                Set(effect.Parameters["Color"], legacyColor.Value, "Color");

            if(!explicitNames.Contains("Strength") && legacyStrength.HasValue)
                Set(effect.Parameters["Strength"], legacyStrength.Value, "Strength");

            if(builtIns != null)
            {
                Set(effect.Parameters["EngineTime"], builtIns.Time, "EngineTime");
                Set(effect.Parameters["EngineScreenSize"], builtIns.ScreenSize, "EngineScreenSize");
                Set(effect.Parameters["EngineViewportOrigin"], builtIns.ViewportOrigin, "EngineViewportOrigin");

                // EngineLightMap (B5 Tier 2): the accumulated lightmap replaces
                // the old contract stub; when nothing was accumulated yet
                // (first frame, lighting system absent) the white fallback
                // keeps declared effects fully lit — locked lighting
                // decision 16. A null bind leaves the sampler untouched.
                var lightMapBind = builtIns.LightMap ?? fallbackTexture;
                if(lightMapBind != null)
                    Set(effect.Parameters[ShaderBuiltIns.LightMapName], lightMapBind, ShaderBuiltIns.LightMapName);
            }
        }

        private static void SetTyped(
            Effect effect,
            ShaderParameterValue parameter,
            IReadOnlyDictionary<string, Texture2D>? textures,
            Texture2D? fallbackTexture)
        {
            var target = effect.Parameters[parameter.Name];
            if(target == null)
                return;

            try
            {
                switch(parameter.Kind)
                {
                    case ShaderParameterKind.Float:
                        target.SetValue(parameter.Number);
                        return;

                    case ShaderParameterKind.Int:
                        target.SetValue((int)parameter.Number);
                        return;

                    case ShaderParameterKind.Bool:
                        target.SetValue(parameter.Number != 0);
                        return;

                    case ShaderParameterKind.Vector2:
                        target.SetValue(new Vector2(parameter.Vector.X, parameter.Vector.Y));
                        return;

                    case ShaderParameterKind.Vector3:
                        target.SetValue(new Vector3(parameter.Vector.X, parameter.Vector.Y, parameter.Vector.Z));
                        return;

                    case ShaderParameterKind.Vector4:
                    case ShaderParameterKind.Color:
                        target.SetValue(parameter.Vector);
                        return;

                    case ShaderParameterKind.Texture:
                        SetTexture(target, parameter, textures, fallbackTexture);
                        return;
                }
            }
            catch(Exception exception)
            {
                Log.Error($"[ShaderParameterBinder] Parameter '{parameter.Name}' could not be set: {exception.Message}");
            }
        }

        private static void SetTexture(
            EffectParameter target,
            ShaderParameterValue parameter,
            IReadOnlyDictionary<string, Texture2D>? textures,
            Texture2D? fallbackTexture)
        {
            Texture2D? texture = null;

            if(textures != null)
            {
                if(!string.IsNullOrEmpty(parameter.TexturePath) && !textures.TryGetValue(parameter.TexturePath!, out texture))
                    texture = null;

                if(texture == null)
                    textures.TryGetValue(parameter.Name, out texture);
            }

            // Unset texture params (and EngineLightMap before B5) fall back to
            // 1x1 white: masks are the common case and black would punch holes.
            if(texture == null)
                texture = fallbackTexture;

            if(texture != null)
                target.SetValue(texture);
        }

        private static void Set(EffectParameter? parameter, object value, string name)
        {
            if(parameter == null)
                return;

            try
            {
                // EffectParameter only exposes typed SetValue overloads —
                // dispatch by the value's runtime type.
                switch(value)
                {
                    case float scalar:
                        parameter.SetValue(scalar);
                        break;

                    case int integer:
                        parameter.SetValue(integer);
                        break;

                    case bool flag:
                        parameter.SetValue(flag);
                        break;

                    case Vector2 vector2:
                        parameter.SetValue(vector2);
                        break;

                    case Vector3 vector3:
                        parameter.SetValue(vector3);
                        break;

                    case Vector4 vector4:
                        parameter.SetValue(vector4);
                        break;

                    case Matrix matrix:
                        parameter.SetValue(matrix);
                        break;

                    case Texture2D texture:
                        parameter.SetValue(texture);
                        break;

                    default:
                        Log.Error($"[ShaderParameterBinder] Parameter '{name}' has an unsupported value type '{value.GetType().Name}'.");
                        break;
                }
            }
            catch(Exception exception)
            {
                Log.Error($"[ShaderParameterBinder] Parameter '{name}' could not be set: {exception.Message}");
            }
        }
    }
}
