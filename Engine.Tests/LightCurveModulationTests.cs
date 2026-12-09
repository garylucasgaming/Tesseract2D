using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 2 curve modulation: resolution order for the light
/// <c>ModulationCurve</c> field (empty → none, builtin/* → library, else a
/// .curve asset) and the modulation math applied per
/// <see cref="LightModulationMode"/>, following the CurveTests style.
/// </summary>
public class LightCurveModulationTests
{
    private static CurveKeyframe Key(float time, float value, CurveInterpolationMode mode = CurveInterpolationMode.Linear) => new()
    {
        Time = time,
        Value = value,
        Interpolation = mode,
    };

    // --- resolution ---------------------------------------------------------

    [Fact]
    public void EmptyKey_ResolvesToNoCurve()
    {
        Assert.Null(LightCurveResolver.Resolve(string.Empty));
        Assert.Null(LightCurveResolver.Resolve(null));
        Assert.Null(LightCurveResolver.Resolve("   "));
    }

    [Fact]
    public void BuiltinKeys_ResolveFromLibrary()
    {
        var sine = LightCurveResolver.Resolve(BuiltinLightCurves.SinePulseKey);
        var flicker = LightCurveResolver.Resolve(BuiltinLightCurves.FlickerKey);
        var fire = LightCurveResolver.Resolve(BuiltinLightCurves.FireKey);

        Assert.NotNull(sine);
        Assert.NotNull(flicker);
        Assert.NotNull(fire);
        Assert.Equal(BuiltinLightCurves.SinePulseKey, sine!.Name);
        Assert.NotEmpty(sine.Keyframes);
        Assert.NotEmpty(flicker!.Keyframes);
        Assert.NotEmpty(fire!.Keyframes);
    }

    [Fact]
    public void BuiltinInstancesAreSharedAndCaseInsensitive()
    {
        // Code-built instances are cached, not rebuilt per light.
        Assert.Same(
            BuiltinLightCurves.TryGetBuiltin(BuiltinLightCurves.SinePulseKey),
            LightCurveResolver.Resolve("builtin/SINE-PULSE"));

        Assert.Same(
            BuiltinLightCurves.TryGetBuiltin(BuiltinLightCurves.FireKey),
            LightCurveResolver.Resolve("builtin/fire"));
    }

    [Fact]
    public void UnknownBuiltinName_FallsBackToAssetPath()
    {
        // "builtin/nope" is not a library name, so it drops through to the
        // .curve asset path — which without a mounted project resolves to null
        // (Curve.TryLoad warns instead of throwing).
        Assert.False(BuiltinLightCurves.IsBuiltinKey("curves/other"));
        Assert.True(BuiltinLightCurves.IsBuiltinKey("builtin/nope"));
        Assert.Null(LightCurveResolver.Resolve("builtin/nope"));
    }

    [Fact]
    public void AssetKey_LoadsFromProjectCurvesFolder()
    {
        using var temp = new TempProjectRoot();
        var context = new EngineContext { CurrentProjectRoot = temp.Root, CurrentProjectName = "CurveTests" };

        var curve = new Curve
        {
            Name = "light-pulse",
            DefaultMode = CurveInterpolationMode.Linear,
            Keyframes = { Key(0.25f, 0.75f) },
        };
        Directory.CreateDirectory(context.CurvesPath);
        CurveSerializer.Save(curve, Path.Combine(context.CurvesPath, "light-pulse.curve"));

        var resolved = LightCurveResolver.Resolve("light-pulse", context);
        Assert.NotNull(resolved);
        Assert.Equal(0.75f, resolved!.Evaluate(0f)); // single key is constant
    }

    [Fact]
    public void MissingAssetKey_ResolvesToNull()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), "t2d-curve-tests-" + Guid.NewGuid().ToString("N"))
        };

        Assert.Null(LightCurveResolver.Resolve("does-not-exist", context));
    }

    // --- playback -----------------------------------------------------------

    [Fact]
    public void NoCurve_IsInactiveAndNeutral()
    {
        var state = new LightModulationState();
        state.Update(string.Empty, 0.25f);

        Assert.False(state.IsActive);
        Assert.Equal(1f, state.Sample);
        var (intensity, radius) = LightModulationState.Factors(LightModulationMode.Both, state.Sample, state.IsActive);
        Assert.Equal(1f, intensity);
        Assert.Equal(1f, radius);
    }

    [Fact]
    public void Playback_LoopsOverAuthoredSpan()
    {
        var state = new LightModulationState();
        state.Update(BuiltinLightCurves.SinePulseKey, 0.3f);
        state.Update(BuiltinLightCurves.SinePulseKey, 0.3f);
        state.Update(BuiltinLightCurves.SinePulseKey, 0.3f);
        state.Update(BuiltinLightCurves.SinePulseKey, 0.3f); // 1.2s total → wraps to 0.2

        Assert.True(state.IsActive);
        Assert.Equal(0.2f, state.Elapsed, 4f);
        Assert.Equal(BuiltinLightCurves.TryGetBuiltin(BuiltinLightCurves.SinePulseKey)!.Evaluate(0.2f), state.Sample, 4f);
    }

    [Fact]
    public void KeyChange_ReResolvesAndResetsClock()
    {
        var state = new LightModulationState();
        state.Update(BuiltinLightCurves.SinePulseKey, 0.5f);
        state.Update("builtin/fire", 0.25f);

        Assert.Equal(BuiltinLightCurves.FireKey, state.Curve!.Name);
        Assert.Equal(0.25f, state.Elapsed, 4f);
    }

    // --- modulation math ----------------------------------------------------

    [Fact]
    public void SinePulse_SweepsFullIntensityRange()
    {
        var curve = LightCurveResolver.Resolve(BuiltinLightCurves.SinePulseKey)!;

        Assert.Equal(0f, curve.Evaluate(0f), 4f);
        Assert.Equal(1f, curve.Evaluate(0.5f), 4f);
        Assert.Equal(0f, curve.Evaluate(1f), 4f);

        for(float t = 0f; t <= 1f; t += 0.1f)
        {
            var sample = curve.Evaluate(t);
            Assert.InRange(sample, 0f, 1f);
        }
    }

    [Fact]
    public void FlickerAndFire_StayInAuthoredRanges()
    {
        var flicker = LightCurveResolver.Resolve(BuiltinLightCurves.FlickerKey)!;
        var fire = LightCurveResolver.Resolve(BuiltinLightCurves.FireKey)!;

        for(float t = 0f; t <= 1f; t += 0.05f)
        {
            // Smooth (Catmull-Rom) segments may overshoot the authored keys a
            // little — the windows below leave room for that documented
            // behaviour while still pinning the overall shape.
            Assert.InRange(flicker.Evaluate(t), 0.35f, 1.05f);
            Assert.InRange(fire.Evaluate(t), 0.8f, 1.2f);
        }
    }

    [Fact]
    public void IntensityMode_ScalesIntensityOnly()
    {
        var (intensity, radius) = LightModulationState.Factors(LightModulationMode.Intensity, 0.5f, active: true);

        Assert.Equal(0.5f, intensity);
        Assert.Equal(1f, radius);
    }

    [Fact]
    public void RadiusMode_ScalesFalloffExtentOnly()
    {
        var (intensity, radius) = LightModulationState.Factors(LightModulationMode.Radius, 0.25f, active: true);

        Assert.Equal(1f, intensity);
        Assert.Equal(0.25f, radius);
    }

    [Fact]
    public void Both_CombinesFactors()
    {
        var (intensity, radius) = LightModulationState.Factors(LightModulationMode.Both, 0.75f, active: true);

        Assert.Equal(0.75f, intensity);
        Assert.Equal(0.75f, radius);
    }

    [Fact]
    public void NegativeSample_ClampsAtZero()
    {
        // A user curve dipping below zero must switch the light off, not
        // invert the tint or draw the falloff inside-out.
        var (intensity, radius) = LightModulationState.Factors(LightModulationMode.Both, -2f, active: true);

        Assert.Equal(0f, intensity);
        Assert.Equal(0f, radius);
    }

    [Fact]
    public void AppliedToLight_ScalesAuthoredValues()
    {
        // The wiring the render path uses: authored intensity/radius times the
        // mode-mapped factors of the current sample.
        var state = new LightModulationState();
        state.Update(BuiltinLightCurves.SinePulseKey, 0.5f); // sample peaks at 1

        const float intensity = 2f;
        const float radius = 100f;
        var (intensityFactor, radiusFactor) =
            LightModulationState.Factors(LightModulationMode.Both, state.Sample, state.IsActive);

        Assert.Equal(2f, intensity * intensityFactor, 4f);
        Assert.Equal(100f, radius * radiusFactor, 4f);
    }

    /// <summary>Scratch project root under the session temp dir, deleted on Dispose.</summary>
    private sealed class TempProjectRoot : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "t2d-curve-tests-" + Guid.NewGuid().ToString("N"));

        public TempProjectRoot() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch(IOException) { }
        }
    }
}
