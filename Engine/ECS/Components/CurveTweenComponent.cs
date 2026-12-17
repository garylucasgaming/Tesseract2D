using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>Playback mode for <see cref="CurveTweenComponent"/>.</summary>
    public enum CurveTweenLoopMode
    {
        /// <summary>Play once from 0 to 1 over <see cref="CurveTweenComponent.Duration"/>, then stop completed.</summary>
        Once,

        /// <summary>Repeat 0 to 1 continuously.</summary>
        Loop,

        /// <summary>Play 0 to 1 then 1 back to 0 continuously.</summary>
        PingPong
    }

    /// <summary>
    /// Engine-owned curve tween sampler: owns the playback clock (duration,
    /// loop mode, play/pause/stop) and exposes the sampled <see cref="Value"/>
    /// of a <c>.curve</c> asset. It does not write any target property itself —
    /// gameplay scripts read <see cref="Value"/> / <see cref="NormalizedTime"/>
    /// each frame and apply them to whatever they animate, keeping the
    /// component deterministic and free of reflection/property binding.
    /// <para>
    /// Curves are sampled at <see cref="NormalizedTime"/> (0..1), so curve
    /// assets authored by the Curve tool use a 0..1 time span and
    /// <see cref="Duration"/> scales the real-time playback. The built-in
    /// <c>CurveTweenSystem</c> advances enabled components once per play-mode
    /// frame before scripts update, auto-starting them when
    /// <see cref="PlayOnStart"/> is true. <see cref="Play"/>, <see cref="Stop"/>,
    /// <see cref="Pause"/> and <see cref="Resume"/> are parameterless so
    /// GameEvents / InputAction bindings can drive them directly.
    /// </para>
    /// </summary>
    public class CurveTweenComponent : GameComponent
    {
        private string _curvePath = string.Empty;
        private float _duration = 1f;
        private CurveTweenLoopMode _loopMode = CurveTweenLoopMode.Once;
        private bool _playOnStart = true;

        private string _loadedPath = string.Empty;
        private Curve? _curve;
        private bool _isPlaying;
        private bool _isPaused;
        private bool _completed;
        private float _elapsed;
        private float _normalizedTime;
        private float _value;

        /// <summary>Asset key of the .curve (relative to the project's Curves folder).</summary>
        [Curve]
        [HelpBox(".curve asset key relative to the project's Curves folder, e.g. \"enemy_hit_wobble\". Sample keys over 0..1.")]
        public string CurvePath
        {
            get => _curvePath;
            set => _curvePath = value ?? string.Empty;
        }

        /// <summary>Real-time length of one 0..1 traversal in seconds.</summary>
        [Range(0.01f, 600f, 0.05f)]
        [Precision(2)]
        public float Duration
        {
            get => _duration;
            set => _duration = MathF.Max(0.0001f, value);
        }

        public CurveTweenLoopMode LoopMode
        {
            get => _loopMode;
            set => _loopMode = value;
        }

        /// <summary>Starts playing from 0 automatically when play mode begins (or when added during play).</summary>
        public bool PlayOnStart
        {
            get => _playOnStart;
            set => _playOnStart = value;
        }

        // ---- Runtime-only state (getter-only; never serialized) ----

        /// <summary>True while the tween clock is advancing.</summary>
        public bool IsPlaying => _isPlaying;

        /// <summary>True while a playing tween is paused (keeps its progress).</summary>
        public bool IsPaused => _isPaused;

        /// <summary>True after a Once tween has reached its end.</summary>
        public bool Completed => _completed;

        /// <summary>Seconds accumulated in the current traversal/cycle.</summary>
        public float Elapsed => _elapsed;

        /// <summary>Current curve sample time in 0..1 (ping-pong maps the return leg back to 0..1).</summary>
        public float NormalizedTime => _normalizedTime;

        /// <summary>Latest sampled curve value (0 when no curve is bound/loadable).</summary>
        public float Value => _value;

        /// <summary>The resolved curve instance (null until loaded or when the asset is missing).</summary>
        public Curve? BoundCurve => _curve;

        public bool HasCurve => _curve is not null;

        // Set by the system when PlayOnStart has fired; Play() also marks it so
        // manually started tweens are not restarted by the system's auto-play.
        internal bool AutoPlayConsumed { get; set; }

        /// <summary>
        /// Starts (or restarts) the tween from NormalisedTime 0. Loads the
        /// bound curve asset on first use / when CurvePath changed.
        /// </summary>
        public void Play()
        {
            EnsureCurveLoaded();
            _elapsed = 0f;
            _normalizedTime = 0f;
            _value = EvaluateCurve(0f);
            _isPlaying = true;
            _isPaused = false;
            _completed = false;
            AutoPlayConsumed = true;
        }

        /// <summary>Stops playback and resets progress to 0 (keeps the curve loaded).</summary>
        public void Stop()
        {
            _isPlaying = false;
            _isPaused = false;
            _completed = false;
            _elapsed = 0f;
            _normalizedTime = 0f;
            _value = EvaluateCurve(0f);
        }

        /// <summary>Pauses playback at the current progress; <see cref="Resume"/> continues it.</summary>
        public void Pause()
        {
            if (_isPlaying)
                _isPaused = true;
        }

        /// <summary>Resumes a paused tween; no-op when stopped or already running.</summary>
        public void Resume()
        {
            if (_isPlaying)
                _isPaused = false;
        }

        /// <summary>
        /// Advances the tween by <paramref name="deltaTime"/> seconds. Called
        /// by <c>CurveTweenSystem</c> each frame; also usable directly by
        /// tests or script-driven hosts. No-op unless playing and unpaused.
        /// </summary>
        public void Advance(float deltaTime)
        {
            // Resolve the bound curve even while stopped so HasCurve/Value are
            // ready before the first Play (e.g. trigger-once tweens).
            EnsureCurveLoaded();
            if (!_isPlaying || _isPaused)
                return;
            if (!float.IsFinite(deltaTime) || deltaTime <= 0f)
                return;

            float duration = MathF.Max(0.0001f, Duration);
            _elapsed += deltaTime;

            switch (LoopMode)
            {
                case CurveTweenLoopMode.Once:
                {
                    float progress = Math.Clamp(_elapsed / duration, 0f, 1f);
                    _normalizedTime = progress;
                    _value = EvaluateCurve(progress);
                    if (_elapsed >= duration)
                    {
                        _elapsed = duration;
                        _normalizedTime = 1f;
                        _isPlaying = false;
                        _completed = true;
                    }
                    break;
                }

                case CurveTweenLoopMode.Loop:
                {
                    if (_elapsed >= duration)
                        _elapsed %= duration;
                    float progress = Math.Clamp(_elapsed / duration, 0f, 1f);
                    _normalizedTime = progress;
                    _value = EvaluateCurve(progress);
                    break;
                }

                case CurveTweenLoopMode.PingPong:
                {
                    double doubleSpan = duration * 2.0;
                    if (_elapsed >= doubleSpan)
                        _elapsed = (float)(_elapsed % doubleSpan);
                    double cycle = _elapsed / duration;
                    float progress = cycle <= 1.0
                        ? (float)cycle
                        : (float)(2.0 - cycle);
                    _normalizedTime = Math.Clamp(progress, 0f, 1f);
                    _value = EvaluateCurve(_normalizedTime);
                    break;
                }
            }
        }

        /// <summary>
        /// Clears runtime playback state back to a fresh pre-play condition;
        /// the system calls this on the simulation-stop reset hook so the next
        /// play restarts PlayOnStart tweens from the beginning.
        /// </summary>
        public void ResetPlayback()
        {
            _isPlaying = false;
            _isPaused = false;
            _completed = false;
            _elapsed = 0f;
            _normalizedTime = 0f;
            AutoPlayConsumed = false;
            _value = EvaluateCurve(0f);
        }

        private void EnsureCurveLoaded()
        {
            string path = _curvePath ?? string.Empty;
            if (string.Equals(_loadedPath, path, StringComparison.Ordinal) && (_curve is not null || path.Length == 0))
                return;

            _loadedPath = path;
            if (path.Length == 0)
            {
                _curve = null;
                return;
            }

            var context = gameObject?.ContextScene?.Context;
            _curve = Curve.TryLoad(path, context);
        }

        private float EvaluateCurve(float normalizedTime)
        {
            if (_curve is null || _curve.Keyframes.Count == 0)
                return 0f;
            return _curve.Evaluate(normalizedTime);
        }
    }
}
