using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;
using Curve = Engine.Core.Runtime.Curve; // Disambiguate from MonoGame's Curve

namespace Engine.Tests;

/// <summary>
/// Particle plan M2 (doc 36 §3.2): <see cref="ParticleUpdateSystem"/> —
/// rate/burst emission with loop replay, MaxParticles cap, swap-with-tail
/// compaction under churn, over-lifetime curve sampling (t=0/t=1 exact via
/// the internal seam, end-to-end at sampled ages), gravity along screen-down
/// (+Y), Local-vs-World simulation space, disable/destroy pool clearing and
/// the editor-viewport (UsedInEditor) preview path. M5 additions: noise
/// turbulence (0 = exact pre-M5 pass, seeded samplers), clean replay on
/// re-enable, and the explicit Play()/Stop() seam.
/// </summary>
public sealed class ParticleUpdateSystemTests
{
    private static (GameScene Scene, GameObject Entity, ParticleEmitterComponent Emitter) CreateScene(
        float x = 0f, float y = 0f, bool playState = true)
    {
        var context = new EngineContext { PlayState = playState };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var entity = scene.Spawn("Particles", x, y);
        var emitter = entity.AddComponent<ParticleEmitterComponent>();
        return (scene, entity, emitter);
    }

    private static ParticleUpdateSystem System(GameScene scene)
    {
        var system = scene.Systems.GetSystem<ParticleUpdateSystem>();
        Assert.NotNull(system); // registration smoke: gameplay band, next to LifetimeSystem
        return system!;
    }

    private static Curve LinearCurve(float startValue, float endValue)
    {
        var curve = new Curve { Name = "test" };
        curve.Keyframes.Add(new CurveKeyframe { Time = 0f, Value = startValue, Interpolation = CurveInterpolationMode.Linear });
        curve.Keyframes.Add(new CurveKeyframe { Time = 1f, Value = endValue, Interpolation = CurveInterpolationMode.Linear });
        return curve;
    }

    [Fact]
    public void RateOverTimeSpawnsTheExpectedCountPerFrame()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);
        Assert.True(system.UsedInEditor); // editor viewport preview contract

        emitter.RateOverTime = 10f; // 1 particle per 0.1s update
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        for(var i = 0; i < 5; i++)
            scene.Update(0.1f, playModeActive: true);

        Assert.Equal(5, system.GetLiveParticleCount(emitter));
        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(5, batch.Count);
        Assert.Equal(Vector2.Zero, batch.Positions[0]); // zero speed: spawned at the emitter origin
    }

    [Fact]
    public void BurstFiresCountOnceAtItsTime()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.Looping = false;
        emitter.Bursts.Add(new ParticleBurst(0.25f, 7));

        scene.Update(0.1f, playModeActive: true); // 0.1
        scene.Update(0.1f, playModeActive: true); // 0.2
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        scene.Update(0.1f, playModeActive: true); // 0.3 crosses the burst Time
        Assert.Equal(7, system.GetLiveParticleCount(emitter));

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(7, system.GetLiveParticleCount(emitter)); // fires once per playback, no replay
    }

    [Fact]
    public void BurstReplaysEachLoopCycle()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.StartLifetime = 0.2f; // loop period = max(0.25, 0.2) = 0.25
        emitter.StartSpeed = 0f;
        emitter.Looping = true;
        emitter.Bursts.Add(new ParticleBurst(0.25f, 7));

        for(var i = 0; i < 4; i++)
            scene.Update(0.05f, playModeActive: true);
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // t = 0.2, burst not reached

        scene.Update(0.05f, playModeActive: true); // t = 0.25: burst fires, playback wraps
        Assert.Equal(7, system.GetLiveParticleCount(emitter));

        for(var i = 0; i < 3; i++)
            scene.Update(0.05f, playModeActive: true); // playback 0.05..0.15
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // first cycle's particles expired

        scene.Update(0.05f, playModeActive: true); // playback 0.2: burst not reached yet
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        scene.Update(0.05f, playModeActive: true); // playback 0.25: burst replayed, wrap
        Assert.Equal(7, system.GetLiveParticleCount(emitter));
    }

    [Fact]
    public void MaxParticlesCapIsEnforcedAndSpawnsBeyondItAreDropped()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 100f; // 10 spawns per 0.1s update
        emitter.MaxParticles = 5;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true); // 30 spawn attempts, capped at 5

        Assert.Equal(5, system.GetLiveParticleCount(emitter));
        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(5, batch.Count);
    }

    [Fact]
    public void CompactionKeepsTheLiveSetCorrectUnderChurn()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 100f; // 5 spawns per 0.05s update
        emitter.StartLifetime = 0.3f; // particles live 6 updates → steady state 5 * 6 = 30
        emitter.MaxParticles = 50;
        emitter.StartSpeed = 0f;

        for(var i = 0; i < 60; i++)
            scene.Update(0.05f, playModeActive: true);

        // Swap-with-tail compaction removed every expired particle; the live
        // count settled at rate * lifetime (30) instead of growing unbounded.
        var live = system.GetLiveParticleCount(emitter);
        Assert.InRange(live, 25, 35);

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(live, batch.Count);
    }

    [Fact]
    public void CurveSamplingClampsToOneAndFallsBackWhenDisabled()
    {
        var curve = LinearCurve(0f, 1f);
        Assert.Equal(0f, ParticleUpdateSystem.SampleCurve(curve, 0f, 999f), 4);
        Assert.Equal(1f, ParticleUpdateSystem.SampleCurve(curve, 1f, 999f), 4);
        Assert.Equal(1f, ParticleUpdateSystem.SampleCurve(curve, 5f, 999f), 4); // t clamps to 1
        Assert.Equal(999f, ParticleUpdateSystem.SampleCurve(null, 0.5f, 999f)); // empty slot = fallback
    }

    [Fact]
    public void OverLifetimeCurvesApplyEndToEnd()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        // Seeded via the internal test seam so no mounted project is needed.
        system.SetCurveForTesting("test/size", LinearCurve(0f, 1f));
        system.SetCurveForTesting("test/color", LinearCurve(0f, 1f));
        system.SetCurveForTesting("test/rotation", LinearCurve(0f, 2f));

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 0.2f;
        emitter.StartSpeed = 0f;
        emitter.StartSize = 2f;
        emitter.StartRotation = 90f; // degrees → radians at spawn
        emitter.SizeCurvePath = "test/size";
        emitter.ColorCurvePath = "test/color";
        emitter.RotationCurvePath = "test/rotation";

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // 0.1: burst fires; the particle ages dt on its spawn frame → t = 0.25
        Assert.True(system.TryGetParticleBatch(emitter, out var atQuarter));
        Assert.Equal(1, atQuarter.Count);
        Assert.Equal(0.5f, atQuarter.Sizes[0], 4);                               // size curve multiplies: 2 * 0.25
        Assert.Equal(new Color(0.25f, 0.25f, 0.25f, 0.25f), atQuarter.Colors[0]); // color curve multiplies: 1 * 0.25
        Assert.Equal(90f * MathF.PI / 180f + 0.5f, atQuarter.Rotations[0], 4);   // start + 2 * 0.25

        scene.Update(0.05f, playModeActive: true); // age 0.1 / 0.2 → t = 0.5
        scene.Update(0.05f, playModeActive: true); // age 0.15 / 0.2 → t = 0.75
        Assert.True(system.TryGetParticleBatch(emitter, out var atThreeQuarters));
        Assert.Equal(1.5f, atThreeQuarters.Sizes[0], 4);                            // 2 * 0.75
        Assert.Equal(new Color(0.75f, 0.75f, 0.75f, 0.75f), atThreeQuarters.Colors[0]); // 1 * 0.75
        Assert.Equal(90f * MathF.PI / 180f + 1.5f, atThreeQuarters.Rotations[0], 4);   // start + 2 * 0.75
    }

    [Fact]
    public void GravityPullsAlongScreenDown()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.GravityModifier = 100f;

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // 0.1: spawn + integrate (v = 5 down, y += 0.25)
        scene.Update(0.05f, playModeActive: true); // v = 10 down, y += 0.5

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        // MonoGame screen coords are +Y down: gravity accelerates toward +Y.
        Assert.Equal(0f, batch.Positions[0].X, 3);
        Assert.Equal(0.75f, batch.Positions[0].Y, 3);
    }

    [Fact]
    public void GravityCurveScalesTheGravityModifier()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        system.SetCurveForTesting("test/gravity", LinearCurve(0f, 1f));
        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.GravityModifier = 100f;
        emitter.GravityCurvePath = "test/gravity";

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // spawn frame: age 0.05/5 → t = 0.01 → gravity scale 0.01

        // accel = 100 * 0.01 * 0.05 = 0.05 → v = 0.05 down, y += 0.0025.
        // The curve scales the flat GravityModifier (0 at t=0 would freeze it).
        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(0.0025f, batch.Positions[0].Y, 4);
    }

    [Fact]
    public void LocalSimulationSpaceFollowsTheEmitterTransform()
    {
        var (scene, entity, emitter) = CreateScene(x: 100f, y: 50f);
        var system = System(scene);
        var transform = entity.GetComponent<TransformComponent>();
        transform.Rotation = MathF.PI / 2f; // local +X rotates to world +Y (down)

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 10f;
        emitter.SimulationSpace = ParticleSimulationSpace.Local; // default

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // spawn at the emitter origin (world 100, 50)
        scene.Update(0.05f, playModeActive: true); // offset (0.5, 0) local → world (0, 0.5)

        transform.X = 200f; // move the emitter AFTER spawning
        scene.Update(0.05f, playModeActive: true); // offset (1.0, 0) local → rotated with the emitter

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        // Local particles follow the emitter and rotate with it (position +
        // rotation; scale/hierarchy ignored in M2). Offset after 3 integrate
        // steps: (1.5, 0) local → rotated (0, 1.5) → world (200, 51.5).
        Assert.Equal(200f, batch.Positions[0].X, 3);
        Assert.Equal(51.5f, batch.Positions[0].Y, 3);
    }

    [Fact]
    public void WorldSimulationSpaceStaysPutWhenTheEmitterMoves()
    {
        var (scene, entity, emitter) = CreateScene(x: 100f, y: 50f);
        var system = System(scene);
        var transform = entity.GetComponent<TransformComponent>();
        transform.Rotation = MathF.PI / 2f;

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 10f;
        emitter.SimulationSpace = ParticleSimulationSpace.World;

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // spawn in absolute world space
        scene.Update(0.05f, playModeActive: true); // drift (0, 0.5) from the spawn point

        transform.X = 200f; // move the emitter AFTER spawning
        scene.Update(0.05f, playModeActive: true);

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        // World particles keep simulating from where they spawned.
        Assert.InRange(batch.Positions[0].X, 95f, 105f);
        Assert.InRange(batch.Positions[0].Y, 50f, 52f);
    }

    [Fact]
    public void DisablingTheEmitterClearsItsPoolAndRestartEnablesPlayback()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 10f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(2, system.GetLiveParticleCount(emitter));

        emitter.isEnabled = false;
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // pool cleared
        Assert.False(system.TryGetParticleBatch(emitter, out _));

        emitter.isEnabled = true;
        scene.Update(0.1f, playModeActive: true); // PlayOnAwake restarts playback from t=0
        Assert.Equal(1, system.GetLiveParticleCount(emitter));
    }

    [Fact]
    public void DestroyedEntityClearsTheEmitterPool()
    {
        var (scene, entity, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 10f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, system.GetLiveParticleCount(emitter));

        entity.Destroy();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(0, system.GetLiveParticleCount(emitter));
        Assert.False(system.TryGetParticleBatch(emitter, out _));
    }

    [Fact]
    public void PlayOnAwakeFalseStaysIdleUntilExplicitlyPlayed()
    {
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 10f;
        emitter.StartLifetime = 5f;
        emitter.PlayOnAwake = false;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // pool stays empty
        Assert.False(emitter.isPlaying);
    }

    [Fact]
    public void SimulatesInTheEditorViewportWhenPlayModeIsOff()
    {
        // UsedInEditor = true: SystemsManager's play-mode gate lets the system
        // run with playModeActive = false, so the editor viewport previews.
        var (scene, _, emitter) = CreateScene(playState: false);
        var system = System(scene);

        emitter.RateOverTime = 10f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: false);
        scene.Update(0.1f, playModeActive: false);

        Assert.Equal(2, system.GetLiveParticleCount(emitter));
    }

    // --- M5: turbulence + polish -------------------------------------------

    [Fact]
    public void TurbulenceZeroKeepsTheExactPreM5Trajectory()
    {
        // Contract guard for the no-sampling path: with strength 0 (the
        // default) the pass must be byte-identical to the M2 gravity math —
        // same numbers as GravityPullsAlongScreenDown, asserted explicitly
        // against the TurbulenceStrength knob.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.GravityModifier = 100f;
        emitter.TurbulenceStrength = 0f;

        scene.Update(0.05f, playModeActive: true);
        scene.Update(0.05f, playModeActive: true);
        scene.Update(0.05f, playModeActive: true);

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(0f, batch.Positions[0].X, 3);
        Assert.Equal(0.75f, batch.Positions[0].Y, 3);
    }

    [Fact]
    public void TurbulencePerturbsTheTrajectoryAndReproducesAcrossRuns()
    {
        // Two independent scenes with identical setup: Point emission and
        // zero randomness consume no RNG at all, and the turbulence samplers
        // are seeded (seeds 0/1, frequency 0.05), so both runs must agree to
        // the last float. With StartSpeed 0 and no gravity the pre-M5
        // trajectory sits at the exact origin — any nonzero offset is the
        // noise kick.
        var (sceneA, _, emitterA) = CreateScene();
        var (sceneB, _, emitterB) = CreateScene();
        var systemA = System(sceneA);
        var systemB = System(sceneB);

        foreach(var emitter in new[] { emitterA, emitterB })
        {
            emitter.RateOverTime = 0f;
            emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
            emitter.StartLifetime = 5f;
            emitter.StartSpeed = 0f;
            emitter.TurbulenceStrength = 100f;
        }

        foreach(var scene in new[] { sceneA, sceneB })
        {
            scene.Update(0.1f, playModeActive: true);
            scene.Update(0.1f, playModeActive: true);
            scene.Update(0.1f, playModeActive: true);
        }

        Assert.True(systemA.TryGetParticleBatch(emitterA, out var batchA));
        Assert.True(systemB.TryGetParticleBatch(emitterB, out var batchB));
        Assert.Equal(1, batchA.Count);

        Assert.Equal(batchA.Positions[0], batchB.Positions[0]); // seeded reproducibility
        Assert.True(batchA.Positions[0].Length() > 0.01f,
            $"turbulence kick too small to observe: {batchA.Positions[0]}"); // != the origin trajectory
    }

    [Fact]
    public void TurbulenceVariesAcrossParticlesAtDifferentWorldPositions()
    {
        // Two bursts spawn in World space 100 units apart (the emitter is
        // moved between them), so the two particles sample different noise
        // cells. With turbulence off both would keep StartSpeed 0 and sit
        // exactly at their spawn points; the noise-driven acceleration
        // compounds quadratically (≈ n · strength · dt² · k²/2 ≈ 128·n after
        // 32 steps), so a >1px drift from either spawn point requires an
        // effectively impossible |n| < 0.008 in both axes at both sites.
        var (scene, entity, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0.1f, 1));
        emitter.Bursts.Add(new ParticleBurst(0.2f, 1));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.SimulationSpace = ParticleSimulationSpace.World;
        emitter.TurbulenceStrength = 100f;

        scene.Update(0.05f, playModeActive: true); // 0.05
        scene.Update(0.05f, playModeActive: true); // 0.1: burst 1 spawns at (0, 0)
        entity.GetComponent<TransformComponent>().X = 100f;
        scene.Update(0.05f, playModeActive: true); // 0.15
        scene.Update(0.05f, playModeActive: true); // 0.2: burst 2 spawns at (100, 0)

        for(var i = 0; i < 30; i++)
            scene.Update(0.05f, playModeActive: true);

        Assert.True(system.TryGetParticleBatch(emitter, out var batch));
        Assert.Equal(2, batch.Count);

        Assert.True(Vector2.Distance(batch.Positions[0], Vector2.Zero) > 1f,
            $"particle 1 did not drift from its spawn point: {batch.Positions[0]}");
        Assert.True(Vector2.Distance(batch.Positions[1], new Vector2(100f, 0f)) > 1f,
            $"particle 2 did not drift from its spawn point: {batch.Positions[1]}");
    }

    [Fact]
    public void ReEnableReplaysFromScratchAndTimeZeroBurstsRefire()
    {
        // Disable prunes the pool; re-enable starts playback at t=0 with a
        // fresh emission accumulator, so a burst authored at Time 0 fires
        // again on the first enabled frame instead of the resumed timeline.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0f, 3));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(3, system.GetLiveParticleCount(emitter));
        scene.Update(0.1f, playModeActive: true); // playback 0.2
        scene.Update(0.1f, playModeActive: true); // playback 0.3

        emitter.isEnabled = false;
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        emitter.isEnabled = true;
        scene.Update(0.1f, playModeActive: true); // replay: the Time-0 burst fires again
        Assert.Equal(3, system.GetLiveParticleCount(emitter));
        Assert.Equal(0.1f, emitter.playbackTime, 4); // restarted at 0, not resumed at 0.3+
    }

    [Fact]
    public void ExplicitPlayAndStopControlIdleAndReplay()
    {
        // M5 seam: PlayOnAwake=false stays idle through updates AND through a
        // disable/enable cycle; Play() starts it with a full restart (the
        // Time-0 burst fires), Stop() returns to idle, and Play() after
        // Stop() replays from scratch.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.Bursts.Add(new ParticleBurst(0f, 3));
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.PlayOnAwake = false;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // idle

        emitter.isEnabled = false;
        scene.Update(0.1f, playModeActive: true);
        emitter.isEnabled = true;
        scene.Update(0.1f, playModeActive: true); // re-enable does NOT auto-play PlayOnAwake=false
        Assert.Equal(0, system.GetLiveParticleCount(emitter));
        Assert.False(emitter.isPlaying);

        emitter.Play();
        scene.Update(0.1f, playModeActive: true); // request consumed: full restart
        Assert.Equal(3, system.GetLiveParticleCount(emitter));
        Assert.True(emitter.isPlaying);
        Assert.Equal(0.1f, emitter.playbackTime, 4);

        emitter.Stop();
        scene.Update(0.1f, playModeActive: true); // request consumed: back to idle
        Assert.Equal(0, system.GetLiveParticleCount(emitter));
        Assert.False(emitter.isPlaying);
        Assert.False(system.TryGetParticleBatch(emitter, out _));

        emitter.Play();
        scene.Update(0.1f, playModeActive: true); // Play after Stop replays from scratch
        Assert.Equal(3, system.GetLiveParticleCount(emitter));
    }

    [Fact]
    public void PauseHaltsTheSimulationPassAndResumeContinues()
    {
        // T3 preview seam: pause freezes the whole pass — the clock holds, no
        // rate spawns, no integration — while the pool keeps its live
        // particles, so the render system keeps drawing the frozen frame.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 10f; // 1 particle per 0.1s update
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, system.GetLiveParticleCount(emitter));

        emitter.Pause();
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.True(emitter.isPaused);
        Assert.Equal(1, system.GetLiveParticleCount(emitter)); // frozen: no new spawns
        Assert.Equal(0.1f, emitter.playbackTime, 4); // clock held at the pause point
        Assert.True(system.TryGetParticleBatch(emitter, out var batch)); // frame still renders
        Assert.Equal(1, batch.Count);

        emitter.Resume();
        scene.Update(0.1f, playModeActive: true);
        Assert.False(emitter.isPaused);
        Assert.Equal(2, system.GetLiveParticleCount(emitter));
        Assert.Equal(0.2f, emitter.playbackTime, 4); // continues from the held clock
    }

    [Fact]
    public void PauseIsClearedByPlayStopAndDisableCycles()
    {
        // Play()/Stop() are full resets (fresh restart / idle), and a
        // disable/enable cycle prunes the emitter — all three clear the pause
        // flag so no emitter can get stuck frozen. PlayOnAwake=false keeps
        // Stop() at idle (PlayOnAwake=true would replay on the same pass,
        // which is the documented pre-M5 behavior).
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 10f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.PlayOnAwake = false;

        emitter.Pause();
        emitter.Play();
        scene.Update(0.1f, playModeActive: true);
        Assert.False(emitter.isPaused); // Play is a fresh restart
        Assert.True(emitter.isPlaying);

        emitter.Pause();
        emitter.Stop();
        scene.Update(0.1f, playModeActive: true);
        Assert.False(emitter.isPaused);
        Assert.False(emitter.isPlaying);

        emitter.Pause();
        emitter.isEnabled = false;
        scene.Update(0.1f, playModeActive: true);
        emitter.isEnabled = true;
        scene.Update(0.1f, playModeActive: true);
        Assert.False(emitter.isPaused); // pruning reset the runtime flags
        Assert.False(emitter.isPlaying); // still idle (PlayOnAwake=false)
    }

    [Fact]
    public void ScrubSeeksTheClockWhilePausedAndSkipsPassedBursts()
    {
        // T3 scrub: the clock moves to the target, live particles are not
        // resimulated, bursts between the old position and the target never
        // fire, and resuming plays the schedule onward from the scrub point.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.Looping = false;
        emitter.Bursts.Add(new ParticleBurst(1.0f, 7));

        for(var i = 0; i < 3; i++)
            scene.Update(0.1f, playModeActive: true); // playback 0.3
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        emitter.Pause();
        emitter.Scrub(0.9f);
        scene.Update(0.1f, playModeActive: true); // request consumed while paused
        Assert.Equal(0.9f, emitter.playbackTime, 4);
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // no resimulation

        scene.Update(0.1f, playModeActive: true); // still paused: clock frozen at the seek
        Assert.Equal(0.9f, emitter.playbackTime, 4);

        emitter.Resume();
        scene.Update(0.1f, playModeActive: true); // 0.9 → 1.0 crosses the burst
        Assert.Equal(7, system.GetLiveParticleCount(emitter));
    }

    [Fact]
    public void ScrubForwardSkipsTheBurstStormAndLoopingReplaysTheCycle()
    {
        // Scrubbing PAST several bursts must not fire them (the burst window
        // rebases at the scrub point); a looping emitter then replays the
        // schedule from the top on the next wrap.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.StartLifetime = 5f; // loop period 5
        emitter.StartSpeed = 0f;
        emitter.Looping = true;
        emitter.Bursts.Add(new ParticleBurst(0.5f, 3));
        emitter.Bursts.Add(new ParticleBurst(1.0f, 3));
        emitter.Bursts.Add(new ParticleBurst(2.0f, 3));

        for(var i = 0; i < 3; i++)
            scene.Update(0.1f, playModeActive: true); // playback 0.3
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        emitter.Pause();
        emitter.Scrub(4.8f);
        scene.Update(0.1f, playModeActive: true); // seek consumed while paused
        Assert.Equal(4.8f, emitter.playbackTime, 4);
        Assert.Equal(0, system.GetLiveParticleCount(emitter)); // 0.5/1.0/2.0 all skipped

        for(var i = 0; i < 5; i++)
            scene.Update(0.1f, playModeActive: true); // frozen at the scrub point
        Assert.Equal(4.8f, emitter.playbackTime, 4);
        Assert.Equal(0, system.GetLiveParticleCount(emitter));

        emitter.Resume();
        scene.Update(0.1f, playModeActive: true); // resumes from the held clock
        Assert.Equal(4.9f, emitter.playbackTime, 4);
        scene.Update(0.1f, playModeActive: true); // crosses the period and wraps
        Assert.True(emitter.playbackTime <= 0.01f);
        for(var i = 0; i < 5; i++)
            scene.Update(0.1f, playModeActive: true); // 0.1 … 0.5: the 0.5 burst replays
        Assert.Equal(3, system.GetLiveParticleCount(emitter));
    }

    [Fact]
    public void ScrubClampsAtTheLoopPeriodForOneShots()
    {
        // One-shot playback clamps at the period, exactly like AdvancePlayback.
        var (scene, _, emitter) = CreateScene();
        var system = System(scene);

        emitter.RateOverTime = 0f;
        emitter.StartLifetime = 5f;
        emitter.StartSpeed = 0f;
        emitter.Looping = false;

        emitter.Scrub(99f);
        scene.Update(0.1f, playModeActive: true); // request consumed
        Assert.Equal(5f, emitter.playbackTime, 3);
        Assert.Equal(0, system.GetLiveParticleCount(emitter));
    }
}
