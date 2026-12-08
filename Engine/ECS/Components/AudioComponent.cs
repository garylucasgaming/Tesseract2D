using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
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

        [HideInInspector]
        public AudioSystem? Audio => gameObject?.ContextScene?.Systems?.GetSystem<AudioSystem>();

        /// <summary>Restarts the clip from its beginning. No-op without a scene system.</summary>
        public void Play() => Audio?.RequestPlay(this);

        /// <summary>Stops and releases this component's playback.</summary>
        public void Stop() => Audio?.StopComponent(this);
    }
}
