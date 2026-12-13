using System;
using System.IO;
using System.Text;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// Minimal pure-.NET 16-bit PCM RIFF/WAVE writer (Phase 4a song export —
    /// no external dependencies, mirrors <see cref="WavPcmReader"/>): standard
    /// "RIFF"/"WAVE" with a 16-byte "fmt " chunk (PCM, mono or stereo) and a
    /// "data" chunk of little-endian int16 samples (floats clamped to [-1, 1],
    /// scaled to ±32767). Chunks are word-aligned like the reader expects.
    /// </summary>
    public static class WavPcmWriter
    {
        public static void WriteFile(string absoluteFilePath, ReadOnlySpan<float> interleaved, int channels, int sampleRate) =>
            Write(File.Create(absoluteFilePath), interleaved, channels, sampleRate);

        /// <summary>Writes interleaved float PCM (L,R,L,R…) as a 16-bit PCM WAV to <paramref name="stream"/> (the stream is disposed).</summary>
        public static void Write(Stream stream, ReadOnlySpan<float> interleaved, int channels, int sampleRate)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (channels is not (1 or 2))
                throw new ArgumentOutOfRangeException(nameof(channels), "Only mono and stereo WAV output is supported.");
            if (sampleRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (interleaved.Length % channels != 0)
                throw new ArgumentException("Interleaved buffer length must be a multiple of the channel count.", nameof(interleaved));

            int frames = interleaved.Length / channels;
            int dataBytes = frames * channels * 2;

            using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);

            writer.Write(0x46464952u); // "RIFF"
            writer.Write(36 + dataBytes);
            writer.Write(0x45564157u); // "WAVE"

            writer.Write(0x20746D66u); // "fmt "
            writer.Write(16);
            writer.Write((short)1); // PCM
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * channels * 2); // byte rate
            writer.Write((short)(channels * 2)); // block align
            writer.Write((short)16); // bits per sample

            writer.Write(0x61746164u); // "data"
            writer.Write(dataBytes);

            for (int i = 0; i < interleaved.Length; i++)
            {
                float value = Math.Clamp(interleaved[i], -1f, 1f);
                writer.Write((short)MathF.Round(value * 32767f));
            }

            writer.Flush();
        }
    }
}
