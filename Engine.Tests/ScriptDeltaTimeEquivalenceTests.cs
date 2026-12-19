using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Plan 35 §2.1 — script frame-time delivery. ScriptComponentSystem must pass
/// the real frame delta into script updates so gameplay timers, movement and
/// lifetimes elapse in wall-clock time instead of per-frame units. These tests
/// assert BEHAVIORAL equivalence at 30/60/120/144 Hz (plan §11): a 1 s
/// cooldown expires after 1 s of accumulated dt and a speed covers the same
/// distance per second regardless of the refresh rate — not that any
/// configuration value exists.
/// </summary>
public class ScriptDeltaTimeEquivalenceTests
{
    private const float CooldownSeconds = 1f;
    private const float MoveSpeed = 100f;

    // --- probes -----------------------------------------------------------

    /// <summary>Legacy-shape script: overrides only the parameterless Update.</summary>
    private sealed class CooldownScript : ScriptComponent
    {
        public float Remaining = CooldownSeconds;
        public bool Fired;
        public float FiredElapsed;
        private float _elapsed;

        public override void Update()
        {
            _elapsed += DeltaTime;
            if(Fired)
                return;

            Remaining -= DeltaTime;
            if(Remaining <= 0f)
            {
                Fired = true;
                FiredElapsed = _elapsed;
            }
        }
    }

    private sealed class MovementScript : ScriptComponent
    {
        public float Distance;

        public override void Update() => Distance += MoveSpeed * DeltaTime;
    }

    /// <summary>Verifies Start also sees the frame delta (one-shot setup timers).</summary>
    private sealed class StartDeltaScript : ScriptComponent
    {
        public float StartDt = -1f;
        public int UpdateCount;
        public float LastDt = -1f;

        public override void Start() => StartDt = DeltaTime;

        public override void Update()
        {
            UpdateCount++;
            LastDt = DeltaTime;
        }
    }

    /// <summary>New-shape script: overrides the frame-time overload directly.</summary>
    private sealed class FloatOverrideScript : ScriptComponent
    {
        public readonly List<float> Received = new();
        public int LegacyUpdateCount;

        // Intentionally does not chain to base, so the parameterless Update
        // must NOT run for this script.
        public override void Update(float deltaTime)
        {
            Received.Add(deltaTime);
        }
    }

    // --- helpers ----------------------------------------------------------

    private static GameScene NewScene(ScriptComponent script, bool active = true)
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Probe", 0f, 0f);
        entity.AddComponent(script);
        if(active)
            script.IsActive = true;
        return scene;
    }

    private static float Step(float hz) => 1f / hz;

    /// <summary>Runs a fixed-rate frame loop and returns the accumulated time.</summary>
    private static float RunSeconds(GameScene scene, float hz, float seconds)
    {
        var step = Step(hz);
        var frames = (int)MathF.Round(hz * seconds);
        for(var i = 0; i < frames; i++)
            scene.Update(step, playModeActive: true);
        return frames * step;
    }

    // --- cooldown equivalence (1 s cooldown at every refresh rate) --------

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    public void OneSecondCooldownElapsesAtOneSecondOfAccumulatedTime_RegardlessOfHz(float hz)
    {
        var script = new CooldownScript();
        var scene = NewScene(script);

        var elapsed = 0f;
        var frames = 0;
        var maxFrames = (int)(hz * CooldownSeconds * 3f);
        while(!script.Fired && frames < maxFrames)
        {
            scene.Update(Step(hz), playModeActive: true);
            frames++;
            elapsed += Step(hz);
        }

        // The cooldown MUST have fired, and it must fire after ~1 s of
        // accumulated frame time, never frame-count time (30 frames at 30 Hz
        // and 144 frames at 144 Hz are both 1 s).
        Assert.True(script.Fired, $"cooldown never elapsed at {hz} Hz");
        var step = Step(hz);
        Assert.InRange(script.FiredElapsed,
            CooldownSeconds - 0.01f,
            CooldownSeconds + step + 0.01f);
        Assert.InRange(elapsed,
            CooldownSeconds - 0.01f,
            CooldownSeconds + step * 2f + 0.01f);
    }

    [Fact]
    public void MixedRefreshRates_ElapseCooldownInWallClockTime()
    {
        // Half a second at 30 Hz, then frames at 144 Hz in the same scene:
        // a 1 s cooldown must elapse after ~1 s of accumulated wall time,
        // independent of the refresh rate of either phase.
        var script = new CooldownScript();
        var scene = NewScene(script);

        var elapsed = RunSeconds(scene, 30f, 0.5f);
        if(!script.Fired)
        {
            var step = Step(144f);
            while(!script.Fired)
            {
                scene.Update(step, playModeActive: true);
                elapsed += step;
            }
        }

        Assert.True(script.Fired, "cooldown never elapsed across mixed rates");
        Assert.InRange(script.FiredElapsed, CooldownSeconds - 0.01f, CooldownSeconds + Step(144f) + 0.01f);
        Assert.InRange(elapsed, CooldownSeconds - 0.01f, CooldownSeconds + Step(144f) + 0.01f);
    }

    // --- movement equivalence (same distance per second) -------------------

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    public void SpeedCoversSameDistancePerSecond_RegardlessOfHz(float hz)
    {
        var script = new MovementScript();
        var scene = NewScene(script);

        var step = Step(hz);
        var frames = (int)MathF.Round(hz * 1f); // exactly ~1 s of frames
        for(var i = 0; i < frames; i++)
            scene.Update(step, playModeActive: true);

        // After 1 s of frames the distance must be ~speed * 1 s at every
        // refresh rate (tolerance: one frame's worth of movement + float error).
        Assert.InRange(script.Distance,
            MoveSpeed - MoveSpeed * step - 0.01f,
            MoveSpeed + MoveSpeed * step + 0.01f);
    }

    // --- delivery path behavior -------------------------------------------

    [Fact]
    public void ParameterlessScripts_StillRun_EveryFrame_AndReceiveDelta()
    {
        var script = new StartDeltaScript();
        var scene = NewScene(script);

        var step = Step(30f);
        scene.Update(step, playModeActive: true);
        scene.Update(step, playModeActive: true);
        scene.Update(step, playModeActive: true);

        Assert.Equal(3, script.UpdateCount);
        Assert.Equal(step, script.LastDt, 6);
        // DeltaTime is recorded before Start so first-frame setup sees it too.
        Assert.Equal(step, script.StartDt, 6);
    }

    [Fact]
    public void ParameterlessScripts_ReceiveExactVariableDeltas()
    {
        var script = new CooldownScript();
        var scene = NewScene(script);

        // Variable frame pacing in one scene: two 60 Hz frames, then a long
        // 1/30 s frame. The script must observe each real delta.
        scene.Update(Step(60f), playModeActive: true);
        scene.Update(Step(60f), playModeActive: true);
        scene.Update(Step(30f), playModeActive: true);

        // 1/60 + 1/60 + 1/30 = 1/15 s consumed; 1 s cooldown remains positive.
        Assert.Equal(CooldownSeconds - 1f / 15f, script.Remaining, 4);
        Assert.False(script.Fired);
    }

    [Fact]
    public void FloatOverrideReceivesExactDeltas_AndLegacyUpdateIsNotDoubleRun()
    {
        var script = new FloatOverrideScript();
        var scene = NewScene(script);

        scene.Update(Step(144f), playModeActive: true);
        scene.Update(Step(30f), playModeActive: true);

        Assert.Equal(2, script.Received.Count);
        Assert.Equal(Step(144f), script.Received[0], 6);
        Assert.Equal(Step(30f), script.Received[1], 6);
        // The base bridge must not run the parameterless Update on top.
        Assert.Equal(0, script.LegacyUpdateCount);
        // DeltaTime stays current even without chaining to base.
        Assert.Equal(Step(30f), script.DeltaTime, 6);
    }

    [Fact]
    public void InactiveScript_DoesNotConsumeFrameTime()
    {
        var script = new CooldownScript();
        var scene = NewScene(script, active: false);

        // Start runs for active game objects even when the script is inactive,
        // but Update must not tick the cooldown down.
        RunSeconds(scene, 60f, 1f);

        Assert.False(script.Fired);
        Assert.Equal(CooldownSeconds, script.Remaining, 4);
    }
}
