using System;
using System.Collections.Generic;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// One sequencer channel of a <see cref="SongAsset"/>: synth voice config
    /// (waveform/duty/ADSR/vibrato/arpeggio), mixer position (volume/pan/bus),
    /// and serialized effect slots (<see cref="AudioEffectSlot"/>, same record
    /// as mixer-bus and component slots). Channels are monophonic — classic
    /// chiptune voices; a channel count of 1..16 is enforced by
    /// <see cref="SongAsset.Normalize"/> (the spec's 8–16+ range with headroom
    /// both ways; the count is a song property, not an engine constant).
    /// </summary>
    public sealed class SongChannel
    {
        /// <summary>Display name (tool-facing; blank names fall back to "Channel" on load/normalize).</summary>
        public string Name { get; set; } = "Channel";

        /// <summary>Built-in waveform names (canonical, case-insensitive aliases accepted — see <see cref="CanonicalizeWaveform"/>).</summary>
        public string Waveform { get; set; } = "Square";

        /// <summary>Pulse duty ratio 0.01..0.99 (used by Pulse only; 0.5 equals Square).</summary>
        public float Duty { get; set; } = 0.5f;

        public AdsrSettings Adsr { get; set; } = new();

        public VibratoSettings Vibrato { get; set; } = new();

        public ArpeggioSettings Arpeggio { get; set; } = new();

        /// <summary>Channel volume 0..2 (1 = unity; the graph mixes with float headroom so >1 is a legitimate boost).</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>Stereo pan in [-1, 1] (same XNA linear pan split as graph voices).</summary>
        public float Pan { get; set; }

        /// <summary>Mixer bus name; empty or unknown names route to Master (graph fallback, like component voices).</summary>
        public string Bus { get; set; } = string.Empty;

        /// <summary>Serialized per-channel effect slots (built-in DSP types only, Phase 3b record).</summary>
        public List<AudioEffectSlot> Effects { get; set; } = new();

        /// <summary>Canonicalizes the waveform, clamps every field, and normalizes nested settings (silent — the serializer warns).</summary>
        public void Normalize()
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Channel" : Name.Trim();
            var canonical = CanonicalizeWaveform(Waveform);
            Waveform = canonical.Length > 0 ? canonical : "Square";
            Duty = Math.Clamp(Duty, 0.01f, 0.99f);
            Volume = Math.Clamp(Volume, 0f, 2f);
            Pan = Math.Clamp(Pan, -1f, 1f);
            Bus = Bus?.Trim() ?? string.Empty;
            Adsr ??= new AdsrSettings();
            Adsr.Normalize();
            Vibrato ??= new VibratoSettings();
            Vibrato.Normalize();
            Arpeggio ??= new ArpeggioSettings();
            Arpeggio.Normalize();
            Effects ??= new List<AudioEffectSlot>();
            foreach (var slot in Effects)
                slot?.Normalize();
        }

        /// <summary>Canonical waveform name, or empty when unknown (callers warn and fall back to Square).</summary>
        public static string CanonicalizeWaveform(string? waveform)
        {
            if (string.IsNullOrWhiteSpace(waveform))
                return string.Empty;

            switch (waveform.Trim().ToLowerInvariant())
            {
                case "square":
                case "pulse50":
                case "pulse-50":
                    return "Square";
                case "pulse":
                case "duty":
                    return "Pulse";
                case "triangle":
                case "tri":
                    return "Triangle";
                case "saw":
                case "sawtooth":
                    return "Saw";
                case "noise":
                case "lfsr":
                case "white":
                    return "Noise";
                default:
                    return string.Empty;
            }
        }

        /// <summary>Parsed canonical waveform enum (after <see cref="Normalize"/> this cannot fail).</summary>
        public SynthWaveform GetWaveform()
        {
            var canonical = CanonicalizeWaveform(Waveform);
            return canonical switch
            {
                "Pulse" => SynthWaveform.Pulse,
                "Triangle" => SynthWaveform.Triangle,
                "Saw" => SynthWaveform.Saw,
                "Noise" => SynthWaveform.Noise,
                _ => SynthWaveform.Square,
            };
        }
    }

    /// <summary>
    /// One pattern: a fixed-length block of steps. Each entry of
    /// <see cref="Steps"/> is ONE channel's step sequence as a single
    /// tracker-style string — space-separated tokens, index = channel index.
    /// Token grammar (<see cref="SongNoteParser"/>): "C-4"/"C#4"/"Db3" start a
    /// note (":N" suffix sets the gate length in steps, e.g. "E-4:2"), "."
    /// is a rest (a held note keeps sounding per its gate), "=" is a note-off.
    /// Steps beyond <see cref="LengthSteps"/> and missing channel strings are rests.
    /// </summary>
    public sealed class SongPattern
    {
        public string Name { get; set; } = "Pattern";

        /// <summary>Pattern length in steps (1..256).</summary>
        public int LengthSteps { get; set; } = 16;

        /// <summary>Per-channel step strings (index = channel index; empty/missing = all rests).</summary>
        public List<string> Steps { get; set; } = new();

        public void Normalize()
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Pattern" : Name.Trim();
            LengthSteps = Math.Clamp(LengthSteps, 1, 256);
            Steps ??= new List<string>();
        }
    }

    /// <summary>
    /// A chiptune song asset (Phase 4a): 1..16 synth channels, pattern-based
    /// sequencing (patterns play in <see cref="Patterns"/> order and the whole
    /// arrangement loops in playback), tempo in BPM and a timebase of
    /// <see cref="StepsPerBeat"/> steps per beat (4 = 16th notes).
    /// <para>Loaded/saved by <c>SongSerializer</c> as a <c>.song</c> YAML asset
    /// (same pattern as the .mixer asset). Playback is software-graph-only:
    /// <see cref="SongVoice"/> pre-renders each channel offline and plays it
    /// through the mixing graph; hardware-path projects have no song voice.</para>
    /// </summary>
    public sealed class SongAsset
    {
        public const int MinChannels = 1;
        public const int MaxChannels = 16;

        public float TempoBpm { get; set; } = 120f;

        /// <summary>Timebase: steps per beat (1..16; 4 = 16th-note grid).</summary>
        public int StepsPerBeat { get; set; } = 4;

        public List<SongChannel> Channels { get; set; } = new();

        /// <summary>Arrangement: patterns play in list order; playback loops the whole list.</summary>
        public List<SongPattern> Patterns { get; set; } = new();

        /// <summary>One step's duration in seconds at the current tempo/timebase.</summary>
        public double StepDurationSec => 60d / Math.Max(1f, TempoBpm) / Math.Max(1, StepsPerBeat);

        /// <summary>Total arrangement length in steps (sum of pattern lengths).</summary>
        public int TotalSteps
        {
            get
            {
                int total = 0;
                foreach (var pattern in Patterns)
                    total += Math.Max(1, Math.Min(256, pattern?.LengthSteps ?? 1));
                return total;
            }
        }

        public double TotalDurationSec => TotalSteps * StepDurationSec;

        public void Normalize()
        {
            TempoBpm = Math.Clamp(TempoBpm, 20f, 400f);
            StepsPerBeat = Math.Clamp(StepsPerBeat, 1, 16);
            Channels ??= new List<SongChannel>();
            Patterns ??= new List<SongPattern>();

            if (Channels.Count > MaxChannels)
                Channels.RemoveRange(MaxChannels, Channels.Count - MaxChannels);
            while (Channels.Count < MinChannels)
                Channels.Add(new SongChannel());

            foreach (var channel in Channels)
            {
                if (channel is null)
                    continue;

                channel.Normalize();
            }

            foreach (var pattern in Patterns)
                pattern?.Normalize();
        }
    }
}
