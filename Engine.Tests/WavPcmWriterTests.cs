using System;
using System.IO;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Xunit;

namespace Engine.Tests;

// ---------------------------------------------------------------------------
// Phase 4a WAV export: the pure-.NET 16-bit PCM writer produces a valid RIFF
// file that the existing WavPcmReader parses back to the same samples.
// ---------------------------------------------------------------------------

public sealed class WavPcmWriterTests
{
    private static byte[] WriteToBytes(float[] pcm, int channels, int sampleRate)
    {
        using var stream = new MemoryStream();
        WavPcmWriter.Write(stream, pcm, channels, sampleRate);
        return stream.ToArray();
    }

    [Fact]
    public void Writer_ProducesValidRiffHeader()
    {
        var pcm = new float[] { 0f, 0f, 0.5f, -0.5f }; // 2 stereo frames
        var bytes = WriteToBytes(pcm, 2, 48000);

        Assert.True(bytes.Length >= 44);
        Assert.Equal(0x52, bytes[0]); // 'R'
        Assert.Equal(0x49, bytes[1]); // 'I'
        Assert.Equal(0x46, bytes[2]); // 'F'
        Assert.Equal(0x46, bytes[3]); // 'F'
        Assert.Equal(0x57, bytes[8]); // 'W'
        Assert.Equal(0x41, bytes[9]); // 'A'
        Assert.Equal(0x56, bytes[10]); // 'V'
        Assert.Equal(0x45, bytes[11]); // 'E'

        // RIFF size = 36 + data bytes.
        uint riffSize = BitConverter.ToUInt32(bytes, 4);
        Assert.Equal((uint)(36 + pcm.Length * 2), riffSize);

        // fmt chunk: PCM (1), 2 channels, 48000 Hz, byte rate, block align, 16 bits.
        Assert.Equal(16, BitConverter.ToInt32(bytes, 16)); // fmt chunk size
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 20)); // PCM
        Assert.Equal(2, BitConverter.ToUInt16(bytes, 22)); // channels
        Assert.Equal(48000, BitConverter.ToInt32(bytes, 24)); // sample rate
        Assert.Equal(48000 * 2 * 2, BitConverter.ToInt32(bytes, 28)); // byte rate
        Assert.Equal(4, BitConverter.ToUInt16(bytes, 32)); // block align
        Assert.Equal(16, BitConverter.ToUInt16(bytes, 34)); // bits per sample

        // data chunk (fmt is exactly 16 bytes, no pad — "data" starts at 36).
        Assert.Equal(0x64, bytes[36]); // 'd'
        Assert.Equal(0x61, bytes[37]); // 'a'
        Assert.Equal(0x74, bytes[38]); // 't'
        Assert.Equal(0x61, bytes[39]); // 'a'
        Assert.Equal(pcm.Length * 2, BitConverter.ToInt32(bytes, 40)); // data size
        Assert.Equal(44 + pcm.Length * 2, bytes.Length);
    }

    [Fact]
    public void Writer_RoundTripsThroughWavPcmReader_Stereo()
    {
        var source = new float[]
        {
            0.5f, -0.25f,
            -1f, 1f,
            0f, 0f,
            0.75f, -0.75f,
        };
        var bytes = WriteToBytes(source, 2, 44100);

        using var stream = new MemoryStream(bytes);
        var clip = WavPcmReader.Read16Bit(stream);

        Assert.NotNull(clip);
        Assert.Equal(2, clip!.Channels);
        Assert.Equal(44100, clip.SampleRate);
        Assert.Equal(source.Length, clip.InterleavedPcm.Length);
        for (int i = 0; i < source.Length; i++)
            Assert.Equal(source[i], clip.InterleavedPcm[i], 3); // 16-bit quantization ≈ 3e-5
    }

    [Fact]
    public void Writer_RoundTripsThroughWavPcmReader_Mono()
    {
        var source = new float[] { 0.1f, -0.9f, 0.4f, -0.4f };
        var bytes = WriteToBytes(source, 1, 48000);

        using var stream = new MemoryStream(bytes);
        var clip = WavPcmReader.Read16Bit(stream);

        Assert.NotNull(clip);
        Assert.Equal(1, clip!.Channels);
        Assert.Equal(48000, clip.SampleRate);
        for (int i = 0; i < source.Length; i++)
            Assert.Equal(source[i], clip.InterleavedPcm[i], 3);
    }

    [Fact]
    public void Writer_ClampsOutOfRangeSamples()
    {
        var source = new float[] { 5f, -5f, 1f, -1f };
        var bytes = WriteToBytes(source, 1, 48000);

        using var stream = new MemoryStream(bytes);
        var clip = WavPcmReader.Read16Bit(stream);

        Assert.NotNull(clip);
        Assert.Equal(32767f / 32768f, clip!.InterleavedPcm[0], 4); // +5 clamped to full scale
        Assert.Equal(-1f, clip.InterleavedPcm[1], 4); // -5 → -32767
    }

    [Fact]
    public void Writer_SongExportProducesAReadableFile()
    {
        var song = new SongAsset
        {
            TempoBpm = 240f, // 0.0625 s/step → 16-step pattern = 1 s
            Channels = { new SongChannel() },
            Patterns = { new SongPattern { LengthSteps = 16, Steps = { "A-4:2 . . . . . . . . . . . . . . ." } } },
        };
        var options = new SongRenderOptions { SampleRate = 48000 };

        var path = Path.Combine(Path.GetTempPath(), $"t2d-songwav-{Guid.NewGuid():N}.wav");
        try
        {
            SongWavExporter.WriteSongWav(song, path, options);

            using var stream = File.OpenRead(path);
            var clip = WavPcmReader.Read16Bit(stream);

            Assert.NotNull(clip);
            Assert.Equal(2, clip!.Channels);
            Assert.Equal(48000, clip.SampleRate);
            Assert.Equal(48000, clip.InterleavedPcm.Length / 2); // 1 s of stereo
            Assert.True(PeakAbs(clip.InterleavedPcm) > 0.05, "exported WAV is silent");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Writer_RejectsInvalidArguments()
    {
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => WavPcmWriter.Write(stream, new float[] { 0f }, 3, 48000));
        Assert.Throws<ArgumentOutOfRangeException>(() => WavPcmWriter.Write(stream, new float[] { 0f }, 1, 0));
        Assert.Throws<ArgumentException>(() => WavPcmWriter.Write(stream, new float[] { 0f, 0f, 0f }, 2, 48000));
    }

    private static double PeakAbs(float[] samples)
    {
        double peak = 0;
        foreach (var s in samples)
            peak = Math.Max(peak, Math.Abs(s));
        return peak;
    }
}
