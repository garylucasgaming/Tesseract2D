using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

// ---------------------------------------------------------------------------
// Phase 4a .song YAML asset: round-trip, lenient defaults (old-schema-free —
// missing keys fall back to DTO defaults), clamps, and graceful unknown-type
// handling. Mirrors the AudioMixerSerializationTests conventions.
// ---------------------------------------------------------------------------

public sealed class SongSerializationTests
{
    private static SongAsset MakeSong()
    {
        var pulse = new SongChannel
        {
            Name = "Lead",
            Waveform = "Pulse",
            Duty = 0.25f,
            Volume = 0.8f,
            Pan = -0.5f,
            Bus = "Music",
            Adsr = new AdsrSettings { AttackSec = 0.02f, DecaySec = 0.1f, SustainLevel = 0.6f, ReleaseSec = 0.2f },
            Vibrato = new VibratoSettings { RateHz = 5f, DepthSemitones = 0.4f },
            Arpeggio = new ArpeggioSettings { Intervals = "0,4,7", RateHz = 16f },
            Effects =
            {
                new AudioEffectSlot { Type = "Delay", TimeMs = 200f, Feedback = 0.4f, Mix = 0.5f },
            },
        };
        var noise = new SongChannel
        {
            Name = "Drums",
            Waveform = "Noise",
            Volume = 1.5f,
            Pan = 0.25f,
        };

        return new SongAsset
        {
            TempoBpm = 140f,
            StepsPerBeat = 4,
            Channels = { pulse, noise },
            Patterns =
            {
                new SongPattern { Name = "Intro", LengthSteps = 8, Steps = { "C-4:2 . E-4 . G-4 . . =", "C-2 . . . C-2 . . ." } },
                new SongPattern { Name = "Main", LengthSteps = 16, Steps = { "A-4:4 . . . . . . . . . . . . . . .", "" } },
            },
        };
    }

    [Fact]
    public void Song_RoundTripsThroughYaml()
    {
        var song = MakeSong();
        var yaml = SongSerializer.SaveToString(song);
        var loaded = SongSerializer.LoadFromString(yaml);

        Assert.Equal(song.TempoBpm, loaded.TempoBpm, 4);
        Assert.Equal(song.StepsPerBeat, loaded.StepsPerBeat);
        Assert.Equal(song.Channels.Count, loaded.Channels.Count);
        Assert.Equal(song.Patterns.Count, loaded.Patterns.Count);

        var lead = loaded.Channels[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("Pulse", lead.Waveform);
        Assert.Equal(0.25f, lead.Duty, 4);
        Assert.Equal(0.8f, lead.Volume, 4);
        Assert.Equal(-0.5f, lead.Pan, 4);
        Assert.Equal("Music", lead.Bus);
        Assert.Equal(0.02f, lead.Adsr.AttackSec, 4);
        Assert.Equal(0.6f, lead.Adsr.SustainLevel, 4);
        Assert.Equal(5f, lead.Vibrato.RateHz, 4);
        Assert.Equal(0.4f, lead.Vibrato.DepthSemitones, 4);
        Assert.Equal("0,4,7", lead.Arpeggio.Intervals);
        Assert.Equal(16f, lead.Arpeggio.RateHz, 4);
        Assert.Single(lead.Effects);
        Assert.Equal("Delay", lead.Effects[0].Type);
        Assert.Equal(200f, lead.Effects[0].TimeMs, 4);

        var drums = loaded.Channels[1];
        Assert.Equal("Noise", drums.Waveform);
        Assert.Equal(1.5f, drums.Volume, 4);

        Assert.Equal("Intro", loaded.Patterns[0].Name);
        Assert.Equal(8, loaded.Patterns[0].LengthSteps);
        Assert.Equal("C-4:2 . E-4 . G-4 . . =", loaded.Patterns[0].Steps[0]);
        Assert.Equal("C-2 . . . C-2 . . .", loaded.Patterns[0].Steps[1]);
        Assert.Equal(16, loaded.Patterns[1].LengthSteps);
    }

    [Fact]
    public void Song_RoundTripsThroughFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"t2d-song-{Guid.NewGuid():N}.song");
        try
        {
            SongSerializer.Save(MakeSong(), path);
            var loaded = SongSerializer.Load(path);

            Assert.NotNull(loaded);
            Assert.Equal(140f, loaded!.TempoBpm, 4);
            Assert.Equal(2, loaded.Channels.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Song_EmptyYamlLoadsAsValidDefaultSong()
    {
        // No Version key → the pinned DTO default; no lists → empty defaults.
        var song = SongSerializer.LoadFromString("{}");

        // Normalize pads to the minimum channel count.
        Assert.Equal(SongAsset.MinChannels, song.Channels.Count);
        Assert.Equal("Square", song.Channels[0].Waveform);
        Assert.Empty(song.Patterns);
        Assert.Equal(120f, song.TempoBpm, 4);
        Assert.Equal(4, song.StepsPerBeat);
    }

    [Fact]
    public void Song_ClampsOutOfRangeValues()
    {
        var song = new SongAsset
        {
            TempoBpm = 1000f,
            StepsPerBeat = 100,
            Channels = { new SongChannel { Waveform = "pulse", Duty = 5f, Volume = -3f, Pan = 7f, Bus = "  Bass  " } },
            Patterns = { new SongPattern { LengthSteps = 9999, Steps = { "C-99 H-4 junk" } } },
        };
        // Push over the channel cap.
        for (int i = 0; i < 20; i++)
            song.Channels.Add(new SongChannel());

        song.Normalize();

        Assert.Equal(400f, song.TempoBpm, 4);
        Assert.Equal(16, song.StepsPerBeat);
        Assert.Equal(SongAsset.MaxChannels, song.Channels.Count);
        Assert.Equal("Pulse", song.Channels[0].Waveform);
        Assert.Equal(0.99f, song.Channels[0].Duty, 4);
        Assert.Equal(0f, song.Channels[0].Volume, 4);
        Assert.Equal(1f, song.Channels[0].Pan, 4);
        Assert.Equal("Bass", song.Channels[0].Bus);
        Assert.Equal(256, song.Patterns[0].LengthSteps);
    }

    [Fact]
    public void Song_UnknownTypesFallBackGracefully()
    {
        var yaml = """
            Version: 1
            TempoBpm: 120
            Channels:
              - Name: Lead
                Waveform: Wobble
                Effects:
                  - Type: Wobble
                  - Type: Delay
                    TimeMs: 120
            Patterns: []
            """;

        var song = SongSerializer.LoadFromString(yaml);

        Assert.Equal("Square", song.Channels[0].Waveform); // unknown waveform → Square
        Assert.Single(song.Channels[0].Effects); // unknown slot type skipped, known kept
        Assert.Equal("Delay", song.Channels[0].Effects[0].Type);
    }

    [Fact]
    public void Song_VersionAboveCurrentThrows()
    {
        var yaml = """
            Version: 999
            Channels: []
            Patterns: []
            """;

        Assert.Throws<SerializationVersionException>(() => SongSerializer.LoadFromString(yaml));
    }

    [Fact]
    public void Song_MissingFileLoadsNull()
    {
        Assert.Null(SongSerializer.Load(Path.Combine(Path.GetTempPath(), $"t2d-missing-{Guid.NewGuid():N}.song")));
        Assert.Null(SongSerializer.Load(""));
    }

    [Fact]
    public void Song_DurationMath()
    {
        var song = MakeSong(); // 8 + 16 steps @ 140 BPM, 4 steps/beat
        Assert.Equal(24, song.TotalSteps);
        double step = 60.0 / 140.0 / 4.0;
        Assert.Equal(step, song.StepDurationSec, 9);
        Assert.Equal(24 * step, song.TotalDurationSec, 9);
    }
}
