using System;
using System.Collections.Generic;
using Engine.Core.Utilities;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// The song-format voice type (Phase 4a): plays a <see cref="SongAsset"/>
    /// natively through the software mixing graph. One pre-rendered
    /// <see cref="VoiceHandle"/> per song channel — the channel's PCM is
    /// rendered once at creation by <see cref="SongRenderer"/> (deterministic,
    /// allocation-free synthesis), then each voice runs through the exact same
    /// path as clip voices: per-channel effect slots → linear pan split →
    /// channel volume → the channel's mixer bus (empty/unknown bus falls back
    /// to Master, like <c>AudioMixer.ResolveBusGain</c>).
    /// <para><b>Software-graph only.</b> Song playback needs the bus graph and
    /// per-voice effect chains, so hardware-path-only projects (no
    /// <c>AudioSoftwareMixing</c> opt-in) get no song voice — callers log a
    /// warning and skip, mirroring the sidechain precedent. All channel voices
    /// share one frame count, so looping wraps in sync.</para>
    /// <para>Public playback API (the chiptune tool in 4b drives exactly this):
    /// <see cref="Create"/>, <see cref="Play"/>, <see cref="Pause"/>,
    /// <see cref="Resume"/>, <see cref="Stop"/>, <see cref="IsPlaying"/>,
    /// <see cref="IsLooping"/>, <see cref="Volume"/>, <see cref="Dispose"/>.
    /// Commands are queued on the update thread like
    /// <c>SoftwareAudioPlayback</c>; a song voice consumes up to 16 of the
    /// graph's 64 voice slots.</para>
    /// </summary>
    public sealed class SongVoice : IDisposable
    {
        private readonly AudioGraph _graph;
        private readonly List<VoiceHandle> _voices = new();
        private readonly float[] _channelVolumes;
        private float _masterVolume = 1f;
        private bool _disposed;

        private SongVoice(AudioGraph graph, SongAsset song)
        {
            _graph = graph;
            Song = song;
            _channelVolumes = new float[song.Channels.Count];
        }

        /// <summary>The normalized song this voice plays.</summary>
        public SongAsset Song { get; }

        /// <summary>Channel voices created (0 for an empty song); test/inspection seam.</summary>
        public int ChannelCount => _voices.Count;

        public bool IsPlaying
        {
            get
            {
                foreach (var voice in _voices)
                {
                    if (voice.Playing && !voice.Removed)
                        return true;
                }

                return false;
            }
        }

        /// <summary>Loops the whole arrangement (patterns in order) until stopped.</summary>
        public bool IsLooping
        {
            get => _voices.Count == 0 || _voices[0].Looping;
            set
            {
                foreach (var voice in _voices)
                    voice.Looping = value;
            }
        }

        /// <summary>Master multiplier over every channel's volume (0..4, applied at the next command/quantum).</summary>
        public float Volume
        {
            get => _masterVolume;
            set
            {
                _masterVolume = Math.Clamp(value, 0f, 4f);
                for (int i = 0; i < _voices.Count; i++)
                    _voices[i].Gain = _channelVolumes[i] * _masterVolume;
            }
        }

        /// <summary>
        /// Creates the song's channel voices (silent, not started). Returns null
        /// (with a warning) when the song has no patterns — nothing to play —
        /// or when <paramref name="song"/> is null. Never throws for content
        /// problems: unknown buses fall back to Master, unknown effect types are
        /// logged and skipped, out-of-range fields are clamped.
        /// </summary>
        public static SongVoice? Create(AudioGraph? graph, SongAsset? song)
        {
            if (graph is null || song is null)
                return null;

            song.Normalize();
            if (song.Patterns.Count == 0 || song.TotalSteps == 0)
            {
                Log.Warning(
                    "[Audio] Song has no patterns; nothing to play.",
                    source: "SongVoice",
                    category: "audio");
                return null;
            }

            int sampleRate = AudioGraph.SampleRate;
            var songVoice = new SongVoice(graph, song);
            for (int i = 0; i < song.Channels.Count; i++)
            {
                var channel = song.Channels[i];
                if (channel is null)
                    continue;

                var mono = SongRenderer.RenderChannel(song, i, sampleRate);
                var pcm = new float[mono.Length * 2];
                for (int f = 0; f < mono.Length; f++)
                {
                    pcm[f * 2] = mono[f];
                    pcm[f * 2 + 1] = mono[f];
                }

                var voice = graph.CreateVoice(
                    string.IsNullOrWhiteSpace(channel.Bus) ? AudioMixer.MasterBusName : channel.Bus);

                voice.Pcm = pcm;
                voice.SourceChannels = 2;
                voice.SourceSampleRate = sampleRate;
                voice.RateRatio = 1d;
                voice.Gain = channel.Volume;
                voice.Pan = channel.Pan;

                var effects = new List<IAudioEffect>();
                if (channel.Effects is not null)
                {
                    foreach (var slot in channel.Effects)
                    {
                        if (slot is null)
                            continue;

                        var effect = AudioEffectFactory.Create(slot, sampleRate);
                        if (effect is not null)
                            effects.Add(effect);
                    }
                }

                voice.ReplaceEffects(effects);

                songVoice._channelVolumes[i] = Math.Clamp(channel.Volume, 0f, 2f);
                songVoice._voices.Add(voice);
            }

            return songVoice;
        }

        /// <summary>Starts the song from the beginning (all channels restart in the same drained quantum).</summary>
        public void Play()
        {
            ThrowIfDisposed();
            foreach (var voice in _voices)
                _graph.PlayVoice(voice);
        }

        /// <summary>Stops and rewinds (next <see cref="Play"/> restarts from the head, like SoundEffectInstance.Stop).</summary>
        public void Stop()
        {
            ThrowIfDisposed();
            foreach (var voice in _voices)
                _graph.StopVoice(voice);
        }

        /// <summary>Pauses in place (position kept; silent until <see cref="Resume"/>).</summary>
        public void Pause()
        {
            ThrowIfDisposed();
            foreach (var voice in _voices)
                _graph.PauseVoice(voice);
        }

        /// <summary>Resumes from the paused position.</summary>
        public void Resume()
        {
            ThrowIfDisposed();
            foreach (var voice in _voices)
                _graph.ResumeVoice(voice);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var voice in _voices)
                _graph.RemoveVoice(voice);
            _voices.Clear();
        }

        private void ThrowIfDisposed() =>
            ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
