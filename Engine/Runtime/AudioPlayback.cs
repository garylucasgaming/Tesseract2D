using Engine.Core.ECS;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using System.Collections.Generic;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// One playable voice over a loaded clip. AudioSystem drives this seam so the
    /// lifecycle can be tested without an audio device; the MonoGame adapter wraps
    /// a <see cref="SoundEffectInstance"/> and disposes only the instance — the
    /// clip itself stays owned by the <see cref="ContentManager"/>.
    /// </summary>
    public interface IAudioPlayback : IDisposable
    {
        float Volume { get; set; }

        float Pitch { get; set; }

        /// <summary>Stereo pan: -1 full left, 0 center, 1 full right.</summary>
        float Pan { get; set; }

        bool IsLooping { get; set; }

        bool IsPlaying { get; }

        void Play();

        void Stop();
    }

    /// <summary>
    /// Loads clips by content key and hands out fresh playback voices. The
    /// ContentManager caches the <see cref="SoundEffect"/> itself, so repeated
    /// instance creation stays cheap and the loaded asset is never disposed here.
    /// </summary>
    public interface IAudioClipBank
    {
        IAudioPlayback CreateInstance(string assetKey);

        /// <summary>
        /// Whether the bank can hand out instances right now. The content-backed
        /// bank needs a ContentManager, which the host render pass sets — on a
        /// freshly swapped host the update can run before the first render, so
        /// callers skip loading this frame (retry next Update) instead of
        /// failing the whole scene update.
        /// </summary>
        bool CanCreateInstance => true;
    }

    /// <summary>
    /// MonoGame-backed playback over a <see cref="SoundEffectInstance"/>.
    /// </summary>
    public sealed class SoundEffectPlayback : IAudioPlayback
    {
        private readonly SoundEffectInstance _instance;

        public SoundEffectPlayback(SoundEffectInstance instance)
        {
            _instance = instance ?? throw new ArgumentNullException(nameof(instance));
        }

        public float Volume
        {
            get => _instance.Volume;
            set => _instance.Volume = Math.Clamp(value, 0f, 1f);
        }

        public float Pitch
        {
            get => _instance.Pitch;
            set => _instance.Pitch = Math.Clamp(value, -1f, 1f);
        }

        public float Pan
        {
            get => _instance.Pan;
            set => _instance.Pan = Math.Clamp(value, -1f, 1f);
        }

        public bool IsLooping
        {
            get => _instance.IsLooped;
            set => _instance.IsLooped = value;
        }

        public bool IsPlaying => _instance.State == SoundState.Playing;

        public void Play() => _instance.Play();

        public void Stop() => _instance.Stop();

        public void Dispose() => _instance.Dispose();
    }

    /// <summary>
    /// Content-pipeline clip source. <see cref="SetContentManager"/> is wired by
    /// <c>SystemsManager.Render</c> the same way SpriteRenderSystem receives its
    /// ContentManager; hosts and tests can inject a custom bank instead.
    /// </summary>
    public sealed class ContentAudioClipBank : IAudioClipBank, IAssetUser
    {
        private ContentManager? _content;

        // BF35: every key this bank handed out an instance for. The host
        // scene-boundary sweep treats these as pinned while the owning
        // AudioSystem is active — a playing SoundEffectInstance holds its
        // SoundEffect, so sweeping the clip would kill live audio.
        private readonly HashSet<string> _loadedKeys = new(System.StringComparer.OrdinalIgnoreCase);

        public void SetContentManager(ContentManager content)
        {
            _content = content;
        }

        /// <summary>False until the host render pass set a ContentManager.</summary>
        public bool CanCreateInstance => _content is not null;

        public IAudioPlayback CreateInstance(string assetKey)
        {
            if (_content is null)
            {
                throw new InvalidOperationException(
                    "[Audio] No ContentManager was provided; audio cannot load before a host render pass sets one.");
            }

            // ContentManager owns the loaded SoundEffect; only the instance is disposed.
            _loadedKeys.Add(assetKey);
            var effect = _content.Load<SoundEffect>(assetKey);
            return new SoundEffectPlayback(effect.CreateInstance());
        }

        public IEnumerable<string> EnumerateAssetKeys() => _loadedKeys;

        // The sweep never disposes live audio; clearing the history only stops
        // the keys being pinned at the NEXT boundary (after ShutdownAll).
        public void ReleaseLoadedAssets() => _loadedKeys.Clear();
    }
}
