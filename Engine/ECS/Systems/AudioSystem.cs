using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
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

            /// <summary>Previous emitter position; null right after (re)creation, feeding the Doppler velocity estimate.</summary>
            public Vector2? LastEmitterPosition { get; set; }
        }

        private readonly Dictionary<AudioComponent, AudioEntry> _entries = new();
        private IAudioClipBank _bank;
        private bool _disposed;

        // Project mixing: one AudioMixer asset per project (ProjectManifest
        // .AudioMixer). Null (no asset, failed load, or hosts/tests that never
        // set one) keeps the implicit unity-gain Master fallback, so pre-mixing
        // scenes play back unchanged.
        private AudioMixer? _mixer;
        private bool _mixerExplicit;
        private bool _mixerResolved;

        // Software DSP graph backend (opt-in via ProjectManifest.AudioSoftwareMixing).
        // Resolved once: false keeps the hardware SoundEffectInstance path exactly
        // as before; true swaps the default ContentAudioClipBank for a
        // SoftwareAudioClipBank + AudioGraph (48 kHz stereo, dedicated audio
        // thread). An externally injected Bank (tests/hosts) always wins — the
        // flag never replaces it.
        private bool _backendResolved;
        private SoftwareAudioClipBank? _softwareBank;
        private bool _ownsSoftwareBank;

        // Editor song preview (Phase 4b): one optional SongVoice created by
        // RequestSongPreview and released by StopSongPreview/Dispose. Gameplay
        // playback never touches it — song previews are editor-only side
        // effects, exactly like the per-component clip previews above.
        private SongVoice? _songPreviewVoice;

        // Doppler tuning: at DopplerLevel 1, an emitter receding along the
        // listener→emitter axis at this speed (px/s) shifts the pitch by -1 octave.
        private const float DopplerReferenceSpeed = 600f;
        private Vector2? _lastListenerPosition;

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

        /// <summary>
        /// Test/host seam for the software backend's PCM decoder: consumed when
        /// the software bank is constructed (see <see cref="ResolveSoftwareBackend"/>);
        /// null uses the runtime source-file decoder (<c>AssetAudioClipSource</c>).
        /// </summary>
        public IAudioClipSource? SoftwareClipSource { get; set; }

        /// <summary>
        /// Test seam for the software backend's output sink. When set, the bank's
        /// output thread is NOT started — tests drive
        /// <c>AudioGraph.RenderInto</c> synchronously for deterministic
        /// assertions; production (null) uses the real 48 kHz
        /// <c>DynamicSoundEffectInstance</c> sink with a live thread.
        /// </summary>
        public Func<IAudioOutputSink>? SoftwareSinkFactory { get; set; }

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

        /// <summary>
        /// The project's <see cref="AudioMixer"/> (buses, gain, mute/solo) or null
        /// for the implicit unity-gain Master fallback. Hosts and tests inject it
        /// here; otherwise it resolves lazily once from the active
        /// <c>ProjectManifest.AudioMixer</c> path (project-relative, loaded via
        /// <c>AudioMixerSerializer</c>). Every scene of a project shares the same
        /// project-level mixer asset.
        /// </summary>
        public AudioMixer? Mixer
        {
            get => ResolveMixer();
            set
            {
                _mixer = value;
                _mixerExplicit = true;
                _mixerResolved = true;
            }
        }

        /// <summary>
        /// One-shot lazy resolution so any host (GameHost, editor sessions) gets
        /// the project mixer without per-scene wiring. Cached for the system's
        /// lifetime (a mid-session mixer edit re-applies on the next scene load);
        /// an explicit <see cref="Mixer"/> setter wins and never re-resolves.
        /// </summary>
        private AudioMixer? ResolveMixer()
        {
            if (_mixerExplicit || _mixerResolved)
                return _mixer;

            _mixerResolved = true;
            try
            {
                var manifest = ContextScene?.Context.CurrentProjectManifest;
                var mixerPath = manifest?.AudioMixer;
                if (!string.IsNullOrWhiteSpace(mixerPath))
                {
                    var absolutePath = ContextScene!.Context.ResolveToAbsolutePath(mixerPath);
                    _mixer = AudioMixerSerializer.Load(absolutePath);
                }
            }
            catch (Exception exception)
            {
                // Context/path failures degrade to the implicit Master fallback;
                // playback must never break because mixing metadata is missing.
                Log.Warning(
                    $"[Audio] Project mixer could not be resolved ({exception.Message}); using the implicit Master bus.",
                    source: "AudioSystem",
                    category: "audio");
            }

            return _mixer;
        }

        /// <summary>
        /// One-shot backend selection: when the project manifest opts into the
        /// software DSP graph (<c>AudioSoftwareMixing</c>) and the clip bank is
        /// still the default ContentManager-backed one, swap in a
        /// <see cref="SoftwareAudioClipBank"/>. Same component-facing contract —
        /// every existing <see cref="IAudioPlayback"/> call site keeps working;
        /// only where bus gain is applied (graph bus nodes instead of the baked
        /// voice multiplier) and PCM decoding differ. Unreadable manifests
        /// degrade to the hardware path like <see cref="ResolveMixer"/> does.
        /// </summary>
        private void ResolveSoftwareBackend()
        {
            if (_backendResolved)
                return;

            _backendResolved = true;
            if (_externalBank)
                return;

            bool requested;
            try
            {
                requested = ContextScene?.Context.CurrentProjectManifest?.AudioSoftwareMixing == true;
            }
            catch (Exception exception)
            {
                Log.Warning(
                    $"[Audio] Software mixing flag could not be read ({exception.Message}); using the hardware backend.",
                    source: "AudioSystem",
                    category: "audio");
                return;
            }

            if (!requested)
                return;

            var bank = new SoftwareAudioClipBank(
                graph: new AudioGraph(),
                source: SoftwareClipSource ?? new AssetAudioClipSource(ContextScene?.Context),
                sinkFactory: SoftwareSinkFactory,
                // A test-injected sink factory implies deterministic manual
                // pumping; production always starts the live output thread.
                startOutputThread: SoftwareSinkFactory is null);
            _softwareBank = bank;
            _ownsSoftwareBank = true;
            _bank = bank;
        }

        /// <summary>
        /// Pushes the mixer's per-bus state into the software graph: gains from
        /// <c>AudioMixer.ResolveBusGain</c> (mute/solo semantics reproduced
        /// exactly), Phase 3b insert chains from the serialized effect slots,
        /// aux sends, and sidechain configs. The update thread evaluates the
        /// mixer and rebuilds effect instances only when the slot values change
        /// (signature comparison) — the audio thread never touches the mixer
        /// object, it just reads the plain bus node state at the next quantum.
        /// (Hardware backend: buses have no signal path, so inserts/sends/
        /// sidechain are software-mixing-only and the hardware path ignores
        /// them, exactly like the per-voice component slots.)
        /// </summary>
        private void SyncSoftwareBusGains()
        {
            if (_softwareBank is null)
                return;

            var mixer = ResolveMixer();
            if (mixer is null)
            {
                _softwareBank.Graph.SetBusGain(AudioMixer.MasterBusName, 1f);
                return;
            }

            foreach (var bus in mixer.Buses)
            {
                var graph = _softwareBank.Graph;
                graph.SetBusGain(bus.Name, mixer.ResolveBusGain(bus.Name));

                // Insert chain: rebuilt only when the serialized slot values
                // change (per-frame signature comparison, no per-frame allocs
                // on the unchanged path).
                graph.SetBusInserts(
                    bus.Name,
                    bus.Effects,
                    BuildBusEffectSignature(bus.Effects));

                graph.SetBusSends(bus.Name, bus.Sends);
                graph.SetBusSidechain(
                    bus.Name,
                    bus.HasSidechain ? bus.SidechainSource : null,
                    bus.SidechainThresholdDb,
                    bus.SidechainRatio,
                    bus.SidechainAttackMs,
                    bus.SidechainReleaseMs);
            }
        }

        /// <summary>Cheap change signature across a bus's serialized effect slots (drives the insert-chain rebuild check).</summary>
        private static string BuildBusEffectSignature(List<AudioEffectSlot>? slots)
        {
            if (slots is null || slots.Count == 0)
                return string.Empty;

            var builder = new System.Text.StringBuilder();
            foreach (var slot in slots)
            {
                builder.Append(slot.GetSignature());
                builder.Append(';');
            }

            return builder.ToString();
        }

        /// <summary>
        /// Bus multiplier for one gameplay voice: component volume × bus gain
        /// (mute/solo collapse the multiplier to 0; see
        /// <c>AudioMixer.ResolveBusGain</c> for the exact rule). The existing
        /// spatial attenuation from <see cref="ApplySpatial"/> stacks on top.
        /// Editor previews bypass mixing entirely, like they bypass spatialization.
        /// </summary>
        private float ResolveBusMultiplier(AudioComponent component, bool previewBypass)
        {
            if (previewBypass)
                return 1f;

            var mixer = ResolveMixer();
            if (mixer is null)
                return 1f;

            // Software backend: bus gain/mute/solo is applied per bus node inside
            // the graph (SyncSoftwareBusGains), so the voice keeps its raw
            // component gain — identical outcome, but with float headroom instead
            // of the hardware [0,1] per-voice clamp.
            if (_softwareBank is not null)
                return 1f;

            return mixer.ResolveBusGain(component.Bus);
        }

        /// <summary>Applies the composed linear gain to a voice: hardware voices clamp to XNA's [0,1]; the software graph mixes in float with headroom.</summary>
        private void SetVoiceVolume(AudioEntry entry, float linearGain)
        {
            if (_softwareBank is not null)
                entry.Playback!.Volume = linearGain;
            else
                entry.Playback!.Volume = Math.Clamp(linearGain, 0f, 1f);
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (_disposed)
                return;

            // Belt and braces: UsedInEditor=false already keeps this out of the
            // editor, and playback must also stop the moment play ends.
            if (ContextScene?.Context.PlayState != true)
                return;

            ResolveSoftwareBackend();
            SyncSoftwareBusGains();

            Reconcile(gameObjects);

            // First enabled listener wins; none enabled keeps playback non-spatial.
            var listener = ResolveListener();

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
                if(entry.Playback is null)
                    continue; // Bank not ready yet (no ContentManager); retry next frame.
                ApplySettings(entry);

                // Previews must never be muted/panned by listener distance.
                if(!entry.PreviewActive)
                    ApplySpatial(entry, listener, deltaTime);

                if(entry.PreviewActive)
                    continue;

                if(component.PlayOnStart && !entry.Started)
                {
                    entry.Started = true;
                    entry.Playback!.Play();
                }
            }

            // Remember where the listener ended the frame for the next Doppler estimate.
            if (listener is not null)
                _lastListenerPosition = listener.gameObject?.GetComponent<TransformComponent>()?.WorldPosition;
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

            // Stale positions would fake a Doppler velocity when play resumes.
            _lastListenerPosition = null;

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

            ResolveSoftwareBackend();
            SyncSoftwareBusGains();

            var entry = GetOrAddEntry(component);
            // Preview flag before settings: previews bypass bus mixing (they
            // must stay audible regardless of mute/solo) the same way they
            // bypass spatialization.
            entry.PreviewActive = true;
            EnsurePlayback(entry);
            if (entry.Playback is null)
                return; // Bank not ready yet; the preview stays unarmed.
            ApplySettings(entry);
            entry.Playback.Stop();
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

        /// <summary>
        /// Editor song preview (Phase 4b): plays a <see cref="SongAsset"/> through
        /// a <see cref="SongVoice} on the software mixing graph — song playback is
        /// software-graph-only, so hardware-backend projects (and tests with an
        /// injected clip bank) return null with a warning instead of throwing.
        /// The voice is owned here: a new request replaces the previous one, and
        /// <see cref="StopSongPreview"/>/Dispose release it. Never mutates the
        /// scene; the mixer/bus state is synced exactly like gameplay playback.
        /// </summary>
        public SongVoice? RequestSongPreview(SongAsset song)
        {
            if (_disposed || song is null)
                return null;

            ResolveSoftwareBackend();
            SyncSoftwareBusGains();

            if (_softwareBank is null)
            {
                Log.Warning(
                    "[Audio] Song preview skipped: the project is not on the software mixing backend.",
                    source: "AudioSystem",
                    category: "audio");
                return null;
            }

            StopSongPreview();
            var voice = _softwareBank.CreateSongVoice(song);
            if (voice is null)
                return null;

            _songPreviewVoice = voice;
            voice.Play();
            return voice;
        }

        /// <summary>Stops and releases the editor song preview (no-op without one).</summary>
        public void StopSongPreview()
        {
            if (_disposed)
                return;

            _songPreviewVoice?.Dispose();
            _songPreviewVoice = null;
        }

        /// <summary>True while the editor song preview voice is still audible.</summary>
        public bool IsSongPreviewPlaying => !_disposed && _songPreviewVoice is { IsPlaying: true };

        /// <summary>Component API for GameEvents: restarts this component's clip from the beginning.</summary>
        public void RequestPlay(AudioComponent component)
        {
            if (_disposed || component is null)
                return;

            if (string.IsNullOrWhiteSpace(component.SoundPath))
                return;

            var entry = GetOrAddEntry(component);
            EnsurePlayback(entry);
            if (entry.Playback is null)
                return; // Bank not ready yet; the request retries via PlayOnStart or the next event.
            ApplySettings(entry);
            entry.Started = true;
            entry.Playback.Stop();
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

            // The song preview voice belongs to the bank's graph; release it
            // before the bank itself.
            StopSongPreview();

            // The graph owns a live output thread + device sink; only dispose a
            // bank we created ourselves (injected banks belong to their owner).
            if (_ownsSoftwareBank)
                _softwareBank?.Dispose();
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

            // No ContentManager yet (freshly swapped host: the update can run
            // before the first render pass wires the bank). Skip loading this
            // frame and retry on the next Update — throwing here used to abort
            // the whole scene update before SpriteRenderSystem could hook, and
            // the sprite load pass then latched onto the empty hook list,
            // silently leaving every sprite untextured after Stop.
            if (!_bank.CanCreateInstance)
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

            // Voice gain = component volume × bus gain (mute/solo collapse this
            // to 0). Previews bypass mixing like they bypass spatialization;
            // XNA voices clamp to [0,1], so a >1 bus gain cannot exceed unity.
            SetVoiceVolume(
                entry,
                entry.Component.Volume * ResolveBusMultiplier(entry.Component, entry.PreviewActive));
            entry.Playback.Pitch = entry.Component.Pitch;
            // Non-spatial baseline (and preview bypass): always centered. The
            // spatial pass re-pans gameplay voices each frame.
            entry.Playback.Pan = 0f;
            // XNA voices only accept loop changes while not playing.
            if (!entry.Playback.IsPlaying)
                entry.Playback.IsLooping = entry.Component.IsLooping;

            // Software backend only: route the voice to the component's mixer bus
            // and let editor previews bypass the whole bus/master chain. The
            // IAudioPlayback seam stays unchanged for the hardware path and tests.
            if (entry.Playback is SoftwareAudioPlayback software)
            {
                software.SetBus(entry.Component.Bus);
                software.BypassMixing = entry.PreviewActive;
                // Phase 3b per-voice effect chain (component slots). No-op on
                // the revision path; hardware voices have no equivalent hook.
                software.SetEffectSlots(entry.Component.EffectSlots, entry.Component.EffectSlotsRevision);
            }
        }

        private void ReleasePlayback(AudioEntry entry)
        {
            entry.Playback?.Dispose();
            entry.Playback = null;
            entry.Started = false;
            entry.LastEmitterPosition = null;
        }

        /// <summary>
        /// The scene's active 2D audio listener: the first enabled
        /// <see cref="AudioListenerComponent"/> in scene order wins. Returns null
        /// when none is enabled, which keeps every voice non-spatial.
        /// </summary>
        private AudioListenerComponent? ResolveListener()
        {
            var entities = ContextScene?.Entities;
            if (entities is null)
                return null;

            foreach(var entity in entities.GetQuery(Query.Has<AudioListenerComponent>()))
            {
                if (!entity.isActive)
                    continue;

                if (entity.GetComponent<AudioListenerComponent>() is { isEnabled: true } listener)
                    return listener;
            }

            return null;
        }

        /// <summary>
        /// 2D spatialization for one gameplay voice: stereo pan from the emitter's
        /// x offset against <see cref="AudioComponent.MaxDistance"/> (no MonoGame
        /// Apply3D — this is a 2D engine), linear-by-default distance rolloff, and
        /// an optional Doppler pitch shift scaled by
        /// <see cref="AudioComponent.DopplerLevel"/> (0 = off). Editor previews
        /// never reach this. Without an enabled listener or with
        /// <see cref="AudioComponent.SpatialEnabled"/> false this is a no-op, so
        /// playback stays identical to pre-spatialization behavior.
        /// </summary>
        private void ApplySpatial(AudioEntry entry, AudioListenerComponent? listener, float deltaTime)
        {
            var component = entry.Component;
            if (listener is null || !component.SpatialEnabled)
                return;

            var playback = entry.Playback;
            var emitterTransform = component.gameObject?.GetComponent<TransformComponent>();
            var listenerTransform = listener.gameObject?.GetComponent<TransformComponent>();
            if (playback is null || emitterTransform is null || listenerTransform is null)
                return;

            var emitterPos = emitterTransform.WorldPosition;
            var listenerPos = listenerTransform.WorldPosition;
            var offset = emitterPos - listenerPos;
            var distance = offset.Length();
            var maxDistance = MathF.Max(1f, component.MaxDistance);

            // Stereo pan from the x offset only, normalized against MaxDistance.
            playback.Pan = Math.Clamp(offset.X / maxDistance, -1f, 1f);

            // Linear rolloff by default: full volume at the listener, silent at
            // MaxDistance; the exponent reshapes the curve as (1 - t)^exponent.
            // The bus multiplier stacks with the spatial attenuation (hardware:
            // baked at the voice; software: bus node applies it, see
            // ResolveBusMultiplier).
            var normalized = Math.Clamp(distance / maxDistance, 0f, 1f);
            var attenuation = MathF.Pow(1f - normalized, component.RolloffExponent);
            SetVoiceVolume(
                entry,
                component.Volume * attenuation * ResolveBusMultiplier(component, previewBypass: false));

            // Doppler: relative velocity along the listener→emitter axis shifts
            // the pitch; 0 (the default) leaves the component pitch untouched.
            if (component.DopplerLevel > 0f)
            {
                var emitterVelocity = EstimateVelocity(entry.LastEmitterPosition, emitterPos, deltaTime);
                var listenerVelocity = EstimateVelocity(_lastListenerPosition, listenerPos, deltaTime);
                var direction = distance > float.Epsilon ? offset / distance : Vector2.Zero;
                // Positive when the emitter recedes along the axis.
                var recession = Vector2.Dot(emitterVelocity - listenerVelocity, direction);
                var shift = Math.Clamp(-recession / DopplerReferenceSpeed, -1f, 1f) * component.DopplerLevel;
                playback.Pitch = Math.Clamp(component.Pitch + shift, -1f, 1f);
            }
            else
            {
                playback.Pitch = component.Pitch;
            }

            entry.LastEmitterPosition = emitterPos;
        }

        private static Vector2 EstimateVelocity(Vector2? last, Vector2 current, float deltaTime)
        {
            if (last is not { } previous || deltaTime <= float.Epsilon)
                return Vector2.Zero;

            return (current - previous) / deltaTime;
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
