using System;
using Engine.Core.Runtime;
using Engine.Core.Utilities;

namespace Engine.Core.Runtime.Audio
{
    // ---------------------------------------------------------------------------
    // Phase 3b built-in DSP effects. All of them implement the ENGINE-INTERNAL
    // IAudioEffect (never a user contract): Process receives interleaved stereo
    // floats and must be deterministic and allocation-free; Reset drops delay
    // line/envelope state so a stopped voice or restarted graph cannot bleed.
    // Instances are created only through AudioEffectFactory from serialized
    // AudioEffectSlot values; parameters are fixed at construction (a changed
    // mixer asset or component slot list builds fresh instances).
    // ---------------------------------------------------------------------------

    /// <summary>Digital delay ("echo") with feedback: dry + wet loop in one interleaved ring buffer.</summary>
    internal sealed class DelayEffect : IAudioEffect
    {
        private readonly float[] _buffer;   // interleaved stereo delay line (L,R,L,R...)
        private readonly int _delayFrames;  // ring length in frames == delay time
        private readonly float _feedback;
        private readonly float _mix;
        private int _writePos;

        public DelayEffect(float timeMs, float feedback, float mix, int sampleRate)
        {
            timeMs = Math.Clamp(timeMs, 1f, 2000f);
            _feedback = Math.Clamp(feedback, 0f, 0.95f);
            _mix = Math.Clamp(mix, 0f, 1f);
            _delayFrames = Math.Max(1, (int)(timeMs * 0.001f * sampleRate));
            _buffer = new float[_delayFrames * 2];
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            int frames = interleavedStereo.Length / 2;
            for (int frame = 0; frame < frames; frame++)
            {
                int ringIndex = _writePos * 2;
                float delayedL = _buffer[ringIndex];
                float delayedR = _buffer[ringIndex + 1];

                float inputL = interleavedStereo[frame * 2];
                float inputR = interleavedStereo[frame * 2 + 1];

                // Feedback loop feeds the delayed signal back into the line.
                _buffer[ringIndex] = inputL + delayedL * _feedback;
                _buffer[ringIndex + 1] = inputR + delayedR * _feedback;

                interleavedStereo[frame * 2] = inputL * (1f - _mix) + delayedL * _mix;
                interleavedStereo[frame * 2 + 1] = inputR * (1f - _mix) + delayedR * _mix;

                _writePos = _writePos + 1 == _delayFrames ? 0 : _writePos + 1;
            }
        }

        public void Reset()
        {
            Array.Clear(_buffer);
            _writePos = 0;
        }
    }

    internal enum BiquadKind
    {
        LowPass,
        HighPass,
        BandPass,
    }

    /// <summary>
    /// RBJ biquad (direct form I, per-channel state): low-pass, high-pass or
    /// band-pass (constant 0 dB peak gain variant).
    /// </summary>
    internal sealed class BiquadFilterEffect : IAudioEffect
    {
        private readonly float _b0, _b1, _b2, _a1, _a2;
        private float _x1L, _x2L, _y1L, _y2L;
        private float _x1R, _x2R, _y1R, _y2R;

        public BiquadFilterEffect(BiquadKind kind, float cutoffHz, float q, int sampleRate)
        {
            cutoffHz = Math.Clamp(cutoffHz, 20f, 20000f);
            q = Math.Clamp(q, 0.1f, 20f);

            // Never ask the RBJ formulas for a corner at/above Nyquist.
            cutoffHz = MathF.Min(cutoffHz, sampleRate * 0.45f);
            float omega = 2f * MathF.PI * cutoffHz / sampleRate;
            float cos = MathF.Cos(omega);
            float alpha = MathF.Sin(omega) / (2f * q);

            float b0, b1, b2;
            switch (kind)
            {
                case BiquadKind.LowPass:
                    b0 = (1f - cos) / 2f;
                    b1 = 1f - cos;
                    b2 = (1f - cos) / 2f;
                    break;

                case BiquadKind.HighPass:
                    b0 = (1f + cos) / 2f;
                    b1 = -(1f + cos);
                    b2 = (1f + cos) / 2f;
                    break;

                default: // BandPass (constant 0 dB peak gain)
                    b0 = alpha;
                    b1 = 0f;
                    b2 = -alpha;
                    break;
            }

            float a0 = 1f + alpha;
            float a1 = -2f * cos;
            float a2 = 1f - alpha;

            _b0 = b0 / a0;
            _b1 = b1 / a0;
            _b2 = b2 / a0;
            _a1 = a1 / a0;
            _a2 = a2 / a0;
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            int frames = interleavedStereo.Length / 2;
            for (int frame = 0; frame < frames; frame++)
            {
                float xL = interleavedStereo[frame * 2];
                float xR = interleavedStereo[frame * 2 + 1];

                float yL = _b0 * xL + _b1 * _x1L + _b2 * _x2L - _a1 * _y1L - _a2 * _y2L;
                float yR = _b0 * xR + _b1 * _x1R + _b2 * _x2R - _a1 * _y1R - _a2 * _y2R;

                _x2L = _x1L; _x1L = xL; _y2L = _y1L; _y1L = yL;
                _x2R = _x1R; _x1R = xR; _y2R = _y1R; _y1R = yR;

                interleavedStereo[frame * 2] = yL;
                interleavedStereo[frame * 2 + 1] = yR;
            }
        }

        public void Reset()
        {
            _x1L = _x2L = _y1L = _y2L = 0f;
            _x1R = _x2R = _y1R = _y2R = 0f;
        }
    }

    /// <summary>
    /// Modulated-delay chorus: two independent sine-LFO delay lines (right
    /// channel in opposite phase for width), linear-interpolated read, wet/dry
    /// mix. Base delay is a fixed 20 ms.
    /// </summary>
    internal sealed class ChorusEffect : IAudioEffect
    {
        private const float BaseDelayMs = 20f;

        private readonly float[] _buffer;      // interleaved stereo ring
        private readonly int _baseFrames;
        private readonly int _depthFrames;
        private readonly float _rateHz;
        private readonly float _mix;
        private readonly int _bufferFrames;
        private int _writePos;
        private float _phaseL;
        private float _phaseR;

        public ChorusEffect(float rateHz, float depthMs, float mix, int sampleRate)
        {
            _rateHz = Math.Clamp(rateHz, 0.05f, 10f);
            depthMs = Math.Clamp(depthMs, 0f, 10f);
            _mix = Math.Clamp(mix, 0f, 1f);
            _baseFrames = (int)(BaseDelayMs * 0.001f * sampleRate);
            _depthFrames = (int)(depthMs * 0.001f * sampleRate);

            // Room for base + depth + interpolation headroom.
            _bufferFrames = _baseFrames + _depthFrames + 2;
            _buffer = new float[_bufferFrames * 2];
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            float phaseStep = _rateHz / sampleRate;
            int frames = interleavedStereo.Length / 2;

            for (int frame = 0; frame < frames; frame++)
            {
                float modL = _baseFrames + _depthFrames * MathF.Sin(2f * MathF.PI * _phaseL);
                float modR = _baseFrames + _depthFrames * MathF.Sin(2f * MathF.PI * _phaseR);
                _phaseL += phaseStep; if (_phaseL >= 1f) _phaseL -= 1f;
                _phaseR += phaseStep; if (_phaseR >= 1f) _phaseR -= 1f;

                float inputL = interleavedStereo[frame * 2];
                float inputR = interleavedStereo[frame * 2 + 1];

                _buffer[_writePos * 2] = inputL;
                _buffer[_writePos * 2 + 1] = inputR;

                float wetL = ReadFractional(_writePos - modL, 0);
                float wetR = ReadFractional(_writePos - modR, 1);

                interleavedStereo[frame * 2] = inputL * (1f - _mix) + wetL * _mix;
                interleavedStereo[frame * 2 + 1] = inputR * (1f - _mix) + wetR * _mix;

                _writePos = _writePos + 1 == _bufferFrames ? 0 : _writePos + 1;
            }
        }

        private float ReadFractional(float positionFrames, int channel)
        {
            while (positionFrames < 0f)
                positionFrames += _bufferFrames;

            int index0 = (int)positionFrames % _bufferFrames;
            int index1 = index0 + 1 == _bufferFrames ? 0 : index0 + 1;
            float fraction = positionFrames - (float)Math.Floor(positionFrames);

            float sample0 = _buffer[index0 * 2 + channel];
            float sample1 = _buffer[index1 * 2 + channel];
            return sample0 + (sample1 - sample0) * fraction;
        }

        public void Reset()
        {
            Array.Clear(_buffer);
            _writePos = 0;
            _phaseL = 0f;
            _phaseR = 0f;
        }
    }

    /// <summary>Tanh waveshaper distortion, normalized to unity peak at full-scale input.</summary>
    internal sealed class DistortionEffect : IAudioEffect
    {
        private readonly float _drive;
        private readonly float _normalization;
        private readonly float _mix;

        public DistortionEffect(float drive, float mix)
        {
            _drive = Math.Clamp(drive, 1f, 20f);
            _mix = Math.Clamp(mix, 0f, 1f);
            _normalization = MathF.Tanh(_drive); // unity output peak at |input| = 1
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            for (int i = 0; i < interleavedStereo.Length; i++)
            {
                float input = interleavedStereo[i];
                float shaped = MathF.Tanh(input * _drive) / _normalization;
                interleavedStereo[i] = input * (1f - _mix) + shaped * _mix;
            }
        }

        public void Reset()
        {
            // Stateless waveshaper.
        }
    }

    /// <summary>
    /// Peak-envelope compressor: per-frame stereo-peak envelope with
    /// attack/release smoothing, threshold/ratio gain computation, make-up gain
    /// and an optional parallel dry/wet blend (Mix). Doubles as a limiter at
    /// Ratio = 20 with fast attack.
    /// </summary>
    internal sealed class CompressorEffect : IAudioEffect
    {
        private readonly float _thresholdLinear;
        private readonly float _ratio;
        private readonly float _makeupLinear;
        private readonly float _mix;
        private readonly float _attackCoef;  // per-sample one-pole coefficients
        private readonly float _releaseCoef;
        private float _envelope;

        public CompressorEffect(float thresholdDb, float ratio, float attackMs, float releaseMs, float makeupDb, float mix, int sampleRate)
        {
            thresholdDb = Math.Clamp(thresholdDb, -60f, 0f);
            _ratio = Math.Clamp(ratio, 1f, 20f);
            attackMs = Math.Clamp(attackMs, 0.1f, 500f);
            releaseMs = Math.Clamp(releaseMs, 1f, 2000f);
            makeupDb = Math.Clamp(makeupDb, -24f, 24f);
            _mix = Math.Clamp(mix, 0f, 1f);

            _thresholdLinear = MathF.Pow(10f, thresholdDb / 20f);
            _makeupLinear = MathF.Pow(10f, makeupDb / 20f);
            _attackCoef = MathF.Exp(-1f / (attackMs * 0.001f * sampleRate));
            _releaseCoef = MathF.Exp(-1f / (releaseMs * 0.001f * sampleRate));
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            int frames = interleavedStereo.Length / 2;
            float envelope = _envelope;

            for (int frame = 0; frame < frames; frame++)
            {
                float level = Math.Max(
                    Math.Abs(interleavedStereo[frame * 2]),
                    Math.Abs(interleavedStereo[frame * 2 + 1]));

                envelope += (level - envelope) * (level > envelope ? _attackCoef : _releaseCoef);

                float gain = 1f;
                if (envelope > _thresholdLinear && envelope > 1e-9f)
                {
                    // Standard downward compression: over-threshold amount
                    // divided by the ratio, output level mapped back to gain.
                    float over = envelope / _thresholdLinear;
                    float outLevel = _thresholdLinear * MathF.Pow(over, 1f / _ratio);
                    gain = outLevel / envelope;
                }

                gain *= _makeupLinear;

                float dryL = interleavedStereo[frame * 2];
                float dryR = interleavedStereo[frame * 2 + 1];
                interleavedStereo[frame * 2] = dryL * (1f - _mix) + dryL * gain * _mix;
                interleavedStereo[frame * 2 + 1] = dryR * (1f - _mix) + dryR * gain * _mix;
            }

            _envelope = envelope;
        }

        public void Reset() => _envelope = 0f;
    }

    /// <summary>
    /// Freeverb-style Schroeder reverb: 8 parallel damped comb filters followed
    /// by 4 series allpass filters, per channel (right-channel buffers offset
    /// by Freeverb's stereospread for a wide tail). Wet scaling normalizes the
    /// 8-comb parallel sum to roughly unity at Mix = 1.
    /// </summary>
    internal sealed class ReverbEffect : IAudioEffect
    {
        private static readonly int[] CombTunings = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
        private static readonly int[] AllpassTunings = { 556, 441, 341, 225 };
        private const int StereoSpread = 23;

        private readonly float[][][] _combBuffers;   // [channel][comb][samples]
        private readonly float[][][] _allpassBuffers; // [channel][allpass][samples]
        private readonly float _feedback;
        private readonly float _damp1;   // stored: new value weight in the damp filter
        private readonly float _damp2;   // 1 - damp1
        private readonly float _wet;
        private readonly float _dry;
        private readonly float[] _combFilterStore = new float[2];
        private readonly int[][] _combPositions = new int[2][];
        private readonly int[][] _allpassPositions = new int[2][];

        public ReverbEffect(float roomSize, float damp, float mix)
        {
            roomSize = Math.Clamp(roomSize, 0f, 1f);
            damp = Math.Clamp(damp, 0f, 1f);
            float mixClamped = Math.Clamp(mix, 0f, 1f);

            // Freeverb scaling: feedback 0.7..0.98, damp1 = 0.4 * damp.
            _feedback = 0.7f + 0.28f * roomSize;
            _damp1 = 0.4f * damp;
            _damp2 = 1f - _damp1;
            _wet = mixClamped * 0.25f;
            _dry = 1f - mixClamped;

            _combBuffers = new float[2][][];
            _allpassBuffers = new float[2][][];
            _combPositions[0] = new int[CombTunings.Length];
            _combPositions[1] = new int[CombTunings.Length];
            _allpassPositions[0] = new int[AllpassTunings.Length];
            _allpassPositions[1] = new int[AllpassTunings.Length];

            for (int channel = 0; channel < 2; channel++)
            {
                int spread = channel == 1 ? StereoSpread : 0;
                _combBuffers[channel] = new float[CombTunings.Length][];
                for (int i = 0; i < CombTunings.Length; i++)
                    _combBuffers[channel][i] = new float[CombTunings[i] + spread];

                _allpassBuffers[channel] = new float[AllpassTunings.Length][];
                for (int i = 0; i < AllpassTunings.Length; i++)
                    _allpassBuffers[channel][i] = new float[AllpassTunings[i] + spread];
            }
        }

        public void Process(Span<float> interleavedStereo, int sampleRate)
        {
            int frames = interleavedStereo.Length / 2;
            for (int frame = 0; frame < frames; frame++)
            {
                for (int channel = 0; channel < 2; channel++)
                {
                    float input = interleavedStereo[frame * 2 + channel];
                    float output = ProcessChannelBank(channel, input);
                    interleavedStereo[frame * 2 + channel] = input * _dry + output * _wet;
                }
            }
        }

        private float ProcessChannelBank(int channel, float input)
        {
            float combs = 0f;
            var buffers = _combBuffers[channel];
            var positions = _combPositions[channel];
            for (int i = 0; i < buffers.Length; i++)
            {
                var buffer = buffers[i];
                int position = positions[i];
                float output = buffer[position];
                // Damped feedback loop (Freeverb comb).
                _combFilterStore[channel] = (output * _damp2) + (_combFilterStore[channel] * _damp1);
                buffer[position] = input + _combFilterStore[channel] * _feedback;
                positions[i] = position + 1 == buffer.Length ? 0 : position + 1;
                combs += output;
            }

            float allpass = combs;
            var apBuffers = _allpassBuffers[channel];
            var apPositions = _allpassPositions[channel];
            for (int i = 0; i < apBuffers.Length; i++)
            {
                var buffer = apBuffers[i];
                int position = apPositions[i];
                float bufferOut = buffer[position];
                // Freeverb allpass: series diffusion stage (feedback 0.5).
                buffer[position] = allpass + bufferOut * 0.5f;
                apPositions[i] = position + 1 == buffer.Length ? 0 : position + 1;
                allpass = bufferOut - allpass;
            }

            return allpass;
        }

        public void Reset()
        {
            foreach (var channel in _combBuffers)
                foreach (var buffer in channel)
                    Array.Clear(buffer);

            foreach (var channel in _allpassBuffers)
                foreach (var buffer in channel)
                    Array.Clear(buffer);

            _combFilterStore[0] = 0f;
            _combFilterStore[1] = 0f;
            for (int channel = 0; channel < 2; channel++)
            {
                Array.Clear(_combPositions[channel]);
                Array.Clear(_allpassPositions[channel]);
            }
        }
    }

    /// <summary>
    /// Maps a serialized <see cref="AudioEffectSlot"/> to a built-in
    /// <see cref="IAudioEffect"/> instance. Unknown type names return null (the
    /// caller logs and skips the slot); "Limiter" aliases Compressor via
    /// <see cref="AudioEffectSlot.Normalize"/>.
    /// </summary>
    internal static class AudioEffectFactory
    {
        public static IAudioEffect? Create(AudioEffectSlot? slot, int sampleRate)
        {
            if (slot is null)
                return null;

            var normalized = new AudioEffectSlot
            {
                Type = slot.Type,
                Mix = slot.Mix,
                TimeMs = slot.TimeMs,
                Feedback = slot.Feedback,
                RateHz = slot.RateHz,
                DepthMs = slot.DepthMs,
                CutoffHz = slot.CutoffHz,
                Q = slot.Q,
                Drive = slot.Drive,
                RoomSize = slot.RoomSize,
                Damp = slot.Damp,
                ThresholdDb = slot.ThresholdDb,
                Ratio = slot.Ratio,
                AttackMs = slot.AttackMs,
                ReleaseMs = slot.ReleaseMs,
                MakeupDb = slot.MakeupDb,
            };
            normalized.Normalize();

            switch (normalized.Type)
            {
                case "Reverb":
                    return new ReverbEffect(normalized.RoomSize, normalized.Damp, normalized.Mix);

                case "Delay":
                    return new DelayEffect(normalized.TimeMs, normalized.Feedback, normalized.Mix, sampleRate);

                case "LowPass":
                    return new BiquadFilterEffect(BiquadKind.LowPass, normalized.CutoffHz, normalized.Q, sampleRate);

                case "HighPass":
                    return new BiquadFilterEffect(BiquadKind.HighPass, normalized.CutoffHz, normalized.Q, sampleRate);

                case "BandPass":
                    return new BiquadFilterEffect(BiquadKind.BandPass, normalized.CutoffHz, normalized.Q, sampleRate);

                case "Chorus":
                    return new ChorusEffect(normalized.RateHz, normalized.DepthMs, normalized.Mix, sampleRate);

                case "Distortion":
                    return new DistortionEffect(normalized.Drive, normalized.Mix);

                case "Compressor":
                    return new CompressorEffect(
                        normalized.ThresholdDb, normalized.Ratio, normalized.AttackMs,
                        normalized.ReleaseMs, normalized.MakeupDb, normalized.Mix, sampleRate);

                default:
                    Log.Warning(
                        $"[Audio] Unknown effect type '{slot.Type}'; slot skipped.",
                        source: "AudioEffectFactory",
                        category: "audio");
                    return null;
            }
        }
    }
}
