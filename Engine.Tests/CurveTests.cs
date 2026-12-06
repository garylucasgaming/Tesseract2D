using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

public class CurveTests
{
    private static CurveKeyframe Key(float time, float value, CurveInterpolationMode mode) => new()
    {
        Time = time,
        Value = value,
        Interpolation = mode,
    };

    // --- evaluation ---------------------------------------------------------

    [Fact]
    public void EvaluateLinearInterpolatesBetweenKeys()
    {
        var curve = new Curve
        {
            Name = "linear",
            DefaultMode = CurveInterpolationMode.Linear,
            Keyframes = { Key(0f, 0f, CurveInterpolationMode.Linear), Key(2f, 10f, CurveInterpolationMode.Linear) },
        };

        Assert.Equal(0f, curve.Evaluate(-5f)); // clamps before the first key
        Assert.Equal(5f, curve.Evaluate(1f));
        Assert.Equal(10f, curve.Evaluate(9f)); // clamps after the last key
    }

    [Fact]
    public void EvaluateSingleKeyIsConstant()
    {
        var curve = new Curve
        {
            Name = "flat",
            Keyframes = { Key(1f, 7f, CurveInterpolationMode.Smooth) },
        };

        Assert.Equal(7f, curve.Evaluate(0f));
        Assert.Equal(7f, curve.Evaluate(100f));
    }

    [Fact]
    public void EvaluateEmptyCurveThrows()
    {
        var curve = new Curve { Name = "empty" };
        Assert.Throws<InvalidOperationException>(() => curve.Evaluate(0f));
    }

    [Fact]
    public void EvaluateMonotoneCubicNeverOvershoots()
    {
        // Rising sequence: a monotone cubic must stay inside the key values.
        var curve = new Curve
        {
            Name = "monotone",
            DefaultMode = CurveInterpolationMode.MonotoneCubic,
            Keyframes =
            {
                Key(0f, 0f, CurveInterpolationMode.MonotoneCubic),
                Key(1f, 1f, CurveInterpolationMode.MonotoneCubic),
                Key(2f, 1.5f, CurveInterpolationMode.MonotoneCubic),
                Key(3f, 9f, CurveInterpolationMode.MonotoneCubic),
            },
        };

        var min = 0f;
        var max = 0f;
        for (var t = 0f; t < 3f; t += 0.01f)
        {
            var y = curve.Evaluate(t);
            min = Math.Min(min, y);
            max = Math.Max(max, y);
        }

        // Endpoints clamp exactly onto the key values.
        min = Math.Min(min, curve.Evaluate(0f));
        max = Math.Max(max, curve.Evaluate(3f));

        Assert.Equal(0f, min);
        Assert.Equal(9f, max);
    }

    [Fact]
    public void EvaluateMonotoneCubicMatchesKeyValuesAtKeys()
    {
        var curve = new Curve
        {
            Name = "monotone-keys",
            DefaultMode = CurveInterpolationMode.MonotoneCubic,
            Keyframes =
            {
                Key(0f, 2f, CurveInterpolationMode.MonotoneCubic),
                Key(1f, -3f, CurveInterpolationMode.MonotoneCubic),
                Key(4f, 5f, CurveInterpolationMode.MonotoneCubic),
            },
        };

        Assert.Equal(2f, curve.Evaluate(0f));
        Assert.Equal(-3f, curve.Evaluate(1f));
        Assert.Equal(5f, curve.Evaluate(4f));
    }

    [Fact]
    public void EvaluateSmoothMatchesKeyValuesAtKeys()
    {
        var curve = new Curve
        {
            Name = "smooth-keys",
            DefaultMode = CurveInterpolationMode.Smooth,
            Keyframes =
            {
                Key(0f, 1f, CurveInterpolationMode.Smooth),
                Key(1f, 4f, CurveInterpolationMode.Smooth),
                Key(2f, 2f, CurveInterpolationMode.Smooth),
            },
        };

        Assert.Equal(1f, curve.Evaluate(0f));
        Assert.Equal(4f, curve.Evaluate(1f));
        Assert.Equal(2f, curve.Evaluate(2f));
    }

    [Fact]
    public void EvaluateSmoothOvershootsBetweenKeys()
    {
        // Catmull-Rom may overshoot; sanity-check the segment leaves the key
        // values' convex hull in this S-shaped configuration.
        var curve = new Curve
        {
            Name = "smooth-overshoot",
            DefaultMode = CurveInterpolationMode.Smooth,
            Keyframes =
            {
                Key(0f, 0f, CurveInterpolationMode.Smooth),
                Key(1f, 10f, CurveInterpolationMode.Smooth),
                Key(2f, 10f, CurveInterpolationMode.Smooth),
                Key(3f, 0f, CurveInterpolationMode.Smooth),
            },
        };

        var max = 0f;
        for (var t = 0f; t <= 3f; t += 0.005f)
        {
            max = Math.Max(max, curve.Evaluate(t));
        }

        Assert.True(max > 10f, $"expected Catmull-Rom overshoot above 10, saw {max}");
    }

    [Fact]
    public void EvaluatePerKeyModeOverridesSegment()
    {
        // Segment 0 linear, segment 1 monotone: value at 0.5 must be the lerp.
        var curve = new Curve
        {
            Name = "mixed",
            DefaultMode = CurveInterpolationMode.Smooth,
            Keyframes =
            {
                Key(0f, 0f, CurveInterpolationMode.Linear),
                Key(1f, 4f, CurveInterpolationMode.MonotoneCubic),
                Key(2f, 8f, CurveInterpolationMode.MonotoneCubic),
            },
        };

        Assert.Equal(2f, curve.Evaluate(0.5f));
    }

    [Fact]
    public void NormalizeSortsKeysByTime()
    {
        var curve = new Curve
        {
            Name = "unsorted",
            Keyframes =
            {
                Key(2f, 20f, CurveInterpolationMode.Linear),
                Key(0f, 0f, CurveInterpolationMode.Linear),
                Key(1f, 10f, CurveInterpolationMode.Linear),
            },
        };

        curve.Normalize();

        Assert.Equal(new[] { 0f, 1f, 2f }, new[] { curve.Keyframes[0].Time, curve.Keyframes[1].Time, curve.Keyframes[2].Time });
        Assert.Equal(10f, curve.Evaluate(1f));
    }

    // --- serialization ------------------------------------------------------

    [Fact]
    public void SerializerRoundTripsCurve()
    {
        var curve = new Curve
        {
            Name = "RoundTrip",
            DefaultMode = CurveInterpolationMode.MonotoneCubic,
            Keyframes =
            {
                Key(0f, 1f, CurveInterpolationMode.Linear),
                Key(0.5f, 2.5f, CurveInterpolationMode.Smooth),
                Key(1f, -4f, CurveInterpolationMode.MonotoneCubic),
            },
        };

        var path = Path.Combine(Path.GetTempPath(), $"curve-test-{Guid.NewGuid():N}.curve");
        try
        {
            CurveSerializer.Save(curve, path);
            var loaded = CurveSerializer.Load(path);

            Assert.Equal("RoundTrip", loaded.Name);
            Assert.Equal(CurveInterpolationMode.MonotoneCubic, loaded.DefaultMode);
            Assert.Equal(3, loaded.Keyframes.Count);
            Assert.Equal(0f, loaded.Keyframes[0].Time);
            Assert.Equal(1f, loaded.Keyframes[0].Value);
            Assert.Equal(CurveInterpolationMode.Linear, loaded.Keyframes[0].Interpolation);
            Assert.Equal(CurveInterpolationMode.Smooth, loaded.Keyframes[1].Interpolation);
            Assert.Equal(CurveInterpolationMode.MonotoneCubic, loaded.Keyframes[2].Interpolation);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerSavesKeysTimeAscendingWithoutReorderingSource()
    {
        var curve = new Curve
        {
            Name = "Unsorted",
            Keyframes =
            {
                Key(1f, 10f, CurveInterpolationMode.Linear),
                Key(0f, 0f, CurveInterpolationMode.Linear),
            },
        };

        var path = Path.Combine(Path.GetTempPath(), $"curve-test-{Guid.NewGuid():N}.curve");
        try
        {
            CurveSerializer.Save(curve, path);
            var loaded = CurveSerializer.Load(path);

            // The on-disk list is sorted; the caller's list was not mutated.
            Assert.Equal(0f, loaded.Keyframes[0].Time);
            Assert.Equal(1f, curve.Keyframes[0].Time);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerResolvesDefaultKeyModeToCurveDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"curve-test-{Guid.NewGuid():N}.curve");
        try
        {
            File.WriteAllText(
                path,
                """
                Version: 1
                Name: Defaults
                DefaultMode: Linear
                Keyframes:
                  - Time: 0
                    Value: 0
                    Interpolation: Default
                  - Time: 1
                    Value: 5
                    Interpolation: Smooth
                """);

            var loaded = CurveSerializer.Load(path);

            Assert.Equal(CurveInterpolationMode.Linear, loaded.Keyframes[0].Interpolation);
            Assert.Equal(CurveInterpolationMode.Smooth, loaded.Keyframes[1].Interpolation);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRejectsNewerVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"curve-test-{Guid.NewGuid():N}.curve");
        try
        {
            File.WriteAllText(path, "Version: 999\nName: future\n");
            Assert.ThrowsAny<Exception>(() => CurveSerializer.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerFallsBackOnUnknownMode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"curve-test-{Guid.NewGuid():N}.curve");
        try
        {
            File.WriteAllText(
                path,
                """
                Version: 1
                Name: Weird
                DefaultMode: Smooth
                Keyframes:
                  - Time: 0
                    Value: 0
                    Interpolation: Wiggle
                """);

            var loaded = CurveSerializer.Load(path);

            Assert.Equal(CurveInterpolationMode.Smooth, loaded.Keyframes[0].Interpolation);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // --- inspector schema ----------------------------------------------------

    [RequireComponent(typeof(CurveSchemaDependencyComponent))]
    private sealed class CurveSchemaSampleComponent : GameComponent
    {
        [Curve]
        public string CurvePath = "";
    }

    private sealed class CurveSchemaDependencyComponent : GameComponent
    {
    }

    [Fact]
    public void SchemaBuilderMapsCurveAttributeToCurveWidgetAndReference()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(CurveSchemaSampleComponent));
        var field = Assert.Single(schema.Fields, candidate => candidate.Name == "CurvePath");

        Assert.Equal("curve", field.Widget);
        Assert.NotNull(field.References);
        Assert.Equal(typeof(Curve).FullName, field.References!.AssetType);
    }
}
