using System;
using System.Collections.Generic;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Xunit;

namespace Engine.Tests;

// ---------------------------------------------------------------------------
// Phase 4a song playback: the SongVoice pre-renders each channel offline and
// drives it through the software graph exactly like a clip voice (per-channel
// effect slots, linear pan, channel volume, mixer-bus routing with Master
// fallback). Tests pump AudioGraph.RenderInto synchronously, no device.
// ---------------------------------------------------------------------------

public sealed class SongPlaybackTests
{
    private const int Frames = 480; // one 10 ms quantum

    /// <summary>One 16-step pattern (2 s at 120 BPM, 4 steps/beat) with the given tracker step string.</summary>
    private static SongAsset MakeSong(Action<SongChannel>? configure = null, string steps = ".")
    {
        var channel = new SongChannel();
        configure?.Invoke(channel);

        var song = new SongAsset
        {
            TempoBpm = 120f,
            StepsPerBeat = 4,
            Channels = { channel },
        };
        song.Patterns.Add(new SongPattern { LengthSteps = 16, Steps = { steps } });
        return song;
    }

    private static List<float> RenderQuanta(AudioGraph graph, int quantumCount)
    {
        var all = new List<float>();
        var buffer = new float[Frames * 2];
        for (int q = 0; q < quantumCount; q++)
        {
            graph.RenderInto(buffer, Frames);
            all.AddRange(buffer);
        }

        return all;
    }

    private static double Peak(IReadOnlyList<float> samples)
    {
        double peak = 0;
        foreach (var s in samples)
            peak = Math.Max(peak, Math.Abs(s));
        return peak;
    }

    [Fact]
    public void SongVoice_PlaysThroughGraph_ChannelAudible()
    {
        // One 4-step (0.5 s) square note; the song is 2 s long.
        var song = MakeSong(steps: "C-4:4");
        using var graph = new AudioGraph();
        using var voice = SongVoice.Create(graph, song)!;

        Assert.Equal(1, voice.ChannelCount);

        voice.Play();
        var audio = RenderQuanta(graph, 20); // 200 ms

        Assert.True(voice.IsPlaying);
        Assert.True(Peak(audio) > 0.1, $"song rendered silent (peak {Peak(audio)})");
    }

    [Fact]
    public void SongVoice_PanAndVolumeFollowTheChannel()
    {
        var song = MakeSong(channel =>
        {
            channel.Volume = 0.5f;
            channel.Pan = 1f; // hard right
        }, steps: "C-4:4");
        using var graph = new AudioGraph();
        using var voice = SongVoice.Create(graph, song)!;

        voice.Play();
        var audio = RenderQuanta(graph, 20);

        double leftPeak = 0, rightPeak = 0;
        for (int f = 0; f < audio.Count / 2; f++)
        {
            leftPeak = Math.Max(leftPeak, Math.Abs(audio[f * 2]));
            rightPeak = Math.Max(rightPeak, Math.Abs(audio[f * 2 + 1]));
        }

        Assert.True(rightPeak > 0.05, $"right channel silent (peak {rightPeak})");
        Assert.True(leftPeak < 0.001, $"hard-right pan leaked left (peak {leftPeak})");
        // Channel volume 0.5 caps the voice gain.
        Assert.InRange(rightPeak, 0.05, 0.6);
    }

    [Fact]
    public void SongVoice_RoutesToTheChannelBus_AndFallsBackToMaster()
    {
        // Unknown bus name → Master fallback (audible).
        var fallbackSong = MakeSong(channel => channel.Bus = "NoSuchBus", steps: "C-4:4");
        using var graph = new AudioGraph();
        using var voice = SongVoice.Create(graph, fallbackSong)!;
        voice.Play();
        Assert.True(Peak(RenderQuanta(graph, 20)) > 0.1);

        // Known bus muted through the mixer-sync path (gain 0) → silent at Master.
        // Fresh graph: the fallback voice above is still mid-note and would
        // otherwise bleed into this measurement.
        using var graph2 = new AudioGraph();
        graph2.SetBusGain("Music", 0f);
        var routedSong = MakeSong(channel => channel.Bus = "Music", steps: "C-4:4");
        using var routed = SongVoice.Create(graph2, routedSong)!;
        routed.Play();
        Assert.True(Peak(RenderQuanta(graph2, 20)) < 0.0001, "channel escaped its bus gain");
    }

    [Fact]
    public void SongVoice_ChannelEffectSlotIsApplied()
    {
        // A 100 ms delay echo: appears ~100 ms into the render, unlike the plain render.
        var plainSong = MakeSong(steps: "C-4:4");
        var echoSong = MakeSong(channel =>
        {
            channel.Effects.Add(new AudioEffectSlot { Type = "Delay", TimeMs = 100f, Feedback = 0.5f, Mix = 1f });
        }, steps: "C-4:4");

        using var graph = new AudioGraph();
        using var plain = SongVoice.Create(graph, plainSong)!;
        plain.Play();
        var plainAudio = RenderQuanta(graph, 20);

        using var graph2 = new AudioGraph();
        using var echoed = SongVoice.Create(graph2, echoSong)!;
        echoed.Play();
        var echoedAudio = RenderQuanta(graph2, 20);

        Assert.Equal(plainAudio.Count, echoedAudio.Count);
        bool differs = false;
        for (int i = 0; i < plainAudio.Count; i++)
        {
            if (Math.Abs(plainAudio[i] - echoedAudio[i]) > 0.01f)
            {
                differs = true;
                break;
            }
        }

        Assert.True(differs, "channel effect slot had no audible effect");
    }

    [Fact]
    public void SongVoice_PauseResumeStop()
    {
        var song = MakeSong(steps: "C-4:16"); // note held for the whole 2 s
        using var graph = new AudioGraph();
        using var voice = SongVoice.Create(graph, song)!;

        voice.Play();
        RenderQuanta(graph, 5);
        Assert.True(voice.IsPlaying);

        voice.Pause();
        Assert.True(Peak(RenderQuanta(graph, 5)) < 0.0001, "paused song still audible");

        voice.Resume();
        Assert.True(Peak(RenderQuanta(graph, 5)) > 0.1, "resumed song silent");

        voice.Stop();
        Assert.True(Peak(RenderQuanta(graph, 5)) < 0.0001, "stopped song still audible");
        Assert.False(voice.IsPlaying);
    }

    [Fact]
    public void SongVoice_LoopWrapsTheArrangement()
    {
        // 16 steps @ 120 BPM = exactly 2 s = 200 quanta.
        var song = MakeSong(steps: "C-4:2");
        using var graph = new AudioGraph();
        using var looping = SongVoice.Create(graph, song)!;
        looping.IsLooping = true;
        looping.Play();

        RenderQuanta(graph, 200); // reach the end of pass 1
        var secondPass = RenderQuanta(graph, 20); // t = 2.0..2.2 s → wrapped, note re-triggers
        Assert.True(Peak(secondPass) > 0.1, "loop did not wrap (second pass silent)");

        // Without looping the song stops at its end.
        using var graph2 = new AudioGraph();
        using var oneShot = SongVoice.Create(graph2, MakeSong(steps: "C-4:2"))!;
        oneShot.Play();
        RenderQuanta(graph2, 201); // just past the 2 s arrangement
        Assert.True(Peak(RenderQuanta(graph2, 20)) < 0.0001, "non-looping song kept playing past its end");
    }

    [Fact]
    public void SongVoice_MasterVolumeScalesOutput()
    {
        var song = MakeSong(steps: "C-4:4");
        using var graph = new AudioGraph();
        using var voice = SongVoice.Create(graph, song)!;
        voice.Volume = 0.25f;
        voice.Play();
        var scaled = RenderQuanta(graph, 20);

        using var graph2 = new AudioGraph();
        using var unity = SongVoice.Create(graph2, song)!;
        unity.Play();
        var full = RenderQuanta(graph2, 20);

        Assert.Equal(full.Count, scaled.Count);
        // 0.25× master ≈ quarter peak (linear gain, float mix headroom).
        Assert.Equal(Peak(full) * 0.25, Peak(scaled), 2);
    }

    [Fact]
    public void SongVoice_EmptySongCreatesNothing()
    {
        using var graph = new AudioGraph();
        Assert.Null(SongVoice.Create(graph, null));
        Assert.Null(SongVoice.Create(null, new SongAsset()));

        var noPatterns = new SongAsset { Channels = { new SongChannel() } };
        Assert.Null(SongVoice.Create(graph, noPatterns));
    }

    [Fact]
    public void Bank_CreateSongVoice_UsesTheBankGraph()
    {
        using var bank = new SoftwareAudioClipBank(startOutputThread: false);
        using var voice = bank.CreateSongVoice(MakeSong(steps: "C-4:4"));

        Assert.NotNull(voice);
        Assert.Equal(1, voice!.ChannelCount);
    }

    // -----------------------------------------------------------------------
    // Offline renderer (shared with WAV export)
    // -----------------------------------------------------------------------

    [Fact]
    public void SongRenderer_MixdownAppliesVolumeAndEffects()
    {
        var song = MakeSong(channel =>
        {
            channel.Volume = 0.5f;
            channel.Effects.Add(new AudioEffectSlot { Type = "Delay", TimeMs = 100f, Feedback = 0.5f, Mix = 1f });
        }, steps: "C-4:4");

        var mix = SongRenderer.RenderSong(song);
        Assert.True(mix.Length > 0);
        Assert.Equal(0, mix.Length % 2);
        Assert.True(Peak(mix) > 0.05, "mixdown silent");

        // The same song without the effect renders differently.
        var plain = SongRenderer.RenderSong(MakeSong(channel => channel.Volume = 0.5f, steps: "C-4:4"));
        bool differs = false;
        for (int i = 0; i < Math.Min(mix.Length, plain.Length); i++)
        {
            if (Math.Abs(mix[i] - plain[i]) > 0.01f)
            {
                differs = true;
                break;
            }
        }

        Assert.True(differs, "mixdown ignored the channel effect slot");

        // A single-channel render keeps the full-song shape (stereo, pan/vol applied).
        var single = SongRenderer.RenderSong(song, new SongRenderOptions { ChannelIndex = 0 });
        Assert.Equal(mix.Length, single.Length);
    }

    [Fact]
    public void SongRenderer_LoopCountRepeatsTheArrangement()
    {
        var song = MakeSong(steps: "C-4:1");
        var looped = SongRenderer.RenderSong(song, new SongRenderOptions { LoopCount = 3 });

        var once = SongRenderer.RenderSong(song);
        int samplesPerPass = once.Length;
        Assert.Equal(samplesPerPass * 3, looped.Length);

        // Pass 3 equals pass 1 (deterministic synthesis).
        for (int i = 0; i < samplesPerPass; i++)
            Assert.Equal(once[i], looped[samplesPerPass * 2 + i], 4);
    }
}
