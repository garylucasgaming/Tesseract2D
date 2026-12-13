using System;
using System.Collections.Generic;
using System.Threading;
using Engine.Core.Utilities;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// One software mixing voice: the render-thread-owned state for one playing
    /// clip. Created on the update thread by <see cref="AudioGraph.CreateVoice"/>,
    /// then handed to the audio thread through the graph's lock-free command
    /// queue; from that point on only the audio thread advances
    /// <see cref="Position"/> and toggles <see cref="Playing"/>.
    /// <para>Hot parameters (<see cref="Gain"/>, <see cref="Pan"/>,
    /// <see cref="RateRatio"/>, <see cref="Looping"/>) are written by the update
    /// thread via <c>SoftwareAudioPlayback</c> setters and read by the audio
    /// thread at the start of each render quantum. All are aligned 32-bit
    /// values, so .NET guarantees the writes are atomic; a quantum-stale value
    /// is benign for audio parameters (same policy as the hardware backend,
    /// whose instance properties are also updated a frame late).</para>
    /// </summary>
    internal sealed class VoiceHandle
    {
        /// <summary>Interleaved source PCM (float, one entry per source channel). Owned by the clip cache; never mutated here.</summary>
        public float[]? Pcm { get; set; }

        /// <summary>Channel count of <see cref="Pcm"/> (1 = mono, 2 = stereo).</summary>
        public int SourceChannels { get; set; } = 1;

        /// <summary>Sample rate of <see cref="Pcm"/>; folded into <see cref="RateRatio"/>.</summary>
        public int SourceSampleRate { get; set; } = AudioGraph.SampleRate;

        /// <summary>Source samples consumed per output frame (source rate × 2^pitch ÷ output rate). Audio-thread read, update-thread written.</summary>
        public double RateRatio { get; set; } = 1d;

        /// <summary>Fractional source position (resampler phase). Audio-thread owned; reset to 0 by a Play command.</summary>
        public double Position { get; set; }

        /// <summary>Linear voice gain (component volume × spatial attenuation; bus gain is applied at the bus node, not here).</summary>
        public float Gain { get; set; } = 1f;

        /// <summary>Stereo pan in [-1, 1] exactly as <c>AudioSystem.ApplySpatial</c> computes it.</summary>
        public float Pan { get; set; }

        /// <summary>Component pitch in [-1, 1] (kept for parity/debug; <see cref="RateRatio"/> carries the actual rate).</summary>
        public float Pitch { get; set; }

        public bool Looping { get; set; }

        /// <summary>True while the audio thread is actively resampling this voice (volatile: read cross-thread).</summary>
        public volatile bool Playing;

        /// <summary>True once the voice must never sound again (disposed or stolen). Render skips it; the next compaction drops it.</summary>
        public volatile bool Removed;

        /// <summary>Preview voices bypass the whole bus/master graph and sum straight into the output at unity (editor previews bypass mixing like they bypass spatialization).</summary>
        public volatile bool BypassMixing;

        /// <summary>Index into <see cref="AudioGraph"/>'s bus list this voice routes to (master index when unknown).</summary>
        public int BusNodeIndex { get; set; }

        /// <summary>Monotonic creation order; the voice-stealing policy prefers the oldest non-looping voice.</summary>
        public long Sequence { get; set; }

        /// <summary>
        /// ENGINE-INTERNAL per-voice effect chain. Runs after resampling/upmix,
        /// before gain/pan. The audio thread reads this reference once per
        /// render quantum (<see cref="AudioGraph.MixVoiceInto"/>); the update
        /// thread swaps the WHOLE list via <see cref="ReplaceEffects"/> so a
        /// rebuilt chain never races a mid-iteration mutation.
        /// </summary>
        private List<IAudioEffect> _effects = new();

        public List<IAudioEffect> Effects => _effects;

        /// <summary>ENGINE-INTERNAL: atomically swaps the per-voice chain (Phase 3b: AudioComponent effect slots).</summary>
        internal void ReplaceEffects(List<IAudioEffect> effects) => _effects = effects ?? new List<IAudioEffect>();
    }

    /// <summary>
    /// ENGINE-INTERNAL per-bus mixing node (Phase 3b insertion point). Its
    /// <see cref="Gain"/> is refreshed each frame by
    /// <c>AudioSystem.SyncSoftwareBusGains</c> from
    /// <c>AudioMixer.ResolveBusGain</c> (mute/solo semantics reproduced exactly,
    /// evaluated on the update thread — the audio thread never touches the mixer
    /// object). <see cref="Inserts"/> runs post-voice-sum, pre-gain.
    /// </summary>
    internal sealed class BusNode
    {
        internal BusNode(string name, int index)
        {
            Name = name;
            Index = index;
        }

        public string Name { get; }

        /// <summary>Index into the graph's bus list (Master is always 0).</summary>
        public int Index { get; }

        /// <summary>Bus multiplier from <c>AudioMixer.ResolveBusGain</c> (0 when muted/solo-excluded). Aligned 32-bit write, benign staleness.</summary>
        public float Gain { get; set; } = 1f;

        /// <summary>
        /// ENGINE-INTERNAL bus insert chain: processes the summed bus signal
        /// pre-gain. The audio thread reads the reference once per quantum;
        /// <see cref="ReplaceInserts"/> swaps the whole list (rebuilt only when
        /// the mixer asset's slot signature changes).
        /// </summary>
        private List<IAudioEffect> _inserts = new();

        public List<IAudioEffect> Inserts => _inserts;

        /// <summary>ENGINE-INTERNAL: change signature of the serialized slots that built <see cref="_inserts"/> (update-thread only).</summary>
        internal string InsertSignature { get; set; } = string.Empty;

        /// <summary>ENGINE-INTERNAL: atomically swaps the bus insert chain (Phase 3b: mixer-asset effect slots).</summary>
        internal void ReplaceInserts(List<IAudioEffect> inserts) => _inserts = inserts ?? new List<IAudioEffect>();

        /// <summary>ENGINE-INTERNAL aux-send list: post-insert taps routed into target bus mixes (Phase 3b processing).</summary>
        private List<BusSend> _sends = new();

        public List<BusSend> Sends => _sends;

        /// <summary>ENGINE-INTERNAL: atomically swaps the resolved send list (update thread).</summary>
        internal void ReplaceSends(List<BusSend> sends) => _sends = sends ?? new List<BusSend>();

        /// <summary>ENGINE-INTERNAL bus-level sidechain ducking config + envelope state (null = off). Swapped atomically by <see cref="ReplaceSidechain"/>.</summary>
        private BusSidechain? _sidechain;

        public BusSidechain? Sidechain => _sidechain;

        /// <summary>ENGINE-INTERNAL: atomically swaps the sidechain config (update thread).</summary>
        internal void ReplaceSidechain(BusSidechain? sidechain) => _sidechain = sidechain;

        /// <summary>Audio-thread scratch mix (interleaved stereo), reused across render quanta. Audio-thread owned.</summary>
        internal float[] Mix { get; set; } = Array.Empty<float>();
    }

    /// <summary>
    /// ENGINE-INTERNAL aux-send descriptor attached to <see cref="BusNode.Sends"/>.
    /// The graph's <c>SetBusSends</c> resolves <see cref="TargetBusName"/> into
    /// <see cref="Target"/> when it attaches the send; a send whose target is
    /// unknown (or is the source bus itself) is dropped there, never rendered.
    /// </summary>
    internal sealed class BusSend
    {
        public BusSend(string targetBusName, float level)
        {
            TargetBusName = targetBusName;
            Level = level;
        }

        public string TargetBusName { get; set; }

        /// <summary>Send multiplier applied to the source bus's post-insert signal (clamped 0..1).</summary>
        public float Level { get; set; } = 1f;

        /// <summary>Resolved target node from the graph's append-only bus list (null = not attached / dropped).</summary>
        internal BusNode? Target { get; set; }
    }

    /// <summary>
    /// ENGINE-INTERNAL bus-level sidechain: a peak envelope follower over the
    /// SOURCE bus's post-insert mix drives a downward gain reduction on the
    /// TARGET bus. All DSP state lives here on the audio thread only; the
    /// update thread swaps whole instances via <see cref="BusNode.ReplaceSidechain"/>.
    /// <para>Per frame: the stereo peak of the source moves a one-pole envelope
    /// (attack coefficient while rising, release while falling); the envelope
    /// above the threshold maps through 1/ratio to the reduced output level,
    /// and the resulting per-frame gain multiplies both target channels
    /// (pre-gain, post-insert — so the bus's own inserts hear the un-ducked
    /// signal, and the ducked signal is what sums to Master).</para>
    /// </summary>
    internal sealed class BusSidechain
    {
        public BusSidechain(int sourceBusIndex, float thresholdDb, float ratio, float attackMs, float releaseMs, int sampleRate)
        {
            SourceBusIndex = sourceBusIndex;
            ThresholdDb = thresholdDb;
            Ratio = ratio;
            AttackMs = attackMs;
            ReleaseMs = releaseMs;
            SampleRate = sampleRate;
        }

        public int SourceBusIndex { get; }

        public float ThresholdDb { get; }

        public float Ratio { get; }

        public float AttackMs { get; }

        public float ReleaseMs { get; }

        public int SampleRate { get; }

        /// <summary>True when the config (source + parameters) matches; avoids rebuilding follower state for identical mixer values.</summary>
        public bool Matches(int sourceBusIndex, float thresholdDb, float ratio, float attackMs, float releaseMs, int sampleRate) =>
            SourceBusIndex == sourceBusIndex &&
            Math.Abs(ThresholdDb - thresholdDb) < 1e-4f &&
            Math.Abs(Ratio - ratio) < 1e-4f &&
            Math.Abs(AttackMs - attackMs) < 1e-4f &&
            Math.Abs(ReleaseMs - releaseMs) < 1e-4f &&
            SampleRate == sampleRate;

        private float _envelope; // linear peak follower state (audio-thread owned)

        /// <summary>Applies the ducking gain from <paramref name="sourceMix"/> (post-insert source bus) onto <paramref name="targetMix"/> in place.</summary>
        public void Process(float[] sourceMix, float[] targetMix, int frameCount)
        {
            float thresholdLinear = MathF.Pow(10f, ThresholdDb / 20f);
            float attackCoef = MathF.Exp(-1f / (Math.Max(0.01f, AttackMs) * 0.001f * SampleRate));
            float releaseCoef = MathF.Exp(-1f / (Math.Max(1f, ReleaseMs) * 0.001f * SampleRate));
            float ratio = Math.Max(1f, Ratio);
            float envelope = _envelope;

            for (int frame = 0; frame < frameCount; frame++)
            {
                float peak = Math.Max(
                    Math.Abs(sourceMix[frame * 2]),
                    Math.Abs(sourceMix[frame * 2 + 1]));

                envelope += (peak - envelope) * (peak > envelope ? attackCoef : releaseCoef);

                float gain = 1f;
                if (envelope > thresholdLinear && envelope > 1e-9f)
                {
                    float over = envelope / thresholdLinear;
                    float outLevel = thresholdLinear * MathF.Pow(over, 1f / ratio);
                    gain = outLevel / envelope;
                }

                targetMix[frame * 2] *= gain;
                targetMix[frame * 2 + 1] *= gain;
            }

            _envelope = envelope;
        }

        public void Reset() => _envelope = 0f;
    }

    /// <summary>
    /// The software DSP mixing graph: voices → per-voice chain → bus → master →
    /// output, rendered by <see cref="RenderInto"/> on the dedicated audio thread
    /// (or by tests, synchronously). All mixing is float; the output sink
    /// converts to 16-bit PCM. The update thread never mixes: it only mutates
    /// voice/bus parameters (atomic aligned writes) and enqueues structural
    /// commands (play/stop/remove) through an SPSC ring buffer.
    /// </summary>
    public sealed class AudioGraph : IDisposable
    {
        /// <summary>Fixed output sample rate of the software backend.</summary>
        public const int SampleRate = 48000;

        /// <summary>Fixed output channel count (stereo interleaved).</summary>
        public const int Channels = 2;

        /// <summary>
        /// Voice budget: at the 10 ms quantum this bounds the per-quantum work to
        /// ~64 × 480 frames of LERP resampling (+ effect chains in 3b), which
        /// stays inside a soft-real-time budget on one dedicated thread. A Play
        /// on a full graph steals the oldest non-looping voice instead of
        /// growing unbounded.
        /// </summary>
        public const int MaxVoices = 64;

        /// <summary>10 ms render quantum at 48 kHz; see <see cref="AudioOutputThread"/> for the full latency budget.</summary>
        public const int FramesPerBuffer = 480;

        private readonly int _sampleRate;
        private readonly int _maxVoices;
        private readonly VoiceCommandQueue _commands;
        private readonly List<VoiceHandle> _voices = new();
        private readonly List<BusNode> _buses = new();
        private readonly Dictionary<string, BusNode> _busIndex = new(StringComparer.OrdinalIgnoreCase);
        private BusNode[] _busSnapshot;
        private float[] _voiceScratch = Array.Empty<float>();
        private long _sequence;
        private bool _disposed;

        public AudioGraph(int sampleRate = SampleRate, int maxVoices = MaxVoices)
        {
            _sampleRate = sampleRate;
            _maxVoices = maxVoices;
            _commands = new VoiceCommandQueue(1024);
            var master = new BusNode(AudioMixer.MasterBusName, 0);
            _buses.Add(master);
            _busIndex[master.Name] = master;
            _busSnapshot = new[] { master };
        }

        /// <summary>The Master output bus (always present at index 0).</summary>
        internal BusNode Master => _busSnapshot[0];

        /// <summary>
        /// Creates a silent, unstarted voice routed to <paramref name="busName"/>
        /// (unknown names route to Master, matching
        /// <c>AudioMixer.ResolveBusGain</c>'s fallback). Called from the update
        /// thread; the voice becomes renderable after the audio thread drains the
        /// queued add.
        /// </summary>
        internal VoiceHandle CreateVoice(string busName)
        {
            var voice = new VoiceHandle
            {
                Sequence = _sequence++,
                RateRatio = 1d,
                BusNodeIndex = ResolveBusIndex(busName, createIfMissing: false),
            };

            _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Add, voice));
            return voice;
        }

        /// <summary>
        /// Bus index for a bus name (case-insensitive). Known names map to their
        /// node; UNKNOWN names follow <c>AudioMixer.ResolveBusGain</c>'s fallback
        /// and resolve to the Master bus (index 0) when
        /// <paramref name="createIfMissing"/> is false — the routing path uses
        /// that so a typo'd component bus cannot escape the master bus's gain.
        /// Mixer-side gain sync (<see cref="SetBusGain"/>) creates nodes on first
        /// use so Phase 3b can attach inserts/sends to them.
        /// <para>Update-thread only. The audio thread never touches this list —
        /// it reads the immutable <see cref="_busSnapshot"/> array published
        /// below (indices are stable: nodes are append-only).</para>
        /// </summary>
        internal int ResolveBusIndex(string? busName, bool createIfMissing = true)
        {
            var key = string.IsNullOrWhiteSpace(busName) ? AudioMixer.MasterBusName : busName.Trim();
            if (_busIndex.TryGetValue(key, out var node))
                return node.Index;

            if (!createIfMissing)
                return 0; // unknown bus name → Master, like the hardware fallback

            var created = new BusNode(key, _buses.Count);
            _buses.Add(created);
            _busIndex[key] = created;
            PublishBusSnapshot();
            return created.Index;
        }

        /// <summary>Publishes the append-only bus list as an immutable array for the audio thread.</summary>
        private void PublishBusSnapshot() => Volatile.Write(ref _busSnapshot, _buses.ToArray());

        /// <summary>Audio-thread view of the bus nodes (immutable, append-only indices).</summary>
        private BusNode[] BusSnapshot => Volatile.Read(ref _busSnapshot);

        /// <summary>ENGINE-INTERNAL: bus node access by name for Phase 3b effect/send attachment (creates the node on first use).</summary>
        internal BusNode GetBusNode(string busName) => _buses[ResolveBusIndex(busName)];

        /// <summary>
        /// Sets one bus node's gain from the update thread. Called by
        /// <c>AudioSystem.SyncSoftwareBusGains</c> with
        /// <c>AudioMixer.ResolveBusGain(name)</c> so mute/solo semantics are
        /// reproduced exactly; takes effect at the next render quantum.
        /// </summary>
        internal void SetBusGain(string busName, float gain)
        {
            var node = _buses[ResolveBusIndex(busName)];
            node.Gain = Math.Clamp(gain, AudioMixer.MinGain, AudioMixer.MaxGain);
        }

        /// <summary>
        /// ENGINE-INTERNAL (Phase 3b): attaches the mixer asset's effect slots
        /// as a bus insert chain, rebuilt only when the slot signature changes
        /// (the sync runs every frame; building Freeverb-scale buffers every
        /// frame would churn the audio thread's caches). Unknown slot types are
        /// logged and skipped. Update-thread only.
        /// </summary>
        internal void SetBusInserts(string busName, IReadOnlyList<AudioEffectSlot> slots, string signature)
        {
            var node = _buses[ResolveBusIndex(busName)];
            if (string.Equals(node.InsertSignature, signature, StringComparison.Ordinal))
                return;

            node.InsertSignature = signature;
            var built = new List<IAudioEffect>();
            if (slots is not null)
            {
                foreach (var slot in slots)
                {
                    if (slot is null)
                        continue;

                    var effect = AudioEffectFactory.Create(slot, _sampleRate);
                    if (effect is not null)
                        built.Add(effect);
                }
            }

            node.ReplaceInserts(built);
        }

        /// <summary>
        /// ENGINE-INTERNAL (Phase 3b): attaches the mixer asset's aux sends to a
        /// bus, resolving each target by name against the graph's bus list.
        /// Unknown targets and self-sends are logged and dropped (never
        /// silently re-routed to Master). Update-thread only.
        /// </summary>
        internal void SetBusSends(string busName, IReadOnlyList<AudioBusSend> sends)
        {
            var node = _buses[ResolveBusIndex(busName)];
            var resolved = new List<BusSend>();
            if (sends is not null)
            {
                foreach (var send in sends)
                {
                    if (send is null || string.IsNullOrWhiteSpace(send.Target))
                        continue;

                    var targetKey = send.Target.Trim();
                    var index = ResolveBusIndex(targetKey, createIfMissing: false);
                    var target = _buses[index];
                    if (!string.Equals(target.Name, targetKey, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Warning(
                            $"[Audio] Bus '{node.Name}' send target '{targetKey}' is not a mixer bus; send dropped.",
                            source: "AudioGraph",
                            category: "audio");
                        continue;
                    }

                    if (target.Index == node.Index)
                    {
                        Log.Warning(
                            $"[Audio] Bus '{node.Name}' sends to itself; send dropped.",
                            source: "AudioGraph",
                            category: "audio");
                        continue;
                    }

                    resolved.Add(new BusSend(targetKey, Math.Clamp(send.Level, 0f, 1f)) { Target = target });
                }
            }

            node.ReplaceSends(resolved);
        }

        /// <summary>
        /// ENGINE-INTERNAL (Phase 3b): attaches bus-level sidechain ducking. The
        /// source must be a real non-Master, non-self bus (Master's mix is only
        /// assembled after sidechain processing, so detecting on Master would be
        /// silent; self-sidechain is a no-op) — anything else logs and clears
        /// the sidechain. Update-thread only.
        /// </summary>
        internal void SetBusSidechain(string busName, string? sourceBusName, float thresholdDb, float ratio, float attackMs, float releaseMs)
        {
            var node = _buses[ResolveBusIndex(busName)];

            if (string.IsNullOrWhiteSpace(sourceBusName))
            {
                node.ReplaceSidechain(null);
                return;
            }

            var sourceKey = sourceBusName.Trim();
            var sourceIndex = ResolveBusIndex(sourceKey, createIfMissing: false);
            var source = _buses[sourceIndex];
            if (!string.Equals(source.Name, sourceKey, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warning(
                    $"[Audio] Bus '{node.Name}' sidechain source '{sourceKey}' is not a mixer bus; sidechain off.",
                    source: "AudioGraph",
                    category: "audio");
                node.ReplaceSidechain(null);
                return;
            }

            if (source.Index == node.Index || source.Index == 0)
            {
                Log.Warning(
                    $"[Audio] Bus '{node.Name}' sidechain source '{sourceKey}' is invalid (self or Master); sidechain off.",
                    source: "AudioGraph",
                    category: "audio");
                node.ReplaceSidechain(null);
                return;
            }

            var existing = node.Sidechain;
            if (existing is not null && existing.Matches(source.Index, thresholdDb, ratio, attackMs, releaseMs, _sampleRate))
                return; // identical config: keep the follower's envelope state

            node.ReplaceSidechain(new BusSidechain(
                source.Index,
                Math.Clamp(thresholdDb, -60f, 0f),
                Math.Clamp(ratio, 1f, 20f),
                Math.Clamp(attackMs, 0.1f, 500f),
                Math.Clamp(releaseMs, 1f, 2000f),
                _sampleRate));
        }

        /// <summary>Enqueues a Play on the update thread; the audio thread resets the position and starts rendering it.</summary>
        internal void PlayVoice(VoiceHandle voice) => _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Play, voice));

        /// <summary>Enqueues a Stop (silence + position reset, like <c>SoundEffectInstance.Stop</c>).</summary>
        internal void StopVoice(VoiceHandle voice) => _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Stop, voice));

        /// <summary>Enqueues a Remove; the voice is dropped from the graph at the next drain.</summary>
        internal void RemoveVoice(VoiceHandle voice) => _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Remove, voice));

        /// <summary>
        /// Enqueues a Pause (Phase 4a song voices): silences the voice but KEEPS
        /// its position, so <see cref="ResumeVoice"/> continues mid-sound —
        /// unlike Stop, which rewinds.
        /// </summary>
        internal void PauseVoice(VoiceHandle voice) => _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Pause, voice));

        /// <summary>Enqueues a Resume: re-activates a paused voice at its kept position (Play still rewinds).</summary>
        internal void ResumeVoice(VoiceHandle voice) => _commands.TryEnqueue(new VoiceCommand(VoiceCommandKind.Resume, voice));

        /// <summary>
        /// Renders exactly <paramref name="frameCount"/> stereo frames into
        /// <paramref name="destination"/> (interleaved float, length ≥ frames × 2).
        /// Drains pending structural commands first, so this is the one method
        /// both the audio thread loop and tests call.
        /// </summary>
        public void RenderInto(float[] destination, int frameCount)
        {
            if (_disposed)
                return;

            int sampleCount = frameCount * Channels;
            if (destination.Length < sampleCount)
                throw new ArgumentException($"Destination needs {sampleCount} samples for {frameCount} frames.", nameof(destination));

            DrainCommands();
            Array.Clear(destination, 0, sampleCount);
            var buses = BusSnapshot; // immutable for this whole quantum
            EnsureScratch(buses, frameCount);

            // Every bus mix restarts from silence each quantum.
            foreach (var bus in buses)
                Array.Clear(bus.Mix!, 0, sampleCount);

            // Voice → bus: each voice accumulates into its bus node's pre-gain mix.
            foreach (var voice in _voices)
            {
                if (voice.BypassMixing || voice.Removed)
                    continue;

                var bus = buses[Math.Clamp(voice.BusNodeIndex, 0, buses.Length - 1)];
                MixVoiceInto(voice, bus.Mix!, frameCount);
            }

            // Phase B: per-bus inserts (pre-gain) then aux sends. Buses process
            // in index order, so a send into a HIGHER-indexed bus feeds that
            // bus's insert chain (the standard "send to a reverb bus whose
            // reverb is an insert" case); a send into a lower-indexed bus lands
            // after that bus's inserts ran this quantum (it still reaches the
            // sum, just unprocessed — documented order-dependent semantics).
            // Master is index 0 and processed last, so every send to Master
            // passes through the Master insert chain.
            foreach (var bus in buses)
            {
                if (bus.Index == 0)
                    continue;

                ProcessEffects(bus.Inserts, bus.Mix!, frameCount);

                foreach (var send in bus.Sends)
                {
                    var target = send.Target;
                    if (target is null)
                        continue;

                    AddScaled(bus.Mix!, target.Mix!, frameCount, send.Level);
                }
            }

            // Phase C: sidechain ducking. Runs after inserts and sends so the
            // envelope follower detects the source bus's post-insert signal
            // (including anything sent INTO it) and the ducked signal is what
            // sums to Master below. Non-master buses only.
            foreach (var bus in buses)
            {
                if (bus.Index == 0 || bus.Sidechain is null)
                    continue;

                bus.Sidechain.Process(buses[bus.Sidechain.SourceBusIndex].Mix!, bus.Mix!, frameCount);
            }

            // Phase D: each bus (whose Gain carries AudioMixer.ResolveBusGain —
            // mute/solo semantics reproduced exactly) feeds the Master sum.
            foreach (var bus in buses)
            {
                if (bus.Index == 0)
                    continue;

                AddScaled(bus.Mix!, buses[0].Mix!, frameCount, bus.Gain);
            }

            // Master inserts run pre-gain; Master.Gain carries
            // ResolveBusGain("Master") — Master.Mute silences everything, solo
            // mode exempts Master exactly like the hardware path.
            ProcessEffects(buses[0].Inserts, buses[0].Mix!, frameCount);
            AddScaled(buses[0].Mix!, destination, frameCount, buses[0].Gain);

            // Bypass voices (editor previews) sum straight to the output at
            // unity, after the whole bus/master chain — previews bypass mixing
            // exactly like they bypass spatialization.
            foreach (var voice in _voices)
            {
                if (voice.BypassMixing && !voice.Removed)
                    MixVoiceInto(voice, destination, frameCount);
            }
        }

        private void DrainCommands()
        {
            while (_commands.TryDequeue(out var command))
            {
                var voice = command.Handle;
                switch (command.Kind)
                {
                    case VoiceCommandKind.Add:
                        if (!voice.Removed)
                            _voices.Add(voice);
                        break;

                    case VoiceCommandKind.Play:
                        if (voice.Removed)
                            break;

                        StealVoiceSlotIfNeeded(voice);
                        // Play always restarts from the clip head, like SoundEffectInstance.Play.
                        voice.Position = 0d;
                        voice.Playing = true;
                        break;

                    case VoiceCommandKind.Stop:
                        voice.Playing = false;
                        voice.Position = 0d;
                        break;

                    case VoiceCommandKind.Pause:
                        // Pause keeps the position (Resume continues mid-sound).
                        voice.Playing = false;
                        break;

                    case VoiceCommandKind.Resume:
                        if (!voice.Removed)
                            voice.Playing = true;
                        break;

                    case VoiceCommandKind.Remove:
                        voice.Playing = false;
                        voice.Removed = true;
                        // Effect chains must not bleed state into a future voice;
                        // new playbacks get fresh handles anyway.
                        ResetEffects(voice.Effects);
                        break;
                }
            }

            // Compaction: drop removed voices so the render loop stays tight.
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                if (_voices[i].Removed)
                    _voices.RemoveAt(i);
            }
        }

        /// <summary>Voice budget enforcement: steal the oldest playing non-looping voice (or, failing that, the oldest playing voice) when the graph is full.</summary>
        private void StealVoiceSlotIfNeeded(VoiceHandle incoming)
        {
            int playing = 0;
            VoiceHandle? oldestStealable = null;
            VoiceHandle? oldestAny = null;
            foreach (var voice in _voices)
            {
                if (!voice.Playing || voice == incoming)
                    continue;

                playing++;
                if (oldestAny is null)
                    oldestAny = voice;

                if (!voice.Looping && (oldestStealable is null || voice.Sequence < oldestStealable.Sequence))
                    oldestStealable = voice;
            }

            if (playing < _maxVoices)
                return;

            var victim = oldestStealable ?? oldestAny;
            if (victim is not null)
            {
                victim.Playing = false;
                victim.Removed = true;
            }
        }

        /// <summary>Renders one voice's stereo samples into <paramref name="target"/> (adding onto the mix) after its per-voice effect chain; returns frames rendered.</summary>
        private void MixVoiceInto(VoiceHandle voice, float[] target, int frameCount)
        {
            int sampleCount = frameCount * Channels;
            var scratch = _voiceScratch;
            Array.Clear(scratch, 0, sampleCount);

            int written = ResampleVoice(voice, scratch, frameCount);
            if (written == 0)
                return;

            // Per-voice effect chain (Phase 3b insertion point): post-resample,
            // pre-gain/pre-pan, on the voice's own signal only.
            ProcessEffects(voice.Effects, scratch, written);

            // XNA-style linear pan split with unity center: a centered voice
            // fills both channels at full gain, matching a centered hardware
            // SoundEffectInstance. The pan/attenuation VALUES come from
            // AudioSystem.ApplySpatial unchanged (contract parity).
            float pan = voice.Pan;
            float gain = voice.Gain;
            float leftGain = pan <= 0f ? gain : gain * (1f - pan);
            float rightGain = pan >= 0f ? gain : gain * (1f + pan);

            for (int frame = 0; frame < written; frame++)
            {
                target[frame * 2] += scratch[frame * 2] * leftGain;
                target[frame * 2 + 1] += scratch[frame * 2 + 1] * rightGain;
            }
        }

        /// <summary>Linear-interpolation resampler; folds the source rate and the pitch (2^pitch, XNA semantics) into one phase advance.</summary>
        private int ResampleVoice(VoiceHandle voice, float[] target, int frameCount)
        {
            var pcm = voice.Pcm;
            if (!voice.Playing || pcm is null || pcm.Length == 0)
                return 0;

            int srcChannels = Math.Max(1, voice.SourceChannels);
            int srcFrames = pcm.Length / srcChannels;
            if (srcFrames < 2)
                return 0;

            int loopEnd = srcFrames - 1; // resampler domain: positions in [0, loopEnd)
            double position = voice.Position;
            double ratio = voice.RateRatio <= 0d ? 1d : voice.RateRatio;
            int written = 0;

            for (int frame = 0; frame < frameCount; frame++)
            {
                int index = (int)position;
                if (index >= loopEnd)
                {
                    if (!voice.Looping)
                    {
                        voice.Playing = false;
                        break;
                    }

                    position %= loopEnd;
                    index = (int)position;
                }

                double fraction = position - index;
                int base0 = index * srcChannels;
                int base1 = base0 + srcChannels;
                float left, right;
                if (srcChannels == 1)
                {
                    float sample = pcm[base0] + (pcm[base1] - pcm[base0]) * (float)fraction;
                    left = right = sample;
                }
                else
                {
                    left = pcm[base0] + (pcm[base1] - pcm[base0]) * (float)fraction;
                    right = pcm[base0 + 1] + (pcm[base1 + 1] - pcm[base0 + 1]) * (float)fraction;
                }

                target[frame * 2] = left;
                target[frame * 2 + 1] = right;
                position += ratio;
                written++;
            }

            voice.Position = position;
            return written;
        }

        private void ProcessEffects(List<IAudioEffect> effects, float[] buffer, int frameCount)
        {
            if (effects.Count == 0)
                return;

            var span = buffer.AsSpan(0, frameCount * Channels);
            foreach (var effect in effects)
                effect.Process(span, _sampleRate);
        }

        private static void AddScaled(float[] source, float[] target, int frameCount, float gain)
        {
            if (gain == 0f)
                return;

            int sampleCount = frameCount * Channels;
            for (int i = 0; i < sampleCount; i++)
                target[i] += source[i] * gain;
        }

        private void EnsureScratch(BusNode[] buses, int frameCount)
        {
            int sampleCount = frameCount * Channels;
            if (_voiceScratch.Length < sampleCount)
                _voiceScratch = new float[sampleCount];

            foreach (var bus in buses)
            {
                if (bus.Mix.Length < sampleCount)
                    bus.Mix = new float[sampleCount];
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var voice in _voices)
            {
                voice.Playing = false;
                voice.Removed = true;
                ResetEffects(voice.Effects);
            }

            foreach (var bus in _buses)
            {
                ResetEffects(bus.Inserts);
                bus.Sidechain?.Reset();
            }

            _voices.Clear();
        }

        private static void ResetEffects(List<IAudioEffect> effects)
        {
            foreach (var effect in effects)
                effect.Reset();
        }

        private enum VoiceCommandKind
        {
            Add,
            Play,
            Stop,
            Remove,
            Pause,
            Resume,
        }

        private readonly struct VoiceCommand
        {
            public VoiceCommand(VoiceCommandKind kind, VoiceHandle handle)
            {
                Kind = kind;
                Handle = handle;
            }

            public VoiceCommandKind Kind { get; }

            public VoiceHandle Handle { get; }
        }

        /// <summary>
        /// Single-producer/single-consumer command ring (update thread produces,
        /// audio thread consumes). Head/tail are cross-thread via
        /// <see cref="Volatile"/>; a full ring drops the command (the ring is
        /// sized far above the per-frame command rate, so drops only signal a
        /// stalled audio thread) — a dropped Play simply delays one voice.
        /// </summary>
        private sealed class VoiceCommandQueue
        {
            private readonly VoiceCommand[] _ring;
            private int _head;
            private int _tail;

            public VoiceCommandQueue(int capacity)
            {
                _ring = new VoiceCommand[capacity];
            }

            public bool TryEnqueue(VoiceCommand command)
            {
                int next = (_head + 1) % _ring.Length;
                if (next == Volatile.Read(ref _tail))
                    return false;

                _ring[_head] = command;
                Volatile.Write(ref _head, next);
                return true;
            }

            public bool TryDequeue(out VoiceCommand command)
            {
                if (_tail == Volatile.Read(ref _head))
                {
                    command = default;
                    return false;
                }

                command = _ring[_tail];
                Volatile.Write(ref _tail, (_tail + 1) % _ring.Length);
                return true;
            }
        }
    }
}
