using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Owns every <see cref="AudioComponent"/>'s playback voice for its scene.
    /// Gameplay playback runs in <see cref="Update"/> (this system is not used in
    /// the editor), while <see cref="TickWhenNotPlaying"/> — driven from
    /// <see cref="Render"/>, which always runs — releases voices once the
    /// simulation stops and keeps editor previews alive. Pause-preservation is
    /// deliberately out of scope until the pause rework; a stopped/paused
    /// simulation releases gameplay voices today.
    /// Voices are per-component instances: the loaded <see cref="SoundEffect"/>
    /// stays owned by the <see cref="ContentManager"/> and is never disposed here.
    /// </summary>
    public class AudioSystem : GameSystem, IDisposable, IAssetUser
    {
        private sealed class AudioEntry
        {
            public AudioEntry(AudioComponent component)
            {
                Component = component;
                LoadedPath = component.SoundPath;
            }

            public AudioComponent Component { get; }
            public IAudioPlayback? Playback { get; set; }
            public bool Started { get; set; }
            public bool PreviewActive { get; set; }
            public string LoadedPath { get; set; }
        }

        private readonly Dictionary<AudioComponent, AudioEntry> _entries = new();
        private IAudioClipBank _bank;
        private bool _disposed;

        public override IComponentQuery RequiredComponents { get; set; }

        public AudioSystem()
        {
            RequiredComponents = Query.Has<AudioComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            _bank = new ContentAudioClipBank();
        }

        /// <summary>Test/host seam: replaces the ContentManager-backed clip source.</summary>
        public AudioSystem(IAudioClipBank bank)
        {
            RequiredComponents = Query.Has<AudioComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            _bank = bank ?? throw new ArgumentNullException(nameof(bank));
            _externalBank = true;
        }

        private bool _externalBank;

        public IAudioClipBank Bank
        {
            get => _bank;
            set
            {
                _bank = value ?? throw new ArgumentNullException(nameof(value));
                _externalBank = true;
            }
        }

        internal bool UsesExternalBank => _externalBank;

        /// <summary>Wired by SystemsManager.Render; only the ContentManager bank consumes it.</summary>
        public void SetContentManager(ContentManager content)
        {
            if (_bank is ContentAudioClipBank contentBank)
                contentBank.SetContentManager(content);
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (_disposed)
                return;

            // Belt and braces: UsedInEditor=false already keeps this out of the
            // editor, and playback must also stop the moment play ends.
            if (ContextScene?.Context.PlayState != true)
                return;

            Reconcile(gameObjects);

            foreach(var entry in _entries.Values)
            {
                var component = entry.Component;
                if(!component.isEnabled)
                {
                    ReleasePlayback(entry);
                    continue;
                }

                if(string.IsNullOrWhiteSpace(component.SoundPath))
                {
                    ReleasePlayback(entry);
                    continue;
                }

                EnsurePlayback(entry);
                ApplySettings(entry);

                if(entry.PreviewActive)
                    continue;

                if(component.PlayOnStart && !entry.Started)
                {
                    entry.Started = true;
                    entry.Playback!.Play();
                }
            }
        }

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            // SystemsManager.Render always runs (even while editing), which makes
            // this the always-on pause/preview tick.
            TickWhenNotPlaying();
        }

        /// <summary>
        /// Always-on tick. While the simulation is playing the Update loop owns the
        /// lifecycle and this is a no-op; otherwise gameplay voices are released so
        /// a stopped (or paused, until the pause rework) scene is silent, and
        /// editor previews keep playing.
        /// </summary>
        public void TickWhenNotPlaying()
        {
            if (_disposed)
                return;

            PruneDeadEntries();

            if (ContextScene?.Context.PlayState == true)
                return;

            foreach(var entry in _entries.Values)
            {
                if (entry.PreviewActive)
                    continue;

                ReleasePlayback(entry);
            }
        }

        /// <summary>Editor preview: plays the component's clip with its own settings, once requested.</summary>
        public void RequestPreview(AudioComponent component)
        {
            if (_disposed || component is null)
                return;

            if (string.IsNullOrWhiteSpace(component.SoundPath))
                return;

            var entry = GetOrAddEntry(component);
            EnsurePlayback(entry);
            ApplySettings(entry);
            entry.PreviewActive = true;
            entry.Playback!.Stop();
            entry.Playback.Play();
        }

        /// <summary>Stops and releases every active editor preview.</summary>
        public void StopPreview()
        {
            if (_disposed)
                return;

            foreach(var entry in _entries.Values)
            {
                if (!entry.PreviewActive)
                    continue;

                entry.PreviewActive = false;
                entry.Started = false;
                ReleasePlayback(entry);
            }
        }

        /// <summary>Component API for GameEvents: restarts this component's clip from the beginning.</summary>
        public void RequestPlay(AudioComponent component)
        {
            if (_disposed || component is null)
                return;

            if (string.IsNullOrWhiteSpace(component.SoundPath))
                return;

            var entry = GetOrAddEntry(component);
            EnsurePlayback(entry);
            ApplySettings(entry);
            entry.Started = true;
            entry.Playback!.Stop();
            entry.Playback.Play();
        }

        /// <summary>Component API for GameEvents: stops and releases this component's playback.</summary>
        public void StopComponent(AudioComponent component)
        {
            if (_disposed || component is null)
                return;

            if (!_entries.TryGetValue(component, out var entry))
                return;

            entry.Started = false;
            ReleasePlayback(entry);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach(var entry in _entries.Values)
                ReleasePlayback(entry);

            _entries.Clear();
        }

        private void Reconcile(HashSet<GameObject> gameObjects)
        {
            var live = new HashSet<AudioComponent>();
            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<AudioComponent>();
                if(component is null)
                    continue;

                live.Add(component);
                GetOrAddEntry(component);
            }

            foreach(var stale in _entries.Keys.Where(key => !live.Contains(key)).ToList())
            {
                var entry = _entries[stale];
                if (!entry.PreviewActive)
                {
                    ReleasePlayback(entry);
                    _entries.Remove(stale);
                }
            }
        }

        private void PruneDeadEntries()
        {
            foreach(var key in _entries.Keys.Where(IsDead).ToList())
            {
                var entry = _entries[key];
                // A detached component's preview stays requestable until StopPreview;
                // everything else dies with its entity.
                if (!entry.PreviewActive || key.gameObject is null)
                {
                    ReleasePlayback(entry);
                    _entries.Remove(key);
                }
            }
        }

        private static bool IsDead(AudioComponent component)
            => component.gameObject is { isActive: false };

        private AudioEntry GetOrAddEntry(AudioComponent component)
        {
            if (!_entries.TryGetValue(component, out var entry))
            {
                entry = new AudioEntry(component);
                _entries[component] = entry;
            }

            return entry;
        }

        private void EnsurePlayback(AudioEntry entry)
        {
            var component = entry.Component;
            if (entry.Playback is not null && entry.LoadedPath == component.SoundPath)
                return;

            ReleasePlayback(entry);
            var assetKey = AssetManager.GetContentRelativePath(component.SoundPath, AssetType.Audio);
            entry.Playback = _bank.CreateInstance(assetKey);
            entry.LoadedPath = component.SoundPath;
            ApplySettings(entry);
        }

        private void ApplySettings(AudioEntry entry)
        {
            if (entry.Playback is null)
                return;

            entry.Playback.Volume = entry.Component.Volume;
            entry.Playback.Pitch = entry.Component.Pitch;
            // XNA voices only accept loop changes while not playing.
            if (!entry.Playback.IsPlaying)
                entry.Playback.IsLooping = entry.Component.IsLooping;
        }

        private void ReleasePlayback(AudioEntry entry)
        {
            entry.Playback?.Dispose();
            entry.Playback = null;
            entry.Started = false;
        }

        // BF35: the bank is the asset user; the system just forwards so the
        // scene-wide sweep walk (components + systems) reaches it uniformly.
        public IEnumerable<string> EnumerateAssetKeys()
        {
            return _bank is IAssetUser user ? user.EnumerateAssetKeys() : Enumerable.Empty<string>();
        }

        public void ReleaseLoadedAssets()
        {
            if (_bank is IAssetUser user)
                user.ReleaseLoadedAssets();
        }
    }
}
