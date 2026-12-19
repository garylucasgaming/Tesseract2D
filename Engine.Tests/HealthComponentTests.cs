using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Doc 35 §4.3: <see cref="HealthComponent"/> — minimal current/max state,
/// damage/heal with clamping and one-shot death notification. No armor,
/// elements, shields, status or respawn (template-local by design).
/// </summary>
public sealed class HealthComponentTests
{
    private static HealthComponent CreateHealth(float max = 100f)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var health = scene.Spawn("Unit", 0f, 0f).AddComponent<HealthComponent>();
        health.MaxHealth = max; // lowering max clamps current into range
        return health;
    }

    [Fact]
    public void SpawnsAtFullHealthAndClampsHealingToMax()
    {
        var health = CreateHealth(max: 50f);
        Assert.Equal(50f, health.CurrentHealth);
        Assert.False(health.IsDead);
        Assert.Equal(1f, health.HealthRatio);

        Assert.Equal(50f, health.Heal(10f)); // already full → no-op
        Assert.Equal(30f, health.Damage(20f));
        Assert.Equal(50f, health.Heal(999f)); // clamped at max
        Assert.Equal(50f, health.CurrentHealth);
    }

    [Fact]
    public void DamageClampsAtZeroAndFiresDeathExactlyOnce()
    {
        var health = CreateHealth(max: 10f);
        var damaged = new List<float>();
        var deaths = 0;
        health.Damaged += damaged.Add;
        health.Died += () => deaths++;

        Assert.Equal(4f, health.Damage(6f));
        Assert.Equal(0, deaths);

        // Overkill blow: clamps at zero, fires the killing-blow damage AND death once.
        Assert.Equal(0f, health.Damage(999f));
        Assert.Equal(6f, damaged[0]); // full amount applied (previous health covered it)
        Assert.Equal(4f, damaged[1]); // killing blow applied the remaining 4
        Assert.Equal(1, deaths);
        Assert.True(health.IsDead);
        Assert.Equal(0f, health.HealthRatio);

        // A dead component ignores further damage: no repeat death notification.
        Assert.Equal(0f, health.Damage(5f));
        Assert.Equal(0f, health.Damage(-1f)); // non-positive no-op
        Assert.Equal(1, deaths);
        Assert.Equal(2, damaged.Count);
    }

    [Fact]
    public void HealFromZeroRevivesAndHealEventsCarryAppliedAmounts()
    {
        var health = CreateHealth(max: 10f);
        var healed = new List<float>();
        health.Healed += healed.Add;
        health.Damage(10f);
        Assert.True(health.IsDead);

        Assert.Equal(3f, health.Heal(3f));
        Assert.Equal(3f, healed[0]);
        Assert.False(health.IsDead); // heal clears death; respawn rules stay template-local

        Assert.Equal(10f, health.Heal(7f));
        Assert.Equal(7f, healed[1]);
        Assert.Equal(10f, health.Heal(5f)); // full: no applied amount, no event
        Assert.Equal(2, healed.Count);
        Assert.Equal(10f, health.Heal(-2f));
        Assert.Equal(2, healed.Count);
    }

    [Fact]
    public void ReEnablingResetsToFullHealth()
    {
        var health = CreateHealth(max: 10f);
        health.Damage(10f);
        Assert.True(health.IsDead);

        health.isEnabled = false;
        health.isEnabled = true;

        Assert.Equal(10f, health.CurrentHealth);
        Assert.False(health.IsDead);
    }
}
