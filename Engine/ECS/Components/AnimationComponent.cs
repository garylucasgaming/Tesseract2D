using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Plays a slice sequence from a bound <c>.sprsheet</c> asset and drives the
    /// entity's <see cref="SpriteComponent"/> through its runtime-only override
    /// surface — authored sprite state is never mutated during play. The sheet is
    /// owned here; the sprite stays independently usable as the default look, and
    /// is auto-added in <see cref="OnEnabled"/> if the entity has none.
    /// </summary>
    public class AnimationComponent : GameComponent
    {
        private string _spriteSheetPath = string.Empty;
        private List<int> _frames = new();
        private float _fps = 8f;
        private bool _loop = true;
        private float _speed = 1f;
        private bool _playing = true;
        private int _currentFrame;

        /// <summary>Asset key of the .sprsheet (relative to the Spritesheets folder).</summary>
        [AssetRef(typeof(Spritesheet))]
        public string SpriteSheetPath
        {
            get => _spriteSheetPath;
            set => _spriteSheetPath = value ?? string.Empty;
        }

        /// <summary>Slice indices played in order; empty plays every cell of the bound sheet in row-major order.</summary>
        public List<int> Frames
        {
            get => _frames;
            set => _frames = value ?? new List<int>();
        }

        /// <summary>Frames per second at Speed 1.</summary>
        [Range(0, 60, 1)]
        [Unit("fps")]
        public float Fps
        {
            get => _fps;
            set => _fps = value;
        }

        /// <summary>Wraps to the first frame at the end; otherwise stops on the last frame.</summary>
        public bool Loop
        {
            get => _loop;
            set => _loop = value;
        }

        /// <summary>Playback-rate multiplier; 0 freezes.</summary>
        [Range(0, 4, 0.05f)]
        [Precision(2)]
        public float Speed
        {
            get => _speed;
            set => _speed = value;
        }

        /// <summary>Whether this animation advances (play-on-start is authored here).</summary>
        [ToggleButton]
        [Sync]
        public bool Playing
        {
            get => _playing;
            set => _playing = value;
        }

        /// <summary>0-based index into <see cref="Frames"/>; settable as a start frame.</summary>
        [Min(0)]
        public int CurrentFrame
        {
            get => _currentFrame;
            set => _currentFrame = value;
        }

        /// <summary>The sibling sprite this animation drives (resolved or auto-added).</summary>
        [IgnoreAttribute]
        public SpriteComponent? Sprite { get; private set; }

        public override void OnEnabled()
        {
            base.OnEnabled();

            if (gameObject is null)
                return;

            Sprite = gameObject.GetComponent<SpriteComponent>();
            if (Sprite is null)
                Sprite = gameObject.AddComponent<SpriteComponent>();
        }

        public override void OnDisabled()
        {
            base.OnDisabled();

            // Hand the authored look back: the sprite shows its own texture again.
            Sprite?.ResetToDefault();
        }
    }
}
