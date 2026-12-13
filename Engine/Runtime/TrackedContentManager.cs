using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// BF35: one tracked content asset. Identity (key + type), the live
    /// instance, a rough memory estimate, and the last access time.
    /// </summary>
    public sealed record TrackedAssetInfo(
        string Key,
        Type AssetType,
        object Instance,
        long ApproxBytes,
        DateTime LastAccessUtc);

    /// <summary>
    /// BF35: a <see cref="ContentManager"/> that records every runtime
    /// <c>Load&lt;T&gt;</c> — key, type, instance, estimated bytes, last access —
    /// so the host can report asset counts and sweep assets that no active
    /// scene references anymore at scene boundaries. Instances load and cache
    /// exactly like the stock manager (same service provider and content root,
    /// so sprite/UI passes see the same device); only tracking and per-asset
    /// eviction are new.
    /// </summary>
    /// <remarks>
    /// Stock MonoGame has no per-asset unload: <see cref="ContentManager.Unload"/>
    /// disposes everything at once, and the protected <see cref="LoadedAssets"/>
    /// dictionary would keep re-serving a disposed instance. Eviction therefore
    /// disposes the asset AND removes its cache entry.
    /// Hot-reload throwaway managers (ShaderComponent / LightingSystem fresh
    /// <c>ContentManager</c>s) deliberately stay untracked — their instances
    /// intentionally outlive those one-shot managers.
    /// </remarks>
    public sealed class TrackedContentManager : ContentManager
    {
        // Single-threaded frame-loop assumption, same as the stock manager's
        // per-load usage; no lock is taken around the tracker.
        private readonly Dictionary<string, TrackedAssetInfo> _tracked = new(StringComparer.OrdinalIgnoreCase);

#if KNI
        // Phase 0a KNI spike: KNI's ContentManager has no protected `LoadedAssets` property
        // (MonoGame) — it keeps the cache in the private `_loadedAssets` field instead, so
        // reflect it. The field is already keyed with StringComparer.OrdinalIgnoreCase.
        private static readonly System.Reflection.FieldInfo? s_loadedAssetsField =
            typeof(ContentManager).GetField("_loadedAssets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        private Dictionary<string, object> LoadedAssets =>
            (Dictionary<string, object>)s_loadedAssetsField!.GetValue(this)!;
#endif

        public TrackedContentManager(IServiceProvider serviceProvider, string rootDirectory)
            : base(serviceProvider, rootDirectory)
        {
        }

        /// <summary>Every tracked asset (key, type, instance, estimated bytes, last access).</summary>
        public IReadOnlyList<TrackedAssetInfo> TrackedAssets => _tracked.Values.ToList();

        /// <summary>True once any asset has been tracked.</summary>
        public bool HasTrackedAssets => _tracked.Count > 0;

        /// <summary>Rough sum of the tracked assets' estimated byte sizes.</summary>
        public long TotalApproxBytes => _tracked.Values.Sum(asset => asset.ApproxBytes);

        public override T Load<T>(string assetName)
        {
            var asset = base.Load<T>(assetName);
            Track(assetName, typeof(T), asset!);
            return asset;
        }

        /// <summary>
        /// Test/host seam: records a loaded asset without going through
        /// <see cref="Load{T}"/> (unit tests track stub instances). Repeat
        /// tracking of the same key refreshes the instance and access time.
        /// </summary>
        public void Track(string assetKey, Type assetType, object instance)
        {
            if (string.IsNullOrWhiteSpace(assetKey) || assetType is null || instance is null)
                return;

            var key = NormalizeKey(assetKey);
            _tracked[key] = new TrackedAssetInfo(
                key,
                assetType,
                instance,
                EstimateBytes(instance),
                DateTime.UtcNow);
        }

        /// <summary>
        /// Disposes and evicts a single asset by key (case-insensitive).
        /// Returns false when the key is not tracked.
        /// </summary>
        public bool Evict(string assetKey)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return false;

            if (!_tracked.TryGetValue(NormalizeKey(assetKey), out var info))
                return false;

            Remove(info);
            return true;
        }

        /// <summary>
        /// Mark/sweep: disposes and evicts every tracked asset whose key is NOT
        /// in <paramref name="keepKeys"/>, then logs a summary. Returns the
        /// number of assets swept. Keys match case-insensitively; the keep set
        /// comes from the active scenes' <see cref="Engine.Core.ECS.IAssetUser"/>
        /// enumeration plus any engine-level pins.
        /// </summary>
        public int SweepUnreferenced(ISet<string>? keepKeys, string? reason = null)
        {
            if (_tracked.Count == 0)
                return 0;

            var keep = keepKeys is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(keepKeys, StringComparer.OrdinalIgnoreCase);

            List<TrackedAssetInfo>? swept = null;
            foreach (var info in _tracked.Values)
            {
                if (keep.Contains(info.Key))
                    continue;

                (swept ??= new List<TrackedAssetInfo>()).Add(info);
            }

            if (swept is null || swept.Count == 0)
            {
                Log.Info(
                    $"[Assets] {reason ?? "sweep"}: kept {_tracked.Count} tracked asset(s) (~{FormatBytes(TotalApproxBytes)}); nothing unreferenced.",
                    source: "assets");
                return 0;
            }

            foreach (var info in swept)
                Remove(info);

            var summary = string.Join(
                ", ",
                swept.GroupBy(asset => asset.AssetType.Name)
                    .OrderByDescending(group => group.Count())
                    .Select(group => $"{group.Count()} {group.Key}"));
            var freed = swept.Sum(asset => asset.ApproxBytes);
            Log.Info(
                $"[Assets] {reason ?? "sweep"}: swept {swept.Count} asset(s) (~{FormatBytes(freed)} freed) — {summary}; " +
                $"kept {_tracked.Count} (~{FormatBytes(TotalApproxBytes)}) for the active scene(s).",
                source: "assets");
            return swept.Count;
        }

        private void Remove(TrackedAssetInfo info)
        {
            if (info.Instance is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception exception)
                {
                    Log.Warning($"[Assets] Evicting '{info.Key}' threw during dispose: {exception.Message}");
                }
            }

            // MonoGame caches under a normalized key (lowercased, '/'-separated,
            // ".xnb"-less); match case-insensitively against the real cache keys
            // instead of duplicating the private normalizer. Disposing without
            // evicting would re-serve the disposed instance on the next Load<T>.
            string? cacheKey = null;
            foreach (var candidate in LoadedAssets.Keys)
            {
                if (string.Equals(candidate, info.Key, StringComparison.OrdinalIgnoreCase))
                {
                    cacheKey = candidate;
                    break;
                }
            }

            if (cacheKey is not null && ReferenceEquals(LoadedAssets[cacheKey], info.Instance))
                LoadedAssets.Remove(cacheKey);

            _tracked.Remove(info.Key);
        }

        /// <summary>Mirrors the ContentManager cache-key shape: '/'-separated, ".xnb"-less, lowercase.</summary>
        private static string NormalizeKey(string assetKey)
        {
            var key = assetKey.Replace('\\', '/');
            if (key.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
                key = key[..^4];
            return key.ToLowerInvariant();
        }

        /// <summary>
        /// Rough in-memory estimate. GPU textures are the real pressure, so
        /// Texture2D dominates; audio is estimated as 16-bit stereo PCM at
        /// 44.1 kHz for the clip's duration; unknown types use a flat guess.
        /// Deliberately approximate — the readout says "estimated".
        /// </summary>
        private static long EstimateBytes(object instance)
        {
            switch (instance)
            {
                case Texture2D texture:
                    return Math.Max(64, (long)texture.Width * texture.Height * 4);
                case SoundEffect sound:
                    return Math.Max(64, (long)sound.Duration.TotalSeconds * 44100 * 4);
                case SpriteFont font:
                    return font.Texture is { } atlas
                        ? Math.Max(64, (long)atlas.Width * atlas.Height * 4)
                        : 128 * 1024;
                case Effect:
                    return 128 * 1024;
                default:
                    return 64 * 1024;
            }
        }

        private static string FormatBytes(long bytes)
        {
            return bytes >= 1048576
                ? $"{bytes / 1048576.0:0.0} MB"
                : $"{bytes / 1024.0:0.0} KB";
        }
    }
}
