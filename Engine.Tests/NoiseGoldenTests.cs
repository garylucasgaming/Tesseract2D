using Engine.Core.Noise;
using System;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Golden-value determinism tests for the engine noise API (NOISE_PLAN Phase 6).
/// The golden vectors below were captured once with a throwaway harness (outside
/// the repo) and are asserted as constants: identical seed + parameters must
/// produce identical samples across runs, call paths and pooled reuse.
/// </summary>
public class NoiseGoldenTests
{
    private static readonly IReadOnlyList<NoiseType> AllTypes = new[]
    {
        NoiseType.Perlin,
        NoiseType.Simplex,
        NoiseType.OpenSimplex2,
        NoiseType.OpenSimplex2S,
        NoiseType.Worley,
        NoiseType.ValueCubic,
        NoiseType.Value,
    };

    // Captured: Noise.Get(type, 17f, -9f, seed 1337, frequency 0.05f).
    private static readonly IReadOnlyDictionary<NoiseType, (float TwoD, float ThreeD)> GoldenTupleOne =
        new Dictionary<NoiseType, (float, float)>
        {
            [NoiseType.Perlin] = (-0.38059178f, -0.070249006f),
            [NoiseType.Simplex] = (0.11073071f, 0.16924973f),
            [NoiseType.OpenSimplex2] = (0.11073071f, 0.16924973f), // alias of Simplex
            [NoiseType.OpenSimplex2S] = (0.14864103f, 0.095924094f),
            [NoiseType.Worley] = (-0.40874326f, -0.7626691f),
            [NoiseType.ValueCubic] = (-0.18869792f, -0.044435922f),
            [NoiseType.Value] = (-0.2338064f, -0.15721333f),
        };

    // Captured: Noise.Get(type, 3.5f, 11.25f[, 0.5f], seed -42, frequency 0.25f).
    private static readonly IReadOnlyDictionary<NoiseType, (float TwoD, float ThreeD)> GoldenTupleTwo =
        new Dictionary<NoiseType, (float, float)>
        {
            [NoiseType.Perlin] = (-0.38277072f, -0.34002495f),
            [NoiseType.Simplex] = (-0.06077753f, -0.14753582f),
        };

    // --- golden vectors -----------------------------------------------------

    [Fact]
    public void GoldenPerTypeSamples2D_MatchCapturedVectors()
    {
        foreach (var type in AllTypes)
            Assert.Equal(GoldenTupleOne[type].TwoD, Noise.Get(type, 17f, -9f, 1337, 0.05f));
    }

    [Fact]
    public void GoldenPerTypeSamples3D_MatchCapturedVectors()
    {
        foreach (var type in AllTypes)
            Assert.Equal(GoldenTupleOne[type].ThreeD, Noise.Get(type, 17f, -9f, 2.5f, 1337, 0.05f));
    }

    [Fact]
    public void GoldenSecondTuplePerlinAndSimplex_MatchCapturedVectors()
    {
        Assert.Equal(GoldenTupleTwo[NoiseType.Perlin].TwoD, Noise.Get(NoiseType.Perlin, 3.5f, 11.25f, -42, 0.25f));
        Assert.Equal(GoldenTupleTwo[NoiseType.Perlin].ThreeD, Noise.Get(NoiseType.Perlin, 3.5f, 11.25f, 0.5f, -42, 0.25f));
        Assert.Equal(GoldenTupleTwo[NoiseType.Simplex].TwoD, Noise.Get(NoiseType.Simplex, 3.5f, 11.25f, -42, 0.25f));
        Assert.Equal(GoldenTupleTwo[NoiseType.Simplex].ThreeD, Noise.Get(NoiseType.Simplex, 3.5f, 11.25f, 0.5f, -42, 0.25f));
    }

    [Fact]
    public void GoldenChainValues_MatchCapturedVectors()
    {
        Assert.Equal(0.14912094f, Noise.Create(NoiseType.Perlin, 7, 0.03f)
            .WithFbm(4, 2f, 0.5f, 0.1f)
            .Sample(21.5f, -4f));

        Assert.Equal(-0.3243057f, Noise.Create(NoiseType.Simplex, 7, 0.03f)
            .WithRidged(3)
            .Sample(21.5f, -4f));

        Assert.Equal(0.52994823f, Noise.Create(NoiseType.Value, 7, 0.03f)
            .WithPingPong(3, 2f, 0.5f, 0f, 2f)
            .Sample01(21.5f, -4f));

        Assert.Equal(0.41056067f, Noise.Create(NoiseType.Perlin, 11, 0.02f)
            .WithDomainWarp(NoiseDomainWarpType.OpenSimplex2, 1.5f, 3)
            .Sample(9f, 5f));

        Assert.Equal(0.5211179f, Noise.Create(NoiseType.Simplex, 3, 0.06f)
            .WithRemap(-0.8f, 0.8f, -1f, 1f)
            .WithInvert()
            .WithFalloff(FalloffShape.Smooth, 8f, 8f, 16f, 16f, 0.25f)
            .Sample01(10f, 6f));
    }

    [Fact]
    public void GoldenOpenSimplex2Alias_MatchesSimplexExactly()
    {
        Assert.Equal(
            Noise.Get(NoiseType.Simplex, 17f, -9f, 1337, 0.05f),
            Noise.Get(NoiseType.OpenSimplex2, 17f, -9f, 1337, 0.05f));
    }

    // --- call-path equivalence ----------------------------------------------

    [Fact]
    public void StaticGet_MatchesInstanceSampler_BitIdentically()
    {
        foreach (var type in AllTypes)
        {
            var viaStatic = Noise.Get(type, 4.25f, 8.75f, 99, 0.1f);
            var viaInstance = Noise.Create(type, 99, 0.1f).Sample(4.25f, 8.75f);
            Assert.Equal(viaStatic, viaInstance);
        }
    }

    [Fact]
    public void Sample01_IsExactFlavorTransformOfSample_WithinRange()
    {
        foreach (var type in AllTypes)
        {
            var sampler = Noise.Create(type, 42, 0.07f);
            for (var i = 0; i < 32; i++)
            {
                var x = i * 3.75f - 40f;
                var y = -i * 2.25f + 17f;
                var raw = sampler.Sample(x, y);
                var raw3D = sampler.Sample(x, y, i * 0.5f);

                Assert.InRange(raw, -1f, 1f);
                Assert.InRange(raw3D, -1f, 1f);
                Assert.Equal((raw + 1f) * 0.5f, sampler.Sample01(x, y));
                Assert.Equal((raw3D + 1f) * 0.5f, sampler.Sample01(x, y, i * 0.5f));
                Assert.InRange(sampler.Sample01(x, y), 0f, 1f);
                Assert.InRange(sampler.Sample01(x, y, i * 0.5f), 0f, 1f);
            }
        }
    }

    // --- repeatability ------------------------------------------------------

    [Fact]
    public void RepeatedSamples_AreIdenticalAcrossFreshSamplersAndPoolReuse()
    {
        // Two independent samplers with the same parameters must agree exactly.
        var first = Noise.Create(NoiseType.Simplex, 1234, 0.04f);
        var second = Noise.Create(NoiseType.Simplex, 1234, 0.04f);

        // Interleave other pool users between the two passes so the pooled
        // static path is exercised with foreign configurations in between.
        for (var i = 0; i < 16; i++)
        {
            var x = i * 5.5f;
            var y = -i * 3.25f;

            var expected = first.Sample(x, y);
            Noise.Get(NoiseType.Perlin, x, y, 7, 0.01f); // churn the pool
            Noise.Get(NoiseType.Value, x, y, 8, 0.02f);
            var actual = second.Sample(x, y);

            Assert.Equal(expected, actual);
            Assert.Equal(expected, Noise.Create(NoiseType.Simplex, 1234, 0.04f).Sample(x, y));
        }
    }

    [Fact]
    public void StaticGet_IsRepeatable_UnderInterleavedCalls()
    {
        var firstPass = new float[AllTypes.Count];
        for (var i = 0; i < AllTypes.Count; i++)
            firstPass[i] = Noise.Get(AllTypes[i], 12f, -30f, 555, 0.08f);

        // Interleave other seeds/types between repetitions.
        for (var repeat = 0; repeat < 3; repeat++)
        {
            for (var i = 0; i < AllTypes.Count; i++)
            {
                Noise.Get(NoiseType.Perlin, 1f, 2f, repeat, 0.5f);
                Assert.Equal(firstPass[i], Noise.Get(AllTypes[i], 12f, -30f, 555, 0.08f));
            }
        }
    }

    [Fact]
    public void IntegerTileCoordinates_DoNotCollapsePerlinToZero()
    {
        var sampler = Noise.Create(NoiseType.Perlin, 5, 0.1f);
        var nonZero = 0;
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                var value = sampler.Sample(x, y);
                Assert.True(float.IsFinite(value));
                if (value != 0f)
                    nonZero++;
            }
        }

        Assert.Equal(64, nonZero); // seed-derived offsets: no lattice point yields exactly 0
    }
}
