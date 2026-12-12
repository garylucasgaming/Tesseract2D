using System.Collections.Generic;

namespace Engine.Core.ECS
{
    /// <summary>
    /// BF35: implemented by components and scene-owned services that lazily
    /// load content assets (sprites, effects, light masks, UI fonts, audio
    /// clips, tileset textures). At a scene boundary the host
    /// <list type="bullet">
    /// <item><description>marks every ACTIVE scene's <see cref="EnumerateAssetKeys"/>
    /// (plus engine-level pins),</description></item>
    /// <item><description>sweeps the rest — dispose + evict from the tracked
    /// <c>ContentManager</c>,</description></item>
    /// <item><description>then calls <see cref="ReleaseLoadedAssets"/> on every
    /// registered-but-inactive scene so a later re-activation reloads from disk
    /// instead of serving disposed GPU/audio instances (the lazy-load flags
    /// alone would keep the dangling references alive).</description></item>
    /// </list>
    /// Never called mid-scene — only from <c>GameHost</c>'s scene
    /// unload/switch paths.
    /// </summary>
    public interface IAssetUser
    {
        /// <summary>The content keys this user currently expects to stay alive.</summary>
        IEnumerable<string> EnumerateAssetKeys();

        /// <summary>
        /// Drops cached asset instances and resets the lazy-load flags so the
        /// next load pass re-reads from the ContentManager (or disk, if the
        /// sweep evicted the asset).
        /// </summary>
        void ReleaseLoadedAssets();
    }
}
