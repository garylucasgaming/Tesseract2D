using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.ECS;
using Engine.Core.Utilities;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>Decoded clip PCM handed to the software graph (interleaved floats in [-1, 1]).</summary>
    public sealed record AudioClipData(float[] InterleavedPcm, int Channels, int SampleRate)
    {
        public static AudioClipData Silence => new(Array.Empty<float>(), 1, AudioGraph.SampleRate);
    }

    /// <summary>
    /// Clip loader seam for the software backend: decodes one asset key to PCM
    /// (cached by the bank). Tests inject generated PCM so no audio device,
    /// content pipeline, or project is needed.
    /// </summary>
    public interface IAudioClipSource
    {
        AudioClipData? Load(string assetKey);
    }

    /// <summary>
    /// Runtime clip source for the software backend. MonoGame 3.8's
    /// <c>SoundEffect</c> exposes no public PCM/sample-rate/channels access, so
    /// instead of decoding the compiled XNB this source reads the original
    /// source asset from disk. Asset keys are content-relative
    /// (<c>&lt;subfolder&gt;/&lt;key&gt;</c>, e.g. "Audio/beep"), so the file is
    /// <c>&lt;AssetsPath&gt;/&lt;assetKey&gt;.wav</c>, parsed as 16-bit PCM RIFF
    /// (mono or stereo — the same constraint set as XNA/MonoGame SoundEffect
    /// buffers). The bank caches the decoded PCM once per key; per-voice
    /// instances never re-decode.
    /// <para>Limitation (Alpha): compressed sources (.mp3/.ogg/.wma) decode to
    /// silence under the software backend; those clips keep full playback on the
    /// default hardware backend. A warning is logged once per clip.</para>
    /// </summary>
    public sealed class AssetAudioClipSource : IAudioClipSource
    {
        /// <summary>Context supplying the project's assets path; defaults to <see cref="EngineContext.Current"/> per <c>AssetManager</c> convention.</summary>
        public AssetAudioClipSource(IEngineContext? context = null)
        {
            _context = context;
        }

        private readonly IEngineContext? _context;

        public AudioClipData? Load(string assetKey)
        {
            var path = ResolveSourcePath(assetKey);
            if (path is null)
                return WarnSilent(assetKey, $"no source file under {(_context ?? EngineContext.Current).AssetsPath}/Audio");

            try
            {
                using var stream = File.OpenRead(path);
                return WavPcmReader.Read16Bit(stream);
            }
            catch (Exception exception)
            {
                return WarnSilent(assetKey, $"decode failed ({exception.Message})");
            }
        }

        private string? ResolveSourcePath(string assetKey)
        {
            var context = _context ?? EngineContext.Current;
            if (string.IsNullOrWhiteSpace(assetKey) || string.IsNullOrWhiteSpace(context.AssetsPath))
                return null;

            // Asset keys are content-relative and already carry the Audio/
            // subfolder (AssetManager.GetContentRelativePath: "<subfolder>/<key>"),
            // so the source file is <AssetsPath>/<key>.wav.
            var candidate = Path.Combine(context.AssetsPath, assetKey.Replace('/', Path.DirectorySeparatorChar) + ".wav");
            return File.Exists(candidate) ? candidate : null;
        }

        private static AudioClipData? WarnSilent(string assetKey, string reason)
        {
            Log.Warning(
                $"[Audio] Software backend cannot decode \"{assetKey}\" ({reason}); it will play as silence. " +
                "Use the hardware backend for compressed formats.",
                source: "AssetAudioClipSource",
                category: "audio");
            return null;
        }
    }

    /// <summary>Minimal 16-bit PCM RIFF/WAVE parser (mono or stereo, no compression).</summary>
    public static class WavPcmReader
    {
        public static AudioClipData? Read16Bit(Stream stream)
        {
            using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);

            if (reader.ReadUInt32() != 0x46464952u) // "RIFF"
                return null;
            reader.ReadUInt32(); // riff size
            if (reader.ReadUInt32() != 0x45564157u) // "WAVE"
                return null;

            int channels = 0, sampleRate = 0, bitsPerSample = 0;
            byte[]? data = null;

            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                var chunkId = reader.ReadUInt32();
                var chunkSize = reader.ReadUInt32();
                long next = reader.BaseStream.Position + chunkSize + (chunkSize & 1); // chunks are word-aligned

                if (chunkId == 0x20746D66u) // "fmt "
                {
                    int format = reader.ReadUInt16();
                    channels = reader.ReadUInt16();
                    sampleRate = reader.ReadInt32();
                    reader.ReadInt32(); // byte rate
                    reader.ReadUInt16(); // block align
                    bitsPerSample = reader.ReadUInt16();
                    if (format != 1 || channels is not (1 or 2) || bitsPerSample != 16)
                        return null;
                }
                else if (chunkId == 0x61746164u) // "data"
                {
                    data = reader.ReadBytes((int)chunkSize);
                }

                reader.BaseStream.Seek(next, SeekOrigin.Begin);
            }

            if (data is null || channels == 0 || sampleRate <= 0)
                return null;

            int sampleCount = data.Length / 2;
            var pcm = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                pcm[i] = BitConverter.ToInt16(data, i * 2) / 32768f;

            return new AudioClipData(pcm, channels, sampleRate);
        }
    }

    /// <summary>
    /// The software backend's <see cref="Engine.Core.Runtime.IAudioPlayback"/>
    /// voice. Implements the exact same seam as
    /// <c>SoundEffectPlayback</c>, so <c>AudioSystem</c> drives it identically
    /// (same component-facing contract, existing fakes/tests untouched):
    /// setters write atomic graph parameters, Play/Stop/Dispose enqueue
    /// structural commands. Volume is intentionally not clamped to [0,1] — the
    /// graph mixes in float with headroom and bus gains are applied at the bus
    /// node instead of baked into the voice.
    /// </summary>
    public sealed class SoftwareAudioPlayback : IAudioPlayback
    {
        private readonly AudioGraph _graph;
        private readonly VoiceHandle _voice;

        internal SoftwareAudioPlayback(AudioGraph graph, VoiceHandle voice, AudioClipData clip)
        {
            _graph = graph;
            _voice = voice;
            _voice.Pcm = clip.InterleavedPcm;
            _voice.SourceChannels = Math.Max(1, clip.Channels);
            _voice.SourceSampleRate = clip.SampleRate > 0 ? clip.SampleRate : AudioGraph.SampleRate;
            _voice.RateRatio = (double)_voice.SourceSampleRate / AudioGraph.SampleRate;
        }

        /// <summary>Last value pushed from the update thread (test seam for the spatial-parity contract).</summary>
        public float LatestVolume { get; private set; } = 1f;

        /// <summary>Last pitch pushed from the update thread.</summary>
        public float LatestPitch { get; private set; }

        /// <summary>Last pan pushed from the update thread.</summary>
        public float LatestPan { get; private set; }

        /// <summary>Last bus name routed from <c>AudioSystem.ApplySettings</c>.</summary>
        public string LatestBus { get; private set; } = AudioMixer.MasterBusName;

        public float Volume
        {
            get => _voice.Gain;
            set
            {
                _voice.Gain = value;
                LatestVolume = value;
            }
        }

        public float Pitch
        {
            get => _voice.Pitch;
            set
            {
                _voice.Pitch = value;
                // XNA pitch semantics: -1..1 spans one octave down/up → rate 2^pitch,
                // folded with the source rate into the resampler's phase advance.
                _voice.RateRatio = (double)_voice.SourceSampleRate
                    * Math.Pow(2d, Math.Clamp(value, -1f, 1f))
                    / AudioGraph.SampleRate;
                LatestPitch = value;
            }
        }

        public float Pan
        {
            get => _voice.Pan;
            set
            {
                _voice.Pan = Math.Clamp(value, -1f, 1f);
                LatestPan = _voice.Pan;
            }
        }

        public bool IsLooping
        {
            get => _voice.Looping;
            set => _voice.Looping = value;
        }

        public bool IsPlaying => _voice.Playing && !_voice.Removed;

        public void Play() => _graph.PlayVoice(_voice);

        public void Stop() => _graph.StopVoice(_voice);

        public void Dispose()
        {
            // Belt and braces: mark dead immediately so IsPlaying/stealing see it
            // even before the audio thread drains the Remove command.
            _voice.Removed = true;
            _graph.RemoveVoice(_voice);
        }

        /// <summary>Routes the voice to a mixer bus (called by <c>AudioSystem.ApplySettings</c> in software mode).</summary>
        public void SetBus(string? busName)
        {
            LatestBus = string.IsNullOrWhiteSpace(busName) ? AudioMixer.MasterBusName : busName.Trim();
            _voice.BusNodeIndex = _graph.ResolveBusIndex(LatestBus, createIfMissing: false);
        }

        /// <summary>Preview voices bypass the entire bus/master chain (previews bypass mixing like they bypass spatialization).</summary>
        public bool BypassMixing
        {
            get => _voice.BypassMixing;
            set => _voice.BypassMixing = value;
        }

        /// <summary>ENGINE-INTERNAL: the graph voice this playback drives — the Phase 3b per-voice effect-chain attachment point.</summary>
        internal VoiceHandle Voice => _voice;

        private int _appliedEffectRevision = -1;

        /// <summary>
        /// ENGINE-INTERNAL (Phase 3b): attaches a component's serialized effect
        /// slots as the voice's per-voice chain. Called every frame by
        /// <c>AudioSystem.ApplySettings</c>; rebuilds only when the component's
        /// revision counter changes, and swaps the whole chain atomically so the
        /// audio thread never iterates a mutating list. Unknown slot types are
        /// logged and skipped. (Hardware-backend voices have no per-voice hook —
        /// effect slots are software-mixing-only by design.)
        /// </summary>
        internal void SetEffectSlots(IReadOnlyList<AudioEffectSlot>? slots, int revision)
        {
            if (revision == _appliedEffectRevision)
                return;

            _appliedEffectRevision = revision;
            var built = new List<IAudioEffect>();
            if (slots is not null)
            {
                foreach (var slot in slots)
                {
                    if (slot is null)
                        continue;

                    var effect = AudioEffectFactory.Create(slot, AudioGraph.SampleRate);
                    if (effect is not null)
                        built.Add(effect);
                }
            }

            _voice.ReplaceEffects(built);
        }
    }

    /// <summary>
    /// The software backend's <c>IAudioClipBank</c>: hands out graph voices over
    /// PCM cached once per asset key, and owns the <see cref="AudioOutputThread"/>
    /// that drives the graph to the device. Clip keys stay pinned for the bank's
    /// lifetime via <c>IAssetUser</c> (BF35), exactly like
    /// <c>ContentAudioClipBank</c> pins its live clips.
    /// </summary>
    public sealed class SoftwareAudioClipBank : IAudioClipBank, IAssetUser, IDisposable
    {
        private readonly AudioGraph _graph;
        private readonly IAudioClipSource _source;
        private readonly Dictionary<string, AudioClipData> _clips = new(System.StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loadedKeys = new(System.StringComparer.OrdinalIgnoreCase);
        private AudioOutputThread? _output;
        private bool _disposed;

        /// <summary>The mixing graph (buses, voices) this bank feeds.</summary>
        public AudioGraph Graph => _graph;

        /// <summary>Every playback handed out (test seam; also the Phase 3b attachment path via <c>SoftwareAudioPlayback.Voice</c>).</summary>
        public List<IAudioPlayback> Created { get; } = new();

        /// <summary>
        /// <paramref name="sinkFactory"/> creates the device sink (defaults to
        /// <see cref="DefaultSinkFactory"/>); a throwing factory degrades to a
        /// render-only graph. Tests pass a recording fake and usually
        /// <paramref name="startOutputThread"/> false, driving
        /// <c>AudioGraph.RenderInto</c>/<c>AudioOutputThread.RenderCycle</c>
        /// synchronously for deterministic assertions.
        /// </summary>
        public SoftwareAudioClipBank(
            AudioGraph? graph = null,
            IAudioClipSource? source = null,
            Func<IAudioOutputSink>? sinkFactory = null,
            bool startOutputThread = true)
        {
            _graph = graph ?? new AudioGraph();
            _source = source ?? new AssetAudioClipSource();

            try
            {
                var sink = (sinkFactory ?? DefaultSinkFactory)();
                _output = new AudioOutputThread(_graph, sink);
                if (startOutputThread)
                    _output.Start();
            }
            catch (Exception exception)
            {
                // Devices without audio (or a failed DynamicSoundEffectInstance)
                // degrade to a silent graph; playback must never break the host.
                Log.Warning(
                    $"[Audio] Software audio output could not start ({exception.Message}); mixing continues silently.",
                    source: "SoftwareAudioClipBank",
                    category: "audio");
                _output = null;
            }
        }

        /// <summary>The real device sink (48 kHz stereo DynamicSoundEffectInstance).</summary>
        public static Func<IAudioOutputSink> DefaultSinkFactory =>
            static () => new DynamicSoundEffectOutputSink();

        public IAudioPlayback CreateInstance(string assetKey)
        {
            var clip = GetOrLoadClip(assetKey);
            var voice = _graph.CreateVoice(AudioMixer.MasterBusName);
            _loadedKeys.Add(assetKey);
            var playback = new SoftwareAudioPlayback(_graph, voice, clip);
            Created.Add(playback);
            return playback;
        }

        /// <summary>
        /// Phase 4a: creates a song-format voice over this bank's graph. The
        /// song is rendered per-channel once at creation and played through the
        /// mixing graph (buses, per-channel effect slots) — software-graph
        /// only; hardware-path projects never get song playback (callers log
        /// and skip, like the sidechain precedent). Null when the song has no
        /// patterns.
        /// </summary>
        public SongVoice? CreateSongVoice(SongAsset song) => SongVoice.Create(_graph, song);

        private AudioClipData GetOrLoadClip(string assetKey)
        {
            if (_clips.TryGetValue(assetKey, out var cached))
                return cached;

            AudioClipData clip;
            try
            {
                clip = _source.Load(assetKey) ?? AudioClipData.Silence;
            }
            catch (Exception exception)
            {
                Log.Warning(
                    $"[Audio] Software backend could not load \"{assetKey}\" ({exception.Message}); it will play as silence.",
                    source: "SoftwareAudioClipBank",
                    category: "audio");
                clip = AudioClipData.Silence;
            }

            _clips[assetKey] = clip;
            return clip;
        }

        public IEnumerable<string> EnumerateAssetKeys() => _loadedKeys;

        public void ReleaseLoadedAssets() => _loadedKeys.Clear();

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _output?.Dispose();
            _graph.Dispose();
        }
    }
}
