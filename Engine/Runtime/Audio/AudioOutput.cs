using System;
using System.Threading;
using Microsoft.Xna.Framework.Audio;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// The output side of the software graph. The audio thread renders float
    /// stereo quanta through <see cref="AudioGraph.RenderInto"/> and submits them
    /// here; implementations convert to 16-bit PCM for the device. Fakes in
    /// Engine.Tests record quanta instead of driving a device.
    /// </summary>
    public interface IAudioOutputSink : IDisposable
    {
        int SampleRate { get; }

        int Channels { get; }

        /// <summary>Buffers queued at the device but not yet played; the thread paces rendering against this.</summary>
        int PendingBuffers { get; }

        /// <summary>Submits one interleaved stereo quantum in [-1, 1] floats.</summary>
        void Submit(ReadOnlySpan<float> interleavedStereo);
    }

    /// <summary>
    /// MonoGame-backed sink: a <see cref="DynamicSoundEffectInstance"/> at 48 kHz
    /// stereo, 16-bit, started on construction. Floats are converted to PCM16
    /// and packed little-endian into a plain <c>byte[]</c> submission — no
    /// per-sample callbacks on the device thread. (The installed MonoGame build
    /// only exposes the <c>byte[]</c> SubmitBuffer overloads, so the short[]
    /// overload this sink originally targeted does not exist.)
    /// </summary>
    public sealed class DynamicSoundEffectOutputSink : IAudioOutputSink
    {
        private readonly DynamicSoundEffectInstance _instance;
        private short[] _conversionBuffer = Array.Empty<short>();
        private byte[] _pcmBuffer = Array.Empty<byte>();

        public DynamicSoundEffectOutputSink(int sampleRate = AudioGraph.SampleRate)
        {
            _instance = new DynamicSoundEffectInstance(sampleRate, AudioChannels.Stereo);
            _instance.Play();
        }

        public int SampleRate => AudioGraph.SampleRate;

        public int Channels => AudioGraph.Channels;

        public int PendingBuffers => _instance.PendingBufferCount;

        public void Submit(ReadOnlySpan<float> interleavedStereo)
        {
            if (_conversionBuffer.Length < interleavedStereo.Length)
            {
                _conversionBuffer = new short[interleavedStereo.Length];
                _pcmBuffer = new byte[interleavedStereo.Length * 2];
            }

            for (int i = 0; i < interleavedStereo.Length; i++)
            {
                float sample = Math.Clamp(interleavedStereo[i], -1f, 1f);
                _conversionBuffer[i] = (short)(int)(sample * 32767f);
            }

            // PCM16 little-endian packing for the device's byte-oriented submission.
            for (int i = 0; i < interleavedStereo.Length; i++)
            {
                short value = _conversionBuffer[i];
                _pcmBuffer[i * 2] = (byte)value;
                _pcmBuffer[i * 2 + 1] = (byte)(value >> 8);
            }

            _instance.SubmitBuffer(_pcmBuffer, 0, interleavedStereo.Length * 2);
        }

        public void Dispose() => _instance.Dispose();
    }

    /// <summary>
    /// The software backend's dedicated audio thread. The update thread never
    /// mixes — it only mutates voice/bus parameters (atomic aligned writes) and
    /// enqueues structural commands (see <c>AudioGraph</c>); this thread drains
    /// them and renders every quantum.
    ///
    /// <para>LATENCY/CPU BUDGET:
    /// • Output: 48 kHz stereo 16-bit via <see cref="DynamicSoundEffectInstance"/>.
    /// • Render quantum: <see cref="AudioGraph.FramesPerBuffer"/> = 480 frames = 10 ms.
    /// • Device queue: <see cref="MaxQueuedBuffers"/> = 2 quanta, so the device
    ///   always holds ~10–20 ms of audio; the thread renders a fresh quantum as
    ///   soon as a slot frees. End-to-end added latency ≈ one quantum (≤ ~20 ms),
    ///   which is comparable to the default hardware <c>SoundEffectInstance</c>
    ///   path and acceptable for gameplay SFX/music.
    /// • CPU: worst case per quantum is the full voice budget
    ///   (<see cref="AudioGraph.MaxVoices"/> = 64 voices) × 480 frames of
    ///   linear-interpolation resampling (+ Phase 3b effect chains), i.e. ~30k
    ///   samples of float math per 10 ms — comfortably inside a soft-real-time
    ///   budget on one dedicated thread; exceeding the budget steals the oldest
    ///   non-looping voice instead of growing unbounded.</para>
    /// </summary>
    public sealed class AudioOutputThread : IDisposable
    {
        /// <summary>Device-side quanta to keep queued (~2 × 10 ms of headroom).</summary>
        public const int MaxQueuedBuffers = 2;

        private readonly AudioGraph _graph;
        private readonly IAudioOutputSink _sink;
        private readonly int _framesPerBuffer;
        private float[] _renderBuffer = Array.Empty<float>();
        private Thread? _thread;
        private volatile bool _running;

        public AudioOutputThread(AudioGraph graph, IAudioOutputSink sink, int framesPerBuffer = AudioGraph.FramesPerBuffer)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _framesPerBuffer = Math.Max(1, framesPerBuffer);
        }

        /// <summary>Starts the background render thread.</summary>
        public void Start()
        {
            if (_thread is not null)
                return;

            _running = true;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "Tesseract2D.Audio",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }

        /// <summary>Thread body: keep the device queue topped up, one quantum at a time.</summary>
        private void Run()
        {
            while (_running)
            {
                if (_sink.PendingBuffers >= MaxQueuedBuffers)
                    Thread.Sleep(1);
                else
                    RenderCycle();
            }
        }

        /// <summary>
        /// One drain-render-submit pass. Public so tests (and a starving thread)
        /// can drive the pipeline deterministically without a device or timing.
        /// </summary>
        public void RenderCycle()
        {
            if (_renderBuffer.Length < _framesPerBuffer * AudioGraph.Channels)
                _renderBuffer = new float[_framesPerBuffer * AudioGraph.Channels];

            _graph.RenderInto(_renderBuffer, _framesPerBuffer);
            _sink.Submit(_renderBuffer.AsSpan(0, _framesPerBuffer * AudioGraph.Channels));
        }

        public void Dispose()
        {
            _running = false;
            _thread?.Join(250);
            _thread = null;
            _sink.Dispose();
        }
    }
}
