using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using System.Collections.Generic;
using Microsoft.Xna.Framework.Audio;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Plays one sound clip through the scene's built-in <see cref="AudioSystem"/>.
    /// <see cref="SoundPath"/> is an asset key relative to the project's Audio
    /// assets folder ("beep" or "music/theme"), resolved through
    /// <c>AssetManager.GetContentRelativePath</c> before the content load.
    /// <see cref="Play"/>/<see cref="Stop"/> are parameterless
    /// so GameEvents (e.g. InputActionComponent presses) can trigger them.
    /// </summary>
    public class AudioComponent : GameComponent
    {
        private string _soundPath = string.Empty;
        private float _volume = 1f;
        private float _pitch;
        private bool _isLooping;
        private bool _playOnStart = true;

        // Spatial (2D) defaults: disabled and neutral, so pre-spatialization
        // scenes keep loading (and playing back) exactly as before.
        private bool _spatialEnabled;
        private float _maxDistance = DefaultMaxDistance;
        private float _rolloffExponent = 1f;
        private float _dopplerLevel;

        // Routing defaults to Master so pre-mixing scenes (whose YAML carries no
        // Bus member) deserialize unchanged and keep routing to the implicit
        // unity-gain Master bus. An empty string is treated as Master too.
        private string _bus = AudioMixer.MasterBusName;

        // Phase 3b: optional per-voice effect chain (built-in types only, no
        // user code). Default empty: old scenes deserialize byte-identical and
        // build no effects. Revision bumps on every set so the software voice
        // rebuild check is O(1) per frame.
        private List<AudioEffectSlot> _effectSlots = new();
        private int _effectSlotsRevision;

        /// <summary>Default distance (px) where a spatialized clip falls silent.</summary>
        public const float DefaultMaxDistance = 1000f;

        /// <summary>Asset key of the clip; empty disables this component.</summary>
        [AssetRef(typeof(SoundEffect))]
        [HelpBox("Asset key relative to the project's Audio folder, e.g. \"music/theme\".")]
        public string SoundPath
        {
            get => _soundPath;
            set => _soundPath = value ?? string.Empty;
        }

        /// <summary>0 (silent) to 1 (full).</summary>
        //[Range(0, 1, 0.01f)]
        //[Precision(2)]
        [Radial(0,1,.01f)]
        [Precision(2)]
        public float Volume
        {
            get => _volume;
            set => _volume = value;
        }
        
        /// <summary>-1 (down one octave) to 1 (up one octave).</summary>
        [Range(-1, 1, 0.05f)]
        [Precision(2)]
        public float Pitch
        {
            get => _pitch;
            set => _pitch = value;
        }

        public bool IsLooping
        {
            get => _isLooping;
            set => _isLooping = value;
        }

        /// <summary>
        /// Starts the clip automatically when play begins (and again after a
        /// stop/start cycle). Manual <see cref="Play"/> works regardless.
        /// </summary>
        public bool PlayOnStart
        {
            get => _playOnStart;
            set => _playOnStart = value;
        }

        /// <summary>
        /// When true the clip is panned and distance-attenuated against the
        /// scene's active <see cref="AudioListenerComponent"/>. Default false
        /// keeps plain stereo playback.
        /// </summary>
        [HelpBox("Pan and attenuate against the scene's first enabled AudioListenerComponent. Editor previews always bypass this.")]
        public bool SpatialEnabled
        {
            get => _spatialEnabled;
            set => _spatialEnabled = value;
        }

        /// <summary>Distance in pixels at which a spatialized clip becomes silent.</summary>
        [Range(1f, 4000f, 10f)]
        [Precision(0)]
        [Unit("px")]
        public float MaxDistance
        {
            get => _maxDistance;
            set => _maxDistance = MathF.Max(1f, value);
        }

        /// <summary>
        /// Rolloff curve exponent over the normalized distance: 1 = linear,
        /// 2 = squared (faster falloff), 0.5 = slower.
        /// </summary>
        [Range(0.25f, 4f, 0.05f)]
        [Precision(2)]
        public float RolloffExponent
        {
            get => _rolloffExponent;
            set => _rolloffExponent = Math.Clamp(value, 0.01f, 8f);
        }

        /// <summary>0 disables the Doppler pitch shift; 1 is full strength at the reference speed.</summary>
        [Range(0f, 1f, 0.05f)]
        [Precision(2)]
        public float DopplerLevel
        {
            get => _dopplerLevel;
            set => _dopplerLevel = Math.Clamp(value, 0f, 1f);
        }

        /// <summary>
        /// Name of the mixer bus this clip routes through (case-insensitive;
        /// empty or unknown names fall back to Master). Declarative routing only:
        /// the component never owns or references the project's
        /// <see cref="AudioMixer"/> object — <c>AudioSystem</c> resolves the name
        /// against the project-level mixer asset every frame.
        /// </summary>
        [HelpBox("Mixer bus from the project's AudioMixer asset (Music, SFX, ...). Unknown or empty names route to Master.")]
        public string Bus
        {
            get => _bus;
            set => _bus = value ?? AudioMixer.MasterBusName;
        }

        /// <summary>
        /// Optional per-voice effect chain: built-in DSP types (Reverb, Delay,
        /// LowPass/HighPass/BandPass, Chorus, Distortion, Compressor) applied
        /// after resampling, before gain/pan, on the software mixing backend
        /// only (hardware voices have no per-voice hook). Unknown type names
        /// are dropped on load; parameters are schema-clamped.
        /// </summary>
        [HideInInspector]
        [HelpBox("Built-in per-voice effects (software mixing backend only). Mixer-asset slot UI arrives with the Phase 4 tool work.")]
        public List<AudioEffectSlot> EffectSlots
        {
            get => _effectSlots;
            set
            {
                _effectSlots = value ?? new List<AudioEffectSlot>();
                _effectSlots.RemoveAll(slot => slot is null || !slot.IsKnownType);
                foreach(var slot in _effectSlots)
                    slot.Normalize();
                _effectSlotsRevision++;
            }
        }

        /// <summary>ENGINE-INTERNAL change counter for the software voice-chain rebuild check (bumped by <see cref="EffectSlots"/>).</summary>
        internal int EffectSlotsRevision => _effectSlotsRevision;

        [HideInInspector]
        public AudioSystem? Audio => gameObject?.ContextScene?.Systems?.GetSystem<AudioSystem>();

        /// <summary>Restarts the clip from its beginning. No-op without a scene system.</summary>
        public void Play() => Audio?.RequestPlay(this);

        /// <summary>Stops and releases this component's playback.</summary>
        public void Stop() => Audio?.StopComponent(this);
    }
}
