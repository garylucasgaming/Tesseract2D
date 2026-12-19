using Engine.Core.ECS.Attributes;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>What happens when a <see cref="LifetimeComponent"/> expires.</summary>
    public enum LifetimeExpiryAction
    {
        /// <summary>Fire <see cref="LifetimeComponent.Expired"/> only; the component stops counting until <see cref="LifetimeComponent.Restart"/>.</summary>
        FireEvent,

        /// <summary>Fire <see cref="LifetimeComponent.Expired"/> first, then destroy the owning entity (projectiles, FX, floating text).</summary>
        DestroyEntity,
    }

    /// <summary>
    /// Lifetime countdown for short-lived entities (doc 35 §4.5): projectiles,
    /// combat FX, floating text, decals. The component holds only the authored
    /// duration and read-only progress; the
    /// <see cref="Systems.LifetimeSystem"/> owns the countdown and the DEFERRED
    /// expiry (events fire and entities are destroyed after the update scan,
    /// never mid-iteration). No pooling — a later optimization after profiling.
    ///
    /// Enabling the component starts the countdown from zero (fresh lifetime
    /// on spawn and on re-enable); <see cref="Restart"/> resets it without a
    /// disable/enable round-trip. While paused (play mode off) the countdown
    /// does not tick, because the system's update is gated.
    /// </summary>
    public class LifetimeComponent : GameComponent
    {
        [Header("Lifetime")]
        [Min(0)]
        [Step(0.1f)]
        [Unit("s")]
        public float Seconds = 1f;

        /// <summary>What the system does when the countdown completes.</summary>
        [EnumButtons]
        public LifetimeExpiryAction ExpiryAction = LifetimeExpiryAction.DestroyEntity;

        // ------------------------------------------------------------------
        // Countdown state (system-owned, getter-only public; internal
        // mutation surface for LifetimeSystem, same assembly).
        // ------------------------------------------------------------------

        private float _elapsed;
        private bool _running;
        private bool _expired;

        /// <summary>Seconds counted down so far this lifetime (0 before the first tick).</summary>
        [Browsable(false)]
        public float Elapsed => _running ? _elapsed : 0f;

        /// <summary>Seconds left; never negative. Full duration before the countdown starts.</summary>
        [Browsable(false)]
        public float Remaining => _expired ? 0f : Math.Max(0f, Seconds - _elapsed);

        /// <summary>True once the countdown completed this lifetime; counting stays stopped until <see cref="Restart"/>.</summary>
        [Browsable(false)]
        public bool IsExpired => _expired;

        internal bool IsRunning => _running;

        /// <summary>Fired when the countdown completes, before the expiry action runs.</summary>
        public event Action? Expired;

        public override void OnEnabled()
        {
            // Spawn/enable = fresh lifetime.
            _elapsed = 0f;
            _running = true;
            _expired = false;
            base.OnEnabled();
        }

        /// <summary>Resets the countdown so the lifetime runs again from zero (clears <see cref="IsExpired"/>).</summary>
        public void Restart()
        {
            _elapsed = 0f;
            _running = true;
            _expired = false;
        }

        // Engine.Core-internal mutation surface for LifetimeSystem.

        internal void Tick(float deltaTime)
        {
            if(_expired)
                return;

            if(!_running)
            {
                // Counting starts on the first system tick for components that
                // were never enabled through the enable path.
                _running = true;
                _elapsed = 0f;
            }

            _elapsed += deltaTime;
        }

        internal void MarkExpired()
        {
            _expired = true;
            _running = false;
        }

        internal void RaiseExpired() => Expired?.Invoke();
    }
}
