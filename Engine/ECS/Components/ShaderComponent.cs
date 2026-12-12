using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Managers;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Applies one compiled .fx effect to the <see cref="SpriteComponent"/> on
    /// the same GameObject. <see cref="EffectPath"/> is an asset key relative to
    /// the project's Effects assets folder ("duotone", or "post/vignette" for a
    /// nested file) — the same form <c>AssetManager.GetAvailableKeys</c> and the
    /// Inspector asset picker produce; <see cref="LoadEffect"/> prepends the
    /// Effects subfolder via <c>AssetManager.GetContentRelativePath</c>.
    /// Parameter fields (<see cref="Color"/>, <see cref="Strength"/>) map by name
    /// to effect parameters; a parameter missing from the effect is skipped
    /// gracefully. One effect per component — no chaining; combine the desired
    /// effects into a single uber-shader.
    /// </summary>
    public class ShaderComponent : GameComponent, IAssetUser
    {
        // Effect is a volatile GPU resource owned by the ContentManager. It is
        // never serialized — the instance is rebuilt from EffectPath during
        // asset loading (same rule as SpriteComponent.Texture).
        [HideInInspector]
        [IgnoreAttribute]
        public Effect? Effect { get; set; }

        [HideInInspector]
        [IgnoreAttribute]
        public bool isEffectLoaded { get; set; } = false;

        private string _effectPath = string.Empty;
        private volatile bool _forceFreshLoad;

        /// <summary>Asset key of the effect; empty disables this component.</summary>
        [AssetRef(typeof(Effect))]
        [HelpBox("Asset key relative to the project's Effects folder, e.g. \"Effects/duotone\".")]
        public string EffectPath
        {
            get => _effectPath;
            set
            {
                _effectPath = value ?? string.Empty;
                ReleaseEffect();
            }
        }

        /// <summary>
        /// RGBA tint mapped to the effect parameter "Color" when the effect has one.
        /// </summary>
        [ColorPicker]
        public Vector4 Color { get; set; } = Vector4.One;

        /// <summary>
        /// 0 (no effect) to 1 (full) demo scalar mapped to the effect parameter
        /// "Strength" when the effect has one.
        /// </summary>
        [Range(0, 1, 0.01f)]
        [Precision(2)]
        public float Strength { get; set; } = 1f;

        /// <summary>
        /// Explicit typed shader parameters (JuiceFX). Applied by
        /// <see cref="Engine.Core.ECS.Systems.ShaderParameterBinder"/> after the
        /// legacy Color/Strength fields, so a same-named explicit parameter
        /// overrides them. The list is plain serialized state; mutate it
        /// through <see cref="AddParameter"/>/<see cref="RemoveParameter"/>/
        /// <see cref="ClearParameters"/>/<see cref="SetParameters"/>, or call
        /// <see cref="MarkParametersDirty"/> after editing it in place, so the
        /// lazy batch-group signature re-computes. Hidden from the generic
        /// Inspector schema (collections are not editable in React); the
        /// dedicated Shader Parameters section renders it instead.
        /// </summary>
        [HideInInspector]
        public List<ShaderParameterValue> Parameters { get; set; } = new();

        private string _signatureCache = string.Empty;
        private long _signatureVersion = -1;
        private long _parametersVersion;

        // Texture2D instances for Texture-kind parameters, keyed by asset key.
        // Loaded through the ContentManager in LoadEffect (never serialized);
        // cleared whenever the effect is released or hot-reloaded.
        private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.Ordinal);

        /// <summary>
        /// Canonical batch-group signature (effect-agnostic part) of the
        /// explicit parameters: sorted, invariant-culture, texture keys
        /// included. Computed lazily and invalidated on any tracked Parameters
        /// mutation; identical values keep sprites in one batch.
        /// </summary>
        public string GetParameterSignature()
        {
            if(_signatureVersion != _parametersVersion)
            {
                _signatureCache = Engine.Core.ECS.Systems.ShaderParameterSignature.Compute(Parameters);
                _signatureVersion = _parametersVersion;
            }

            return _signatureCache;
        }

        /// <summary>Invalidates the cached batch-group signature.</summary>
        public void MarkParametersDirty()
        {
            _parametersVersion++;
        }

        public void AddParameter(ShaderParameterValue parameter)
        {
            if(parameter == null)
                return;

            Parameters.Add(parameter);
            MarkParametersDirty();
        }

        public bool RemoveParameter(string name)
        {
            var removed = Parameters.RemoveAll(p => string.Equals(p.Name, name, StringComparison.Ordinal)) > 0;
            if(removed)
                MarkParametersDirty();

            return removed;
        }

        public void ClearParameters()
        {
            if(Parameters.Count == 0)
                return;

            Parameters.Clear();
            MarkParametersDirty();
        }

        public void SetParameters(IEnumerable<ShaderParameterValue>? parameters)
        {
            Parameters = parameters?.ToList() ?? new List<ShaderParameterValue>();
            MarkParametersDirty();
        }

        /// <summary>
        /// Loads the compiled effect through the ContentManager (which caches per
        /// asset key, so repeated calls are dictionary hits). Missing/broken
        /// assets degrade to "no effect" instead of throwing.
        /// </summary>
        public void LoadEffect(ContentManager cm)
        {
            if(isEffectLoaded)
                return;

            if(string.IsNullOrWhiteSpace(EffectPath))
            {
                Effect = null;
                isEffectLoaded = true;
                return;
            }

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(EffectPath, AssetType.Effect);

                if(_forceFreshLoad)
                {
                    _forceFreshLoad = false;

                    // Hot reload (Phase 4): the game's long-lived ContentManager
                    // caches each asset per key, so a plain re-load after a
                    // content rebuild would re-serve the stale instance. A
                    // one-shot sibling ContentManager (same root and service
                    // provider, therefore the same device and content root)
                    // reads the freshly rebuilt .mgfx and yields a new Effect
                    // instance. The instance outlives the throwaway
                    // ContentManager: MonoGame only disposes cached assets on
                    // an explicit Unload(), which is never called here.
                    var fresh = new ContentManager(cm.ServiceProvider, cm.RootDirectory);
                    Effect = fresh.Load<Effect>(relativePath);
                }
                else
                {
                    Effect = cm.Load<Effect>(relativePath);
                }
            }
            catch(Exception exception)
            {
                Log.Error($"[ShaderComponent] Failed to load effect '{EffectPath}': {exception.Message}");
                Effect = null;
            }

            LoadTextureParameters(cm);
            isEffectLoaded = true;
        }

        /// <summary>
        /// Loads Texture2D instances for Texture-kind parameters through the
        /// ContentManager (which caches per asset key). Texture paths are asset
        /// keys relative to the project's Textures assets folder; a missing or
        /// broken texture is logged and skipped — the binder then falls back to
        /// a 1x1 white texture instead of sampling garbage. Loaded textures
        /// live in a non-serialized side cache; hot reload clears it together
        /// with the effect.
        /// </summary>
        private void LoadTextureParameters(ContentManager cm)
        {
            foreach(var parameter in Parameters)
            {
                if(parameter == null || parameter.Kind != ShaderParameterKind.Texture)
                    continue;

                var path = parameter.TexturePath;
                if(string.IsNullOrWhiteSpace(path))
                    continue;

                if(_textures.ContainsKey(path))
                    continue;

                try
                {
                    var relativePath = AssetManager.GetContentRelativePath(path, AssetType.Texture);
                    _textures[path] = cm.Load<Texture2D>(relativePath);
                }
                catch(Exception exception)
                {
                    Log.Error($"[ShaderComponent] Failed to load texture parameter '{parameter.Name}' ('{path}'): {exception.Message}");
                }
            }
        }

        /// <summary>
        /// Loaded GPU textures for Texture-kind parameters, keyed by asset key
        /// (and by parameter name only when the binder could not resolve the
        /// key). Consumed by <see cref="Engine.Core.ECS.Systems.ShaderParameterBinder"/>.
        /// </summary>
        public IReadOnlyDictionary<string, Texture2D> GetLoadedTextures() => _textures;

        /// <summary>
        /// Hot-swap hook (preview tool / live scene reload): installs an
        /// externally rebuilt Effect instance without touching the serialized
        /// <see cref="EffectPath"/>. The next render pass rebinds it and
        /// re-applies the parameter values.
        /// </summary>
        public void SetEffectInstance(Effect? effect)
        {
            Effect = effect;
            isEffectLoaded = effect != null;
        }

        /// <summary>Drops the bound instance so the next asset pass reloads it from disk.</summary>
        public void ReleaseEffect()
        {
            Effect = null;
            isEffectLoaded = false;
            _textures.Clear();
            MarkLoadVersionDirty();
        }

        /// <summary>
        /// Hot-reload hook (Phase 4): drops the cached instance and makes the
        /// next <see cref="LoadEffect"/> bypass the ContentManager's per-key
        /// cache, so a rebuilt <c>.mgfx</c> yields a fresh Effect instance.
        /// Serialized parameter values (<see cref="Color"/>, <see cref="Strength"/>)
        /// and the <see cref="EffectPath"/> binding are untouched — the reload
        /// preserves them, exactly like <see cref="SetEffectInstance"/>.
        /// </summary>
        public void QueueHotReload()
        {
            Effect = null;
            isEffectLoaded = false;
            _forceFreshLoad = true;
            // Reloaded textures must also bypass the ContentManager cache: the
            // side cache is cleared together with the effect, and the next
            // LoadEffect pass re-reads the freshly rebuilt assets. Authored
            // parameter values (including Parameters) are untouched.
            _textures.Clear();
            MarkLoadVersionDirty();
        }

        // BF35: effect key + Texture-kind parameter keys. The hot-reload
        // throwaway ContentManager (see LoadEffect) stays untracked on
        // purpose; only the long-lived manager's assets count.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            if (!string.IsNullOrWhiteSpace(EffectPath))
                yield return AssetManager.GetContentRelativePath(EffectPath, AssetType.Effect);

            foreach (var parameter in Parameters)
            {
                if (parameter == null || parameter.Kind != ShaderParameterKind.Texture)
                    continue;

                if (string.IsNullOrWhiteSpace(parameter.TexturePath))
                    continue;

                yield return AssetManager.GetContentRelativePath(parameter.TexturePath, AssetType.Texture);
            }
        }

        public void ReleaseLoadedAssets()
        {
            Effect = null;
            isEffectLoaded = false;
            _textures.Clear();
            MarkLoadVersionDirty();
        }

        // Load-gating companion to SpriteComponent's bump: the shader half of
        // the load pass is gated by the same scene version, so every path that
        // drops the loaded effect must force the pass to re-run.
        private void MarkLoadVersionDirty()
        {
            gameObject?.ContextScene?.Systems?.MarkContentLoadDirty();
        }
    }
}
