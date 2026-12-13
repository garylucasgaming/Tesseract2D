using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// One named mixing bus of the project-level <see cref="AudioMixer"/> asset.
    /// Buses are flat (no hierarchy): a bus carries a unity-gain-centered
    /// <see cref="Gain"/>, a <see cref="Mute"/> flag, and a <see cref="Solo"/>
    /// flag. Phase 3b adds serialized <see cref="Effects"/> slots (built-in DSP
    /// types applied post-voice-sum, pre-gain on the software graph), aux
    /// <see cref="Sends"/> into other buses, and optional sidechain ducking
    /// (<see cref="SidechainSource"/>). Voices never own or reference a bus —
    /// <c>AudioComponent.Bus</c> is a plain name and <c>AudioSystem</c> looks the
    /// multiplier up per frame. Effects/sends/sidechain affect the software
    /// mixing backend only; the hardware backend has no bus signal to process.
    /// </summary>
    public sealed class AudioBus
    {
        public AudioBus()
            : this(AudioMixer.MasterBusName)
        {
        }

        public AudioBus(string name)
        {
            Name = string.IsNullOrWhiteSpace(name)
                ? AudioMixer.MasterBusName
                : name.Trim();
        }

        /// <summary>Unique bus display name (case-insensitive lookups).</summary>
        public string Name { get; set; }

        /// <summary>Linear multiplier applied to every voice routed here (0..4; &gt;1 clamps back to 1 at the voice because XNA voices cannot exceed unity).</summary>
        public float Gain { get; set; } = 1f;

        /// <summary>Silences this bus (solo mode overrides: see <see cref="AudioMixer.ResolveBusGain"/>).</summary>
        public bool Mute { get; set; }

        /// <summary>Requests solo mode; when any bus is soloed only soloed buses stay audible.</summary>
        public bool Solo { get; set; }

        /// <summary>Built-in effect slots applied to the bus sum post-voice-sum, pre-gain (software graph only; default empty = none).</summary>
        public List<AudioEffectSlot> Effects { get; set; } = new();

        /// <summary>Aux sends from this bus's post-insert signal into target buses (0..1 level each; default empty = none).</summary>
        public List<AudioBusSend> Sends { get; set; } = new();

        /// <summary>Sidechain source bus name; empty disables sidechain ducking on this bus. Must name another (non-Master) bus.</summary>
        public string SidechainSource { get; set; } = string.Empty;

        /// <summary>Sidechain compressor threshold in dBFS (-60..0) measured on the source bus's peak envelope.</summary>
        public float SidechainThresholdDb { get; set; } = -20f;

        /// <summary>Sidechain compression ratio 1..20.</summary>
        public float SidechainRatio { get; set; } = 4f;

        /// <summary>Sidechain attack time in ms (0.1..500) — how fast ducking engages.</summary>
        public float SidechainAttackMs { get; set; } = 5f;

        /// <summary>Sidechain release time in ms (1..2000) — how fast ducking recovers.</summary>
        public float SidechainReleaseMs { get; set; } = 150f;

        /// <summary>True when this bus requests sidechain ducking from <see cref="SidechainSource"/>.</summary>
        public bool HasSidechain => !string.IsNullOrWhiteSpace(SidechainSource);

        /// <summary>True for the (single) Master output bus.</summary>
        public bool IsMaster =>
            string.Equals(Name, AudioMixer.MasterBusName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runtime model of the project's <c>.mixer</c> YAML asset (see
    /// <c>AudioMixerSerializer</c> for the serialized DTO). The mixer is a
    /// project-level asset: every scene's <c>AudioSystem</c> resolves the same
    /// one, and scenes without a project mixer (or without a matching bus) keep
    /// working through the implicit Master bus at unity gain — existing scenes
    /// need zero changes.
    /// </summary>
    public sealed class AudioMixer
    {
        /// <summary>The physical output bus every voice sums through.</summary>
        public const string MasterBusName = "Master";

        /// <summary>Schema-clamped bus gain range; >1 allows headroom intent but cannot exceed unity at the XNA voice.</summary>
        public const float MinGain = 0f;
        public const float MaxGain = 4f;

        private readonly Dictionary<string, AudioBus> _index;

        public AudioMixer()
            : this(new List<AudioBus>())
        {
        }

        public AudioMixer(IEnumerable<AudioBus>? buses)
        {
            Buses = buses?.Select(ToNormalizedBus).ToList() ?? new List<AudioBus>();

            // Duplicate names (case differences) collapse onto the first entry,
            // so the editor dropdown never shows the same bus twice.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Buses.RemoveAll(bus => !seen.Add(bus.Name));

            _index = new Dictionary<string, AudioBus>(StringComparer.OrdinalIgnoreCase);
            foreach(var bus in Buses)
            {
                _index[bus.Name] = bus;
            }

            EnsureMasterBus();
        }

        public List<AudioBus> Buses { get; }

        /// <summary>A mixer asset with no buses (e.g. a literal <c>{}</c> file) still has a unity-gain Master.</summary>
        public static AudioMixer CreateDefault() => new();

        /// <summary>True when any bus requests solo; solo mode mutes every non-soloed bus.</summary>
        public bool AnySolo => Buses.Any(bus => bus.Solo);

        /// <summary>Case-insensitive bus lookup; null/empty resolves to Master. Returns null only when no Master exists (never after EnsureMasterBus).</summary>
        public AudioBus? FindBus(string? busName)
        {
            var key = string.IsNullOrWhiteSpace(busName) ? MasterBusName : busName.Trim();
            return _index.TryGetValue(key, out var bus) ? bus : null;
        }

        /// <summary>
        /// Per-frame voice multiplier for a routed bus name, including mute/solo
        /// semantics. The precise rule implemented here:
        /// - No solo active: a bus is audible unless its own <see cref="AudioBus.Mute"/> is set.
        /// - Solo active: only soloed buses are audible — every other bus is muted.
        /// - Master is the output bus and is exempt from solo exclusion (soloing
        ///   Music must not silence the sum), but <c>Master.Mute</c> still
        ///   silences the entire output, and Master itself can be soloed (which
        ///   mutes every other bus, as it activates solo mode).
        /// - <see cref="AudioBus.Mute"/> is absolute: mute+solo stays silent,
        ///   and Master.Mute wins during solo mode too.
        /// - An unknown bus name (or the implicit mixer-less case) resolves to
        ///   the Master bus state, so routing typos fall back to unity-gain
        ///   Master behavior instead of dropping audio.
        /// </summary>
        public float ResolveBusGain(string? busName)
        {
            var bus = FindBus(busName) ?? FindBus(MasterBusName);
            if(bus is null)
            {
                return 1f;
            }

            // Mute stays absolute: even a soloed (or the Master) bus honors its
            // own Mute, so mute+solo is silent. Master.Mute additionally
            // silences the ENTIRE output — it is the physical output bus, so
            // every other bus resolves to 0 while it is muted (mute wins over
            // solo too: Master.Mute silences during solo mode as well).
            var master = FindBus(MasterBusName);
            var masterMuted = master is { Mute: true };
            var audible = !masterMuted
                && (AnySolo ? (bus.Solo || bus.IsMaster) : true)
                && !bus.Mute;

            return audible ? Math.Clamp(bus.Gain, MinGain, MaxGain) : 0f;
        }

        /// <summary>Guarantees exactly one Master bus (created at unity gain, no mute/solo) at the front of the list.</summary>
        private void EnsureMasterBus()
        {
            if(!_index.ContainsKey(MasterBusName))
            {
                var master = new AudioBus(MasterBusName);
                Buses.Insert(0, master);
                _index[MasterBusName] = master;
            }
        }

        private static AudioBus ToNormalizedBus(AudioBus bus)
        {
            bus.Name = string.IsNullOrWhiteSpace(bus.Name)
                ? MasterBusName
                : bus.Name.Trim();
            bus.Gain = Math.Clamp(bus.Gain, MinGain, MaxGain);

            // Phase 3b normalization: clamp sidechain fields, normalize slots,
            // and drop empty-target / self-target sends silently (unknown
            // targets are caught later at graph attachment, which logs).
            bus.SidechainSource = bus.HasSidechain ? bus.SidechainSource.Trim() : string.Empty;
            bus.SidechainThresholdDb = Math.Clamp(bus.SidechainThresholdDb, -60f, 0f);
            bus.SidechainRatio = Math.Clamp(bus.SidechainRatio, 1f, 20f);
            bus.SidechainAttackMs = Math.Clamp(bus.SidechainAttackMs, 0.1f, 500f);
            bus.SidechainReleaseMs = Math.Clamp(bus.SidechainReleaseMs, 1f, 2000f);

            bus.Effects ??= new List<AudioEffectSlot>();
            bus.Effects.RemoveAll(slot => slot is null);
            foreach(var slot in bus.Effects)
                slot.Normalize();
            bus.Effects.RemoveAll(slot => !slot.IsKnownType);

            bus.Sends ??= new List<AudioBusSend>();
            bus.Sends.RemoveAll(send => send is null || string.IsNullOrWhiteSpace(send.Target));
            foreach(var send in bus.Sends)
            {
                send.Target = send.Target.Trim();
                send.Level = Math.Clamp(send.Level, 0f, 1f);
            }
            bus.Sends.RemoveAll(send => string.Equals(send.Target, bus.Name, StringComparison.OrdinalIgnoreCase));

            return bus;
        }
    }
}
