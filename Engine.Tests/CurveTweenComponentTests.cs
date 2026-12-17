using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Contract for <see cref="CurveTweenComponent"/> / <see cref="CurveTweenSystem"/>:
/// pure curve sampler with its own playback clock (Once/Loop/PingPong),
/// Play/Stop/Pause/Resume API, serialization round-trip with runtime state
/// withheld, and play-mode system advance before scripts.
/// </summary>
public sealed class CurveTweenComponentTests
{
    private static Curve LinearRamp(float from, float to) => new()
    {
        Name = "ramp",
        DefaultMode = CurveInterpolationMode.Linear,
        Keyframes =
        {
            new CurveKeyframe { Time = 0f, Value = from, Interpolation = CurveInterpolationMode.Linear },
            new CurveKeyframe { Time = 1f, Value = to, Interpolation = CurveInterpolationMode.Linear },
        },
    };

    private static string CreateTempProject(float from = 0f, float to = 10f)
    {
        string root = Path.Combine(Path.GetTempPath(), "t2d-curve-tween-" + Guid.NewGuid().ToString("N"));
        string curves = Path.Combine(root, "Content", "Assets", "Curves");
        Directory.CreateDirectory(curves);
        CurveSerializer.Save(LinearRamp(from, to), Path.Combine(curves, "ramp.curve"));
        return root;
    }

    private static string CreateTempProjectWithCurve(out EngineContext previous)
    {
        previous = EngineContext.Current;
        string root = CreateTempProject();
        EngineContext.Current = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "CurveTweenTests",
        };
        return root;
    }

    [Fact]
    public void SettingsRoundTrip_RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "Tweened" };
        source.AddComponent(new CurveTweenComponent
        {
            CurvePath = "enemy_hit_wobble",
            Duration = 0.45f,
            LoopMode = CurveTweenLoopMode.PingPong,
            PlayOnStart = false,
        });

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exported = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(CurveTweenComponent)]);
        foreach (var runtimeKey in new[]
                 {
                     "IsPlaying", "IsPaused", "Completed", "Elapsed", "NormalizedTime", "Value", "BoundCurve", "HasCurve",
                 })
            Assert.False(exported.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<CurveTweenComponent>();
        Assert.NotNull(restored);
        Assert.Equal("enemy_hit_wobble", restored.CurvePath);
        Assert.Equal(0.45f, restored.Duration, 3);
        Assert.Equal(CurveTweenLoopMode.PingPong, restored.LoopMode);
        Assert.False(restored.PlayOnStart);
        Assert.False(restored.IsPlaying);
        Assert.Equal(0f, restored.NormalizedTime);
    }

    [Fact]
    public void OncePlaysCurveOverDurationAndCompletes()
    {
        string root = CreateTempProjectWithCurve(out var previous);
        try
        {
            var component = new CurveTweenComponent
            {
                CurvePath = "ramp",
                Duration = 2f,
                LoopMode = CurveTweenLoopMode.Once,
                PlayOnStart = false,
            };

            component.Play();
            Assert.True(component.HasCurve);
            Assert.True(component.IsPlaying);
            Assert.Equal(0f, component.Value, 3);
            Assert.Equal(0f, component.NormalizedTime, 3);

            component.Advance(1f);
            Assert.Equal(0.5f, component.NormalizedTime, 3);
            Assert.Equal(5f, component.Value, 3);
            Assert.False(component.Completed);

            component.Advance(1f);
            Assert.Equal(1f, component.NormalizedTime, 3);
            Assert.Equal(10f, component.Value, 3);
            Assert.True(component.Completed);
            Assert.False(component.IsPlaying);

            // Further advances hold the final sample.
            component.Advance(1f);
            Assert.Equal(10f, component.Value, 3);

            component.Stop();
            Assert.False(component.IsPlaying);
            Assert.False(component.Completed);
            Assert.Equal(0f, component.NormalizedTime, 3);
            Assert.Equal(0f, component.Value, 3);
        }
        finally
        {
            EngineContext.Current = previous;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoopWrapsAndPingPongReverses()
    {
        string root = CreateTempProjectWithCurve(out var previous);
        try
        {
            var component = new CurveTweenComponent
            {
                CurvePath = "ramp",
                Duration = 1f,
                LoopMode = CurveTweenLoopMode.Loop,
                PlayOnStart = false,
            };

            component.Play();
            component.Advance(1.25f);
            Assert.True(component.IsPlaying);
            Assert.False(component.Completed);
            Assert.Equal(0.25f, component.NormalizedTime, 3);
            Assert.Equal(2.5f, component.Value, 3);

            component.LoopMode = CurveTweenLoopMode.PingPong;
            component.Play();
            component.Advance(0.25f);
            Assert.Equal(0.25f, component.NormalizedTime, 3);
            component.Advance(0.75f); // reaches 1.0 (turnaround)
            Assert.Equal(1f, component.NormalizedTime, 3);
            Assert.Equal(10f, component.Value, 3);
            component.Advance(0.25f); // return leg: 0.75
            Assert.Equal(0.75f, component.NormalizedTime, 3);
            Assert.Equal(7.5f, component.Value, 3);
        }
        finally
        {
            EngineContext.Current = previous;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PauseResumeAndStopControlTheClock()
    {
        string root = CreateTempProjectWithCurve(out var previous);
        try
        {
            var component = new CurveTweenComponent
            {
                CurvePath = "ramp",
                Duration = 1f,
                LoopMode = CurveTweenLoopMode.Once,
                PlayOnStart = false,
            };

            component.Play();
            component.Advance(0.4f);
            Assert.Equal(0.4f, component.NormalizedTime, 3);

            component.Pause();
            Assert.True(component.IsPaused);
            component.Advance(0.4f);
            Assert.Equal(0.4f, component.NormalizedTime, 3);

            component.Resume();
            Assert.False(component.IsPaused);
            component.Advance(0.1f);
            Assert.Equal(0.5f, component.NormalizedTime, 3);

            component.Stop();
            component.Advance(0.5f);
            Assert.Equal(0f, component.NormalizedTime, 3);
            Assert.False(component.IsPlaying);
        }
        finally
        {
            EngineContext.Current = previous;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SystemAutoStartsAdvancesInPlayModeAndResetsOnSimulationStop()
    {
        string root = CreateTempProjectWithCurve(out var previous);
        try
        {
            var context = EngineContext.Current;
            context.PlayState = true;
            using var session = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: session);
            Assert.NotNull(scene.Systems.GetSystem<CurveTweenSystem>());

            var entity = scene.Spawn("Tweened", 0f, 0f);
            var tween = entity.AddComponent<CurveTweenComponent>();
            tween.CurvePath = "ramp";
            tween.Duration = 1f;
            tween.LoopMode = CurveTweenLoopMode.Once;
            tween.PlayOnStart = true;

            scene.Update(0.25f, playModeActive: true);
            Assert.True(tween.IsPlaying);
            Assert.Equal(0.25f, tween.NormalizedTime, 3);
            Assert.Equal(2.5f, tween.Value, 3);

            scene.Update(0.75f, playModeActive: true);
            Assert.True(tween.Completed);
            Assert.Equal(10f, tween.Value, 3);

            // Stopped/editor frames do not advance the tween.
            scene.Update(1f, playModeActive: false);
            Assert.Equal(10f, tween.Value, 3);

            // Stop hook resets playback and PlayOnStart re-arms it.
            scene.Systems.ResetSimulationStates();
            Assert.False(tween.IsPlaying);
            Assert.False(tween.Completed);
            Assert.Equal(0f, tween.Value, 3);

            scene.Update(0.1f, playModeActive: true);
            Assert.True(tween.IsPlaying);
            Assert.Equal(0.1f, tween.NormalizedTime, 3);
        }
        finally
        {
            EngineContext.Current = previous;
            Directory.Delete(root, recursive: true);
        }
    }
}
