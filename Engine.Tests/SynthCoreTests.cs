using System;
using Engine.Core.Runtime.Audio;
using Xunit;

namespace Engine.Tests;

// ---------------------------------------------------------------------------
// Phase 4a synth core: waveform shapes, ADSR phases, vibrato, arpeggio, and
// the tracker-style note parser. Deterministic: the noise LFSR is seeded per
// channel, so every render is reproducible.
// ---------------------------------------------------------------------------

public sealed class SynthCoreTests
{
    private const int SampleRate = 48000;

    private static AdsrSettings Instant(float sustain = 1f) => new()
    {
        AttackSec = 0f,
        DecaySec = 0f,
        SustainLevel = sustain,
        ReleaseSec = 0.01f,
    };

    private static float[] RenderNote(
        SynthWaveform waveform,
        float duty,
        AdsrSettings adsr,
        int samples,
        int midi = 69,
        int gate = int.MaxValue / 2,
        VibratoSettings? vibrato = null,
        ArpeggioSettings? arpeggio = null,
        uint seed = 1u)
    {
        var engine = new SynthNoteEngine(waveform, duty, adsr, vibrato ?? new VibratoSettings(), arpeggio ?? new ArpeggioSettings(), SampleRate, seed);
        engine.Start(midi, gate);
        var buffer = new float[samples];
        engine.Render(buffer);
        return buffer;
    }

    // -----------------------------------------------------------------------
    // Waveform shapes
    // -----------------------------------------------------------------------

    [Fact]
    public void Square_ProducesOnlyUnityLevels()
    {
        var buffer = RenderNote(SynthWaveform.Square, 0.5f, Instant(), 4800);

        Assert.All(buffer, sample => Assert.True(sample is 1f or -1f, $"unexpected square sample {sample}"));
        Assert.Contains(buffer, s => s > 0);
        Assert.Contains(buffer, s => s < 0);
    }

    [Fact]
    public void Pulse_DutyRatioMatchesPositiveFraction()
    {
        // A1 (55 Hz) over one second ≈ 55 full cycles — the duty fraction is
        // accurate to well within a cycle.
        var buffer = RenderNote(SynthWaveform.Pulse, 0.25f, Instant(), SampleRate, midi: 33);

        int positives = 0;
        foreach (var sample in buffer)
            if (sample > 0)
                positives++;

        float fraction = positives / (float)buffer.Length;
        Assert.InRange(fraction, 0.25f - 0.02f, 0.25f + 0.02f);
    }

    [Fact]
    public void Square_IsPulseAtHalfDuty()
    {
        var square = RenderNote(SynthWaveform.Square, 0.5f, Instant(), 4800, seed: 7);
        var pulse = RenderNote(SynthWaveform.Pulse, 0.5f, Instant(), 4800, seed: 7);

        Assert.Equal(square, pulse);
    }

    [Fact]
    public void Triangle_IsBoundedAndGradual()
    {
        var buffer = RenderNote(SynthWaveform.Triangle, 0.5f, Instant(), 4800);

        Assert.All(buffer, sample => Assert.InRange(sample, -1f, 1f));
        for (int i = 1; i < buffer.Length; i++)
            Assert.True(Math.Abs(buffer[i] - buffer[i - 1]) < 0.05f, $"triangle jumped by {buffer[i] - buffer[i - 1]} at {i}");
    }

    [Fact]
    public void Saw_RisesWithinEachCycle()
    {
        // A2 (110 Hz) over one second: saw steps up 2×110/48000 per sample and
        // wraps once per cycle.
        var buffer = RenderNote(SynthWaveform.Saw, 0.5f, Instant(), SampleRate, midi: 45);

        int wraps = 0;
        for (int i = 1; i < buffer.Length; i++)
        {
            float delta = buffer[i] - buffer[i - 1];
            if (delta < 0)
            {
                wraps++;
                Assert.InRange(buffer[i], -1.1f, -0.9f); // wraps restart near the bottom
            }
            else
            {
                Assert.InRange(delta, 0f, 0.01f);
            }
        }

        Assert.InRange(wraps, 108, 112);
    }

    [Fact]
    public void Noise_IsDeterministicBoundedAndNotConstant()
    {
        var first = RenderNote(SynthWaveform.Noise, 0.5f, Instant(), 4800, seed: 11);
        var second = RenderNote(SynthWaveform.Noise, 0.5f, Instant(), 4800, seed: 11);
        var otherChannel = RenderNote(SynthWaveform.Noise, 0.5f, Instant(), 4800, seed: 42);

        Assert.Equal(first, second); // same seed → identical render
        Assert.NotEqual(first, otherChannel); // different seed → different noise
        Assert.All(first, sample => Assert.InRange(sample, -1f, 1f));
        Assert.NotEqual(first[0], first[1]); // actually varying
    }

    // -----------------------------------------------------------------------
    // ADSR
    // -----------------------------------------------------------------------

    [Fact]
    public void Adsr_AttackDecaySustainReleasePhases()
    {
        var adsr = new AdsrSettings
        {
            AttackSec = 0.01f,  // 480 samples
            DecaySec = 0.05f,   // 2400 samples
            SustainLevel = 0.5f,
            ReleaseSec = 0.1f,  // 4800 samples
        };
        var engine = new SynthNoteEngine(SynthWaveform.Square, 0.5f, adsr, new VibratoSettings(), new ArpeggioSettings(), SampleRate, 1u);
        engine.Start(69, int.MaxValue / 2);

        // Attack: level rises.
        var attack = new float[240];
        engine.Render(attack);
        Assert.Equal(SynthEnvelopeStage.Attack, engine.Stage);
        Assert.True(engine.Level > 0f && engine.Level < 1f);

        // Finish attack → Decay.
        engine.Render(new float[480 - 240]);
        Assert.Equal(SynthEnvelopeStage.Decay, engine.Stage);

        // Finish decay → Sustain at the sustain level.
        engine.Render(new float[2400]);
        Assert.Equal(SynthEnvelopeStage.Sustain, engine.Stage);
        Assert.Equal(0.5f, engine.Level, 2);

        // Note-off → Release, then Done and silence.
        engine.NoteOff();
        Assert.Equal(SynthEnvelopeStage.Release, engine.Stage);
        engine.Render(new float[4800]);
        Assert.Equal(SynthEnvelopeStage.Done, engine.Stage);
        Assert.Equal(0f, engine.Level);

        var silent = new float[480];
        engine.Render(silent);
        Assert.All(silent, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void Adsr_GateEndStartsRelease()
    {
        var adsr = new AdsrSettings
        {
            AttackSec = 0f,
            DecaySec = 0f,
            SustainLevel = 1f,
            ReleaseSec = 0.1f,
        };
        var engine = new SynthNoteEngine(SynthWaveform.Square, 0.5f, adsr, new VibratoSettings(), new ArpeggioSettings(), SampleRate, 1u);
        engine.Start(69, gateSamples: 480);

        var buffer = new float[480];
        engine.Render(buffer);
        Assert.Equal(SynthEnvelopeStage.Release, engine.Stage);

        // Release finishes and the voice goes silent.
        engine.Render(new float[4800]);
        Assert.Equal(SynthEnvelopeStage.Done, engine.Stage);
    }

    [Fact]
    public void Adsr_ZeroTimesJumpStraightToSustain()
    {
        var engine = new SynthNoteEngine(SynthWaveform.Square, 0.5f, Instant(0.75f), new VibratoSettings(), new ArpeggioSettings(), SampleRate, 1u);
        engine.Start(69, 1000);

        Assert.Equal(SynthEnvelopeStage.Sustain, engine.Stage);
        Assert.Equal(0.75f, engine.Level, 2);
    }

    [Fact]
    public void Retrigger_RestartsFromAttack()
    {
        var adsr = new AdsrSettings { AttackSec = 0.01f, DecaySec = 0.05f, SustainLevel = 0.5f, ReleaseSec = 0.1f };
        var engine = new SynthNoteEngine(SynthWaveform.Square, 0.5f, adsr, new VibratoSettings(), new ArpeggioSettings(), SampleRate, 1u);
        engine.Start(69, int.MaxValue / 2);
        engine.Render(new float[4800]); // well into sustain

        engine.Start(72, int.MaxValue / 2);
        Assert.Equal(SynthEnvelopeStage.Attack, engine.Stage);
        Assert.True(engine.Level < 0.1f);
    }

    // -----------------------------------------------------------------------
    // Vibrato / arpeggio
    // -----------------------------------------------------------------------

    [Fact]
    public void Vibrato_ModulatesPitchOverTime()
    {
        var plain = RenderNote(SynthWaveform.Square, 0.5f, Instant(), SampleRate);
        var modulated = RenderNote(SynthWaveform.Square, 0.5f, Instant(), SampleRate, vibrato: new VibratoSettings { RateHz = 5f, DepthSemitones = 1f });

        // The first sample is identical (vibrato starts at phase 0), then the
        // pitch offset shifts the waveform.
        Assert.Equal(plain[0], modulated[0]);
        float maxDiff = 0f;
        for (int i = 0; i < plain.Length; i++)
            maxDiff = Math.Max(maxDiff, Math.Abs(plain[i] - modulated[i]));
        Assert.True(maxDiff > 0.5f, $"vibrato produced no pitch movement (max diff {maxDiff})");
    }

    [Fact]
    public void Arpeggio_CyclesPitchAtRate()
    {
        // Offsets [0, 12] at 2 Hz (0.5 s per interval): the second half-second
        // is one octave up, so the square's sign-change interval halves.
        var buffer = RenderNote(
            SynthWaveform.Square,
            0.5f,
            Instant(),
            SampleRate,
            arpeggio: new ArpeggioSettings { Intervals = "0,12", RateHz = 2f });

        static double AverageTransitionInterval(float[] samples, int start, int end)
        {
            int transitions = 0;
            int last = start;
            for (int i = start + 1; i < end; i++)
            {
                if ((samples[i] > 0) != (samples[i - 1] > 0))
                {
                    transitions++;
                    last = i;
                }
            }

            return transitions == 0 ? 0 : (last - start) / (double)transitions;
        }

        double firstHalf = AverageTransitionInterval(buffer, 0, SampleRate / 2);
        double secondHalf = AverageTransitionInterval(buffer, SampleRate / 2, SampleRate);

        Assert.InRange(firstHalf, 48000.0 / (2 * 440) * 0.8, 48000.0 / (2 * 440) * 1.2); // ≈ 54.5 samples
        Assert.InRange(secondHalf / firstHalf, 0.35, 0.65); // ≈ 0.5 (octave up)
    }

    [Fact]
    public void Arpeggio_SingleOrEmptyIntervalsAreOff()
    {
        var arp = new ArpeggioSettings { Intervals = "0,4,7", RateHz = 16f };
        Assert.Equal(new[] { 0, 4, 7 }, arp.GetIntervalList());
        Assert.Empty(new ArpeggioSettings { Intervals = "5" }.GetIntervalList());
        Assert.Empty(new ArpeggioSettings { Intervals = "" }.GetIntervalList());
        Assert.Empty(new ArpeggioSettings { Intervals = "x,y,z" }.GetIntervalList());
    }

    // -----------------------------------------------------------------------
    // Note parser
    // -----------------------------------------------------------------------

    [Fact]
    public void Parser_TrackerTokens()
    {
        Assert.True(SongNoteParser.TryParseToken("C-4", out int c4, out int gate, out bool off));
        Assert.Equal(60, c4);
        Assert.Equal(1, gate);
        Assert.False(off);

        Assert.True(SongNoteParser.TryParseToken("A4", out int a4, out _, out _));
        Assert.Equal(69, a4);

        Assert.True(SongNoteParser.TryParseToken("Db4", out int db4, out _, out _));
        Assert.Equal(61, db4);

        Assert.True(SongNoteParser.TryParseToken("C#4", out int cs4, out _, out _));
        Assert.Equal(61, cs4);

        Assert.True(SongNoteParser.TryParseToken("E-4:2", out int e4, out int gate2, out _));
        Assert.Equal(64, e4);
        Assert.Equal(2, gate2);

        Assert.True(SongNoteParser.TryParseToken("=", out _, out _, out bool noteOff) && noteOff);

        Assert.False(SongNoteParser.TryParseToken(".", out _, out _, out _));
        Assert.False(SongNoteParser.TryParseToken("H-4", out _, out _, out _));
        Assert.False(SongNoteParser.TryParseToken("C", out _, out _, out _));
        Assert.False(SongNoteParser.TryParseToken("C-12", out _, out _, out _));
    }

    [Fact]
    public void Waveform_CanonicalizesAliases()
    {
        Assert.Equal("Square", SongChannel.CanonicalizeWaveform("pulse50"));
        Assert.Equal("Pulse", SongChannel.CanonicalizeWaveform("DUTY"));
        Assert.Equal("Triangle", SongChannel.CanonicalizeWaveform("Tri"));
        Assert.Equal("Saw", SongChannel.CanonicalizeWaveform("sawtooth"));
        Assert.Equal("Noise", SongChannel.CanonicalizeWaveform("LFSR"));
        Assert.Equal(string.Empty, SongChannel.CanonicalizeWaveform("wobble"));
        Assert.Equal(string.Empty, SongChannel.CanonicalizeWaveform(null));
    }
}
