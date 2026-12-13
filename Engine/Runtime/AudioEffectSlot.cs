using System;
using System.Collections.Generic;
using System.Globalization;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// One serialized effect-slot entry on a mixer bus (<see cref="AudioBus.Effects"/>)
    /// or on a component (<c>AudioComponent.EffectSlots</c>). Phase 3b design:
    /// effects are built-in DSP types created BY the engine from a serialized
    /// type name + parameters — users never implement an effect interface and
    /// never write effect code. The slot is a flat record: every built-in type
    /// reads only the parameters it knows (<see cref="ExportFlat"/> serializes
    /// just that type-relevant subset, so saved YAML stays compact and an old
    /// file's missing keys fall back to the defaults below).
    /// <para><see cref="Normalize"/> clamps every field into the schema range
    /// (same style as <c>AudioMixer.MinGain/MaxGain</c>) and canonicalizes the
    /// type name; unknown type names are detected by <see cref="IsKnownType"/>
    /// and dropped by the load paths with a warning.</para>
    /// </summary>
    public sealed class AudioEffectSlot
    {
        /// <summary>Built-in effect type names (canonical, case-insensitive aliases accepted).</summary>
        public static readonly string[] KnownTypes =
        {
            "Reverb", "Delay", "LowPass", "HighPass", "BandPass", "Chorus", "Distortion", "Compressor",
        };

        /// <summary>Built-in type name; aliases like "echo"/"limiter" canonicalize here (see <see cref="Normalize"/>).</summary>
        public string Type { get; set; } = "Delay";

        /// <summary>Wet/dry blend 0..1 (1 = fully processed). Used by Reverb, Delay, Chorus, Distortion; Compressor uses it as a parallel blend.</summary>
        public float Mix { get; set; } = 1f;

        /// <summary>Delay line time in ms (1..2000).</summary>
        public float TimeMs { get; set; } = 250f;

        /// <summary>Delay feedback 0..0.95.</summary>
        public float Feedback { get; set; } = 0.35f;

        /// <summary>Chorus LFO rate in Hz (0.05..10).</summary>
        public float RateHz { get; set; } = 1f;

        /// <summary>Chorus modulation depth in ms (0..10).</summary>
        public float DepthMs { get; set; } = 3f;

        /// <summary>Biquad corner frequency in Hz (20..20000; further clamped below Nyquist at construction).</summary>
        public float CutoffHz { get; set; } = 8000f;

        /// <summary>Biquad resonance Q (0.1..20).</summary>
        public float Q { get; set; } = 0.707f;

        /// <summary>Distortion input drive (1..20; tanh waveshaper normalized to unity peak).</summary>
        public float Drive { get; set; } = 2f;

        /// <summary>Freeverb room size 0..1 (comb feedback 0.7..0.98).</summary>
        public float RoomSize { get; set; } = 0.5f;

        /// <summary>Freeverb damping 0..1 (0 = bright, 1 = muffled).</summary>
        public float Damp { get; set; } = 0.5f;

        /// <summary>Compressor threshold in dBFS (-60..0).</summary>
        public float ThresholdDb { get; set; } = -20f;

        /// <summary>Compressor ratio 1..20 ("Limiter" is an alias for Compressor — set Ratio: 20).</summary>
        public float Ratio { get; set; } = 4f;

        /// <summary>Compressor attack time in ms (0.1..500).</summary>
        public float AttackMs { get; set; } = 5f;

        /// <summary>Compressor release time in ms (1..2000).</summary>
        public float ReleaseMs { get; set; } = 150f;

        /// <summary>Compressor make-up gain in dB (-24..24).</summary>
        public float MakeupDb { get; set; }

        /// <summary>True when <see cref="Type"/> maps to a built-in effect (after any alias canonicalization).</summary>
        public bool IsKnownType => CanonicalizeType(Type).Length > 0;

        /// <summary>
        /// Canonicalizes the type name and clamps every parameter into the
        /// schema range. Unknown type names are left as written so callers can
        /// reject them via <see cref="IsKnownType"/> with their own warning.
        /// </summary>
        public void Normalize()
        {
            var canonical = CanonicalizeType(Type);
            if (canonical.Length > 0)
                Type = canonical;

            Mix = Math.Clamp(Mix, 0f, 1f);
            TimeMs = Math.Clamp(TimeMs, 1f, 2000f);
            Feedback = Math.Clamp(Feedback, 0f, 0.95f);
            RateHz = Math.Clamp(RateHz, 0.05f, 10f);
            DepthMs = Math.Clamp(DepthMs, 0f, 10f);
            CutoffHz = Math.Clamp(CutoffHz, 20f, 20000f);
            Q = Math.Clamp(Q, 0.1f, 20f);
            Drive = Math.Clamp(Drive, 1f, 20f);
            RoomSize = Math.Clamp(RoomSize, 0f, 1f);
            Damp = Math.Clamp(Damp, 0f, 1f);
            ThresholdDb = Math.Clamp(ThresholdDb, -60f, 0f);
            Ratio = Math.Clamp(Ratio, 1f, 20f);
            AttackMs = Math.Clamp(AttackMs, 0.1f, 500f);
            ReleaseMs = Math.Clamp(ReleaseMs, 1f, 2000f);
            MakeupDb = Math.Clamp(MakeupDb, -24f, 24f);
        }

        private static string CanonicalizeType(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return string.Empty;

            switch (typeName.Trim().ToLowerInvariant())
            {
                case "reverb":
                case "rvb":
                    return "Reverb";
                case "delay":
                case "echo":
                    return "Delay";
                case "lowpass":
                case "low-pass":
                case "low_pass":
                case "lp":
                    return "LowPass";
                case "highpass":
                case "high-pass":
                case "high_pass":
                case "hp":
                    return "HighPass";
                case "bandpass":
                case "band-pass":
                case "band_pass":
                case "bp":
                    return "BandPass";
                case "chorus":
                    return "Chorus";
                case "distortion":
                case "drive":
                case "overdrive":
                    return "Distortion";
                case "compressor":
                case "comp":
                case "limiter":
                    return "Compressor";
                default:
                    return string.Empty;
            }
        }

        /// <summary>
        /// Flat, editor/serializer-facing form: the canonical type name plus
        /// only the parameters the type actually reads (one line per slot in
        /// YAML instead of every field of the record). Values keep the slot's
        /// current clamped state.
        /// </summary>
        public Dictionary<string, object?> ExportFlat()
        {
            var result = new Dictionary<string, object?> { ["Type"] = Type };

            switch (Type)
            {
                case "Reverb":
                    result["RoomSize"] = RoomSize;
                    result["Damp"] = Damp;
                    result["Mix"] = Mix;
                    break;

                case "Delay":
                    result["TimeMs"] = TimeMs;
                    result["Feedback"] = Feedback;
                    result["Mix"] = Mix;
                    break;

                case "LowPass":
                case "HighPass":
                case "BandPass":
                    result["CutoffHz"] = CutoffHz;
                    result["Q"] = Q;
                    break;

                case "Chorus":
                    result["RateHz"] = RateHz;
                    result["DepthMs"] = DepthMs;
                    result["Mix"] = Mix;
                    break;

                case "Distortion":
                    result["Drive"] = Drive;
                    result["Mix"] = Mix;
                    break;

                case "Compressor":
                    result["ThresholdDb"] = ThresholdDb;
                    result["Ratio"] = Ratio;
                    result["AttackMs"] = AttackMs;
                    result["ReleaseMs"] = ReleaseMs;
                    result["MakeupDb"] = MakeupDb;
                    result["Mix"] = Mix;
                    break;
            }

            return result;
        }

        /// <summary>
        /// Cheap change signature for per-frame rebuild checks (AudioSystem
        /// compares bus chains frame to frame and only rebuilds effect
        /// instances when the values actually changed).
        /// </summary>
        public string GetSignature()
        {
            var culture = CultureInfo.InvariantCulture;
            return string.Join("|",
                Type,
                Mix.ToString(culture),
                TimeMs.ToString(culture),
                Feedback.ToString(culture),
                RateHz.ToString(culture),
                DepthMs.ToString(culture),
                CutoffHz.ToString(culture),
                Q.ToString(culture),
                Drive.ToString(culture),
                RoomSize.ToString(culture),
                Damp.ToString(culture),
                ThresholdDb.ToString(culture),
                Ratio.ToString(culture),
                AttackMs.ToString(culture),
                ReleaseMs.ToString(culture),
                MakeupDb.ToString(culture));
        }
    }

    /// <summary>
    /// One aux-send on a mixer bus (<see cref="AudioBus.Sends"/>): a share of
    /// the source bus's post-insert signal routed into the target bus's mix.
    /// Level clamps to 0..1 (unity aux send). The engine resolves the target
    /// bus by name when it attaches the send to the software graph; unknown
    /// targets are dropped with a warning there, never silently renamed.
    /// </summary>
    public sealed class AudioBusSend
    {
        public AudioBusSend()
            : this(string.Empty, 1f)
        {
        }

        public AudioBusSend(string target, float level)
        {
            Target = target ?? string.Empty;
            Level = level;
        }

        /// <summary>Target bus name (case-insensitive); empty targets are dropped on load.</summary>
        public string Target { get; set; }

        /// <summary>Send multiplier 0..1 applied to the source bus's post-insert signal.</summary>
        public float Level { get; set; } = 1f;
    }
}
