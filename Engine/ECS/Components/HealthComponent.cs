using Engine.Core.ECS.Attributes;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Minimal shared health state (doc 35 §4.3): current/max, damage/heal
    /// with clamping and a one-shot death notification. Armor, elements,
    /// shields, status effects and respawn rules stay template-local — this
    /// component is only the universal numeric contract the template layers
    /// build on.
    ///
    /// Contract:
    /// - Spawning/enabling grants full health (<see cref="OnEnabled"/> resets
    ///   current to <see cref="MaxHealth"/>); <see cref="CurrentHealth"/> is
    ///   getter-only runtime state, so the reflection serializer auto-skips it
    ///   (saved scenes reload at full health).
    /// - <see cref="Damage"/> / <see cref="Heal"/> clamp into
    ///   [0, <see cref="MaxHealth"/>]; non-positive amounts are no-ops.
    /// - Hitting zero fires <see cref="Died"/> exactly ONCE; further damage on
    ///   a dead component is ignored (no repeat death notifications).
    ///   <see cref="Heal"/> from zero clears the dead state (revive-by-heal;
    ///   explicit respawn flows remain template-local).
    /// - Polling contract mirrors the event contract:
    ///   <see cref="CurrentHealth"/>, <see cref="IsDead"/>,
    ///   <see cref="HealthRatio"/>.
    ///
    /// Script-driven (no system): gameplay scripts call
    /// <see cref="Damage"/>/<see cref="Heal"/> directly, exactly like the
    /// per-template stats code this replaces.
    /// </summary>
    public class HealthComponent : GameComponent
    {
        private float _maxHealth = 100f;

        [Header("Health")]
        [Min(0)]
        [Step(1f)]
        public float MaxHealth
        {
            get => _maxHealth;
            set
            {
                // Non-negative max; lowering it clamps current into range so
                // scripts retuning Max mid-run never leave an inconsistent
                // current > max state.
                _maxHealth = MathF.Max(0f, value);
                if(!float.IsNaN(_currentHealth) && _currentHealth > _maxHealth)
                    _currentHealth = _maxHealth;
            }
        }

        private float _currentHealth = float.NaN; // NaN = never initialized → CurrentHealth falls back to full.
        private bool _dead;

        /// <summary>Current health; full until the first Damage/Heal. Getter-only (not serialized).</summary>
        [Browsable(false)]
        public float CurrentHealth => float.IsNaN(_currentHealth) ? MaxHealth : _currentHealth;

        /// <summary>True once health has reached zero and no heal has lifted it again.</summary>
        [Browsable(false)]
        public bool IsDead => _dead;

        /// <summary>Current/Max, clamped to [0, 1]; 0 when <see cref="MaxHealth"/> is zero.</summary>
        [Browsable(false)]
        public float HealthRatio => MaxHealth > 0f ? Math.Clamp(CurrentHealth / MaxHealth, 0f, 1f) : 0f;

        /// <summary>Fired after a damage application with the amount actually applied (the killing blow included).</summary>
        public event Action<float>? Damaged;

        /// <summary>Fired after a heal application with the amount actually applied.</summary>
        public event Action<float>? Healed;

        /// <summary>Fired exactly once when health reaches zero.</summary>
        public event Action? Died;

        public override void OnEnabled()
        {
            // Spawn/enable = full health; respawn flows that need otherwise
            // stay template-local (they restore via Heal after enabling).
            _currentHealth = MaxHealth;
            _dead = false;
            base.OnEnabled();
        }

        /// <summary>
        /// Applies damage (clamped to [0, <see cref="MaxHealth"/>]).
        /// Returns the new <see cref="CurrentHealth"/>. A dead component
        /// ignores further damage. Fires <see cref="Damaged"/> with the applied
        /// amount, then <see cref="Died"/> when this blow was lethal.
        /// </summary>
        public float Damage(float amount)
        {
            if(amount <= 0f || _dead)
                return CurrentHealth;

            var previous = CurrentHealth;
            var applied = Math.Min(amount, previous);
            _currentHealth = previous - applied;

            Damaged?.Invoke(applied);

            if(_currentHealth <= 0f)
            {
                _currentHealth = 0f;
                _dead = true;
                Died?.Invoke();
            }

            return CurrentHealth;
        }

        /// <summary>
        /// Applies healing (clamped to <see cref="MaxHealth"/>). Returns the
        /// new <see cref="CurrentHealth"/>. Healing from zero clears
        /// <see cref="IsDead"/>.
        /// </summary>
        public float Heal(float amount)
        {
            if(amount <= 0f)
                return CurrentHealth;

            var previous = CurrentHealth;
            var applied = Math.Min(amount, MaxHealth - previous);
            if(applied <= 0f)
                return CurrentHealth;

            _currentHealth = previous + applied;
            _dead = false;

            Healed?.Invoke(applied);
            return CurrentHealth;
        }
    }
}
