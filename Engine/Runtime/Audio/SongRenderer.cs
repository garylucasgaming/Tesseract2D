using System;
using System.Collections.Generic;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>Options for offline song rendering (<see cref="SongRenderer"/>).</summary>
    public sealed record SongRenderOptions
    {
        /// <summary>Output sample rate (the software graph is fixed at 48 kHz; export may pick another).</summary>
        public int SampleRate { get; init; } = AudioGraph.SampleRate;

        /// <summary>Render a single channel (stereo, pan/vol/effects applied) instead of the full mixdown. Null = all channels.</summary>
        public int? ChannelIndex { get; init; }

        /// <summary>Repeat the whole arrangement this many times in the output (1 = one pass).</summary>
        public int LoopCount { get; init; } = 1;
    }

    /// <summary>
    /// Offline chiptune renderer (Phase 4a): walks a <see cref="SongAsset"/>'s
    /// patterns step by step and renders each monophonic channel through
    /// <see cref="SynthNoteEngine"/>. Used by <see cref="SongVoice"/> to build
    /// per-channel graph PCM at play time and by <see cref="SongWavExporter"/>
    /// for .wav export — one implementation, so exported audio matches playback.
    /// <para>Mixdown semantics mirror the graph: channel effects run on the
    /// stereo signal pre-pan/pre-volume, then the XNA linear pan split and the
    /// channel volume are applied (no bus graph offline — bus gain/mute/solo
    /// are live mixer state, not song data).</para>
    /// </summary>
    public static class SongRenderer
    {
        /// <summary>Renders one channel of the song to mono PCM (no pan/volume/effects).</summary>
        public static float[] RenderChannel(SongAsset song, int channelIndex, int sampleRate)
        {
            ArgumentNullException.ThrowIfNull(song);
            if (sampleRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(sampleRate));

            song.Normalize();
            channelIndex = Math.Clamp(channelIndex, 0, song.Channels.Count - 1);
            var channel = song.Channels[channelIndex] ?? new SongChannel();

            int totalSteps = Math.Max(1, song.TotalSteps);
            long totalSamples = (long)Math.Ceiling(totalSteps * song.StepDurationSec * sampleRate);
            if (totalSamples > int.MaxValue)
                throw new InvalidOperationException("Song is too long to render in one buffer.");

            var output = new float[totalSamples];
            var engine = new SynthNoteEngine(
                channel.GetWaveform(),
                channel.Duty,
                channel.Adsr,
                channel.Vibrato,
                channel.Arpeggio,
                sampleRate,
                SynthNoise.SeedForChannel(channelIndex));

            var tokens = BuildStepTokens(song, channelIndex, totalSteps);
            int stepSamples = Math.Max(1, (int)Math.Round(song.StepDurationSec * sampleRate));
            var scratch = new float[stepSamples];

            int rendered = 0;
            for (int step = 0; step < totalSteps && rendered < output.Length; step++)
            {
                var token = tokens[step];
                if (token.HasNote)
                    engine.Start(token.MidiNote, token.GateSteps * stepSamples);
                else if (token.IsNoteOff)
                    engine.NoteOff();

                int count = Math.Min(scratch.Length, output.Length - rendered);
                engine.Render(scratch.AsSpan(0, count));
                scratch.AsSpan(0, count).CopyTo(output.AsSpan(rendered));
                rendered += count;
            }

            return output;
        }

        /// <summary>Renders the song (or a single channel) to interleaved stereo PCM with pan/volume/effects applied.</summary>
        public static float[] RenderSong(SongAsset song, SongRenderOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(song);
            options ??= new SongRenderOptions();
            int sampleRate = Math.Clamp(options.SampleRate, 8000, 192000);
            int loopCount = Math.Clamp(options.LoopCount, 1, 100);

            song.Normalize();

            long framesPerPass = (long)Math.Ceiling(Math.Max(1, song.TotalSteps) * song.StepDurationSec * sampleRate);
            long totalFrames = framesPerPass * loopCount;
            if (totalFrames > int.MaxValue / 2)
                throw new InvalidOperationException("Song is too long to render in one buffer.");

            var output = new float[totalFrames * 2];

            if (options.ChannelIndex is int single)
            {
                MixChannelInto(song, Math.Clamp(single, 0, song.Channels.Count - 1), sampleRate, loopCount, output);
                return output;
            }

            for (int i = 0; i < song.Channels.Count; i++)
                MixChannelInto(song, i, sampleRate, loopCount, output);

            return output;
        }

        private static void MixChannelInto(SongAsset song, int channelIndex, int sampleRate, int loopCount, float[] output)
        {
            var channel = song.Channels[channelIndex];
            if (channel is null)
                return;

            var mono = RenderChannel(song, channelIndex, sampleRate);
            int frames = mono.Length;

            // Upmix to stereo, run the channel's effect chain (pre-gain/pre-pan,
            // same order as graph voices), then apply the XNA linear pan split
            // and the channel volume while accumulating into the mixdown.
            var stereo = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                stereo[f * 2] = mono[f];
                stereo[f * 2 + 1] = mono[f];
            }

            if (channel.Effects is not null)
            {
                foreach (var slot in channel.Effects)
                {
                    if (slot is null)
                        continue;

                    var effect = AudioEffectFactory.Create(slot, sampleRate);
                    if (effect is not null)
                    {
                        effect.Process(stereo, sampleRate);
                        effect.Reset();
                    }
                }
            }

            float pan = Math.Clamp(channel.Pan, -1f, 1f);
            float gain = Math.Clamp(channel.Volume, 0f, 2f);
            float leftGain = pan <= 0f ? gain : gain * (1f - pan);
            float rightGain = pan >= 0f ? gain : gain * (1f + pan);

            int totalFrames = output.Length / 2;
            for (int loop = 0; loop < loopCount; loop++)
            {
                int startFrame = loop * frames;
                for (int f = 0; f < frames && startFrame + f < totalFrames; f++)
                {
                    output[(startFrame + f) * 2] += stereo[f * 2] * leftGain;
                    output[(startFrame + f) * 2 + 1] += stereo[f * 2 + 1] * rightGain;
                }
            }
        }

        private readonly record struct StepToken(bool HasNote, bool IsNoteOff, int MidiNote, int GateSteps);

        /// <summary>Parses the per-step tokens for one channel across the whole arrangement (rests for missing/invalid tokens).</summary>
        private static StepToken[] BuildStepTokens(SongAsset song, int channelIndex, int totalSteps)
        {
            var tokens = new StepToken[totalSteps];
            int cursor = 0;
            foreach (var pattern in song.Patterns)
            {
                if (pattern is null)
                    continue;

                var steps = pattern.Steps;
                var channelSteps = channelIndex < steps.Count ? steps[channelIndex] : null;
                var parts = string.IsNullOrWhiteSpace(channelSteps)
                    ? Array.Empty<string>()
                    : channelSteps.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                for (int step = 0; step < pattern.LengthSteps && cursor < totalSteps; step++, cursor++)
                {
                    if (step >= parts.Length)
                        continue;

                    if (!SongNoteParser.TryParseToken(parts[step], out int midi, out int gate, out bool noteOff))
                        continue;

                    if (noteOff)
                        tokens[cursor] = new StepToken { IsNoteOff = true };
                    else
                        tokens[cursor] = new StepToken { HasNote = true, MidiNote = midi, GateSteps = gate };
                }
            }

            return tokens;
        }
    }

    /// <summary>Deterministic per-channel noise seeds (the same song always renders identically).</summary>
    public static class SynthNoise
    {
        public static uint SeedForChannel(int channelIndex) =>
            0x9E3779B9u ^ (uint)(channelIndex + 1) * 0x85EBCA6Bu;
    }

    /// <summary>
    /// Convenience: offline-render a song (or one channel) straight to a
    /// 16-bit PCM .wav file (Phase 4a export; the chiptune tool calls this
    /// through backend commands in 4b).
    /// </summary>
    public static class SongWavExporter
    {
        public static void WriteSongWav(SongAsset song, string absoluteFilePath, SongRenderOptions? options = null) =>
            WavPcmWriter.WriteFile(
                absoluteFilePath,
                SongRenderer.RenderSong(song, options),
                channels: 2,
                sampleRate: (options ?? new SongRenderOptions()).SampleRate);
    }
}
