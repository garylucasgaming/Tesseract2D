using System;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>Chiptune oscillator waveform of a synth channel (Phase 4a).</summary>
    public enum SynthWaveform
    {
        /// <summary>50% duty pulse (the classic NES square).</summary>
        Square,

        /// <summary>Variable-duty pulse (0.01..0.99); the duty ratio is the positive fraction of the cycle.</summary>
        Pulse,

        /// <summary>Triangle wave.</summary>
        Triangle,

        /// <summary>Sawtooth (rising ramp).</summary>
        Saw,

        /// <summary>Deterministic white noise (xorshift32 LFSR, seeded per channel — no allocation, no RNG).</summary>
        Noise,
    }

    /// <summary>Linear ADSR envelope (times in seconds, sustain as a LEVEL held until the gate ends).</summary>
    public sealed class AdsrSettings
    {
        public float AttackSec { get; set; } = 0.01f;
        public float DecaySec { get; set; } = 0.05f;
        public float SustainLevel { get; set; } = 0.7f;
        public float ReleaseSec { get; set; } = 0.1f;

        public void Normalize()
        {
            AttackSec = Math.Clamp(AttackSec, 0f, 10f);
            DecaySec = Math.Clamp(DecaySec, 0f, 10f);
            SustainLevel = Math.Clamp(SustainLevel, 0f, 1f);
            ReleaseSec = Math.Clamp(ReleaseSec, 0f, 10f);
        }
    }

    /// <summary>Pitch vibrato: a sinusoidal pitch offset (depth in semitones) while a note is held. Off when rate or depth is 0.</summary>
    public sealed class VibratoSettings
    {
        public float RateHz { get; set; }
        public float DepthSemitones { get; set; }

        public void Normalize()
        {
            RateHz = Math.Clamp(RateHz, 0f, 20f);
            DepthSemitones = Math.Clamp(DepthSemitones, 0f, 2f);
        }

        public bool IsEnabled => RateHz > 0f && DepthSemitones > 0f;
    }

    /// <summary>
    /// Chiptune arpeggio: while a note is held, the pitch cycles through a
    /// semitone-offset pattern at <see cref="RateHz"/> (classic fast-chord
    /// illusion). <see cref="Intervals"/> is a compact comma-separated string
    /// like "0,4,7" (tracker-style); empty or a single value means off.
    /// </summary>
    public sealed class ArpeggioSettings
    {
        public string Intervals { get; set; } = string.Empty;
        public float RateHz { get; set; } = 16f;

        public void Normalize()
        {
            RateHz = Math.Clamp(RateHz, 0.1f, 100f);
        }

        /// <summary>Parsed offsets (clamped -24..24, at most 16 entries); empty when disabled.</summary>
        public int[] GetIntervalList()
        {
            if (string.IsNullOrWhiteSpace(Intervals))
                return Array.Empty<int>();

            var parts = Intervals.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var list = new int[Math.Min(parts.Length, 16)];
            int count = 0;
            foreach (var part in parts)
            {
                if (count >= list.Length)
                    break;

                if (!int.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out int value))
                    continue;

                list[count++] = Math.Clamp(value, -24, 24);
            }

            if (count < 2)
                return Array.Empty<int>(); // a single offset never cycles — treat as off

            if (count == list.Length)
                return list;

            var result = new int[count];
            Array.Copy(list, result, count);
            return result;
        }
    }

    /// <summary>Envelope stages of a playing note (test seam and debug surface).</summary>
    public enum SynthEnvelopeStage
    {
        Idle,
        Attack,
        Decay,
        Sustain,
        Release,
        Done,
    }

    /// <summary>
    /// One monophonic synth note: oscillator (waveform + duty) × linear ADSR ×
    /// vibrato/arpeggio pitch offsets. Renders exactly one note into a mono
    /// span; the note STARTS at phase 0 and ends (silence) once the release
    /// finishes. Allocation-free per sample — all state is scalar.
    /// <para>Deterministic: the noise waveform uses an xorshift32 state
    /// initialized from <c>noiseSeed</c> (the song renderer derives it from the
    /// channel index), so the same song renders identically every run.</para>
    /// </summary>
    public sealed class SynthNoteEngine
    {
        private readonly SynthWaveform _waveform;
        private readonly float _duty;
        private readonly AdsrSettings _adsr;
        private readonly VibratoSettings _vibrato;
        private readonly ArpeggioSettings _arpeggio;
        private readonly int _sampleRate;
        private readonly uint _noiseSeed;

        private int[]? _arpIntervals;
        private bool _arpEnabled;

        // Per-note state.
        private SynthEnvelopeStage _stage = SynthEnvelopeStage.Idle;
        private double _baseFreq;
        private double _phase;
        private uint _noiseState;
        private float _level;
        private float _stageStep;
        private int _stageRemaining; // exact attack/decay sample countdown
        private float _releaseStep;
        private int _releaseRemaining;
        private double _noteTime;
        private int _gateRemaining;
        public SynthNoteEngine(
            SynthWaveform waveform,
            float duty,
            AdsrSettings adsr,
            VibratoSettings vibrato,
            ArpeggioSettings arpeggio,
            int sampleRate,
            uint noiseSeed)
        {
            _waveform = waveform;
            _duty = Math.Clamp(duty, 0.01f, 0.99f);
            _adsr = adsr ?? new AdsrSettings();
            _vibrato = vibrato ?? new VibratoSettings();
            _arpeggio = arpeggio ?? new ArpeggioSettings();
            _sampleRate = Math.Max(1, sampleRate);
            _noiseSeed = noiseSeed == 0u ? 0x9E3779B9u : noiseSeed;
            _arpIntervals = _arpeggio.GetIntervalList();
            _arpEnabled = _arpIntervals!.Length >= 2;
        }

        /// <summary>Current envelope stage (Idle before the first note, Done after the release finishes).</summary>
        public SynthEnvelopeStage Stage => _stage;

        /// <summary>Current envelope level 0..1 (test seam).</summary>
        public float Level => _stage is SynthEnvelopeStage.Idle or SynthEnvelopeStage.Done ? 0f : _level;

        /// <summary>True while the note can still produce sound (not finished).</summary>
        public bool IsActive => _stage is not (SynthEnvelopeStage.Idle or SynthEnvelopeStage.Done);

        /// <summary>
        /// Starts (or hard-retriggers) a note: <paramref name="midiNote"/> is the
        /// MIDI pitch (69 = A4 = 440 Hz), <paramref name="gateSamples"/> how long
        /// the gate stays open before the release stage begins. Attack/decay
        /// lengths are exact sample countdowns (no float drift at the stage
        /// boundaries).
        /// </summary>
        public void Start(int midiNote, int gateSamples)
        {
            midiNote = Math.Clamp(midiNote, 0, 127);
            _baseFreq = 440d * Math.Pow(2d, (midiNote - 69) / 12d);
            _phase = 0d;
            _noiseState = _noiseSeed;
            _level = 0f;
            _noteTime = 0d;
            _gateRemaining = Math.Max(0, gateSamples);

            int attackSamples = (int)Math.Round((double)_adsr.AttackSec * _sampleRate);
            int decaySamples = (int)Math.Round((double)_adsr.DecaySec * _sampleRate);
            if (attackSamples > 0)
            {
                _stage = SynthEnvelopeStage.Attack;
                _stageRemaining = attackSamples;
                _stageStep = 1f / attackSamples;
            }
            else if (decaySamples > 0)
            {
                _stage = SynthEnvelopeStage.Decay;
                _stageRemaining = decaySamples;
                _stageStep = (1f - _adsr.SustainLevel) / decaySamples;
                _level = 1f;
            }
            else
            {
                _stage = SynthEnvelopeStage.Sustain;
                _level = _adsr.SustainLevel;
            }
        }

        /// <summary>Ends the gate early (tracker "note off"): jumps to the release stage.</summary>
        public void NoteOff()
        {
            if (_stage is SynthEnvelopeStage.Attack or SynthEnvelopeStage.Decay or SynthEnvelopeStage.Sustain)
                EnterRelease();
        }

        /// <summary>Drops all note state back to Idle.</summary>
        public void Reset()
        {
            _stage = SynthEnvelopeStage.Idle;
            _level = 0f;
        }

        /// <summary>
        /// Renders exactly <c>mono.Length</c> samples of this note (zeros once
        /// the note is finished). Called back-to-back per step by the song
        /// renderer; allocation-free.
        /// </summary>
        public void Render(Span<float> mono)
        {
            if (!IsActive)
            {
                mono.Clear();
                return;
            }

            for (int i = 0; i < mono.Length; i++)
            {
                // Pitch: base note frequency × vibrato/arpeggio offsets in semitones.
                double pitchOffset = 0d;
                if (_vibrato.IsEnabled)
                    pitchOffset += _vibrato.DepthSemitones * Math.Sin(2d * Math.PI * _vibrato.RateHz * _noteTime);

                if (_arpEnabled)
                    pitchOffset += _arpIntervals![(int)(_noteTime * _arpeggio.RateHz) % _arpIntervals.Length];

                double freq = _baseFreq * Math.Pow(2d, pitchOffset / 12d);
                _phase += freq / _sampleRate;
                _phase -= Math.Floor(_phase);

                float sample = _waveform switch
                {
                    SynthWaveform.Square => _phase < 0.5d ? 1f : -1f,
                    SynthWaveform.Pulse => _phase < _duty ? 1f : -1f,
                    SynthWaveform.Triangle => (float)(4d * Math.Abs(_phase - 0.5d) - 1d),
                    SynthWaveform.Saw => (float)(2d * _phase - 1d),
                    SynthWaveform.Noise => NextNoise(),
                    _ => 0f,
                };

                AdvanceEnvelope();
                mono[i] = sample * _level;
                _noteTime += 1d / _sampleRate;
            }
        }

        private float NextNoise()
        {
            // xorshift32: deterministic, allocation-free, uniform bit pattern.
            uint x = _noiseState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _noiseState = x;
            return x / 2147483648f - 1f; // map to [-1, 1)
        }

        private void AdvanceEnvelope()
        {
            switch (_stage)
            {
                case SynthEnvelopeStage.Attack:
                    _level += _stageStep;
                    if (--_stageRemaining <= 0)
                    {
                        _level = 1f;
                        int decaySamples = (int)Math.Round((double)_adsr.DecaySec * _sampleRate);
                        if (decaySamples > 0)
                        {
                            _stage = SynthEnvelopeStage.Decay;
                            _stageRemaining = decaySamples;
                            _stageStep = (1f - _adsr.SustainLevel) / decaySamples;
                        }
                        else
                        {
                            _stage = SynthEnvelopeStage.Sustain;
                            _level = _adsr.SustainLevel;
                        }
                    }

                    break;

                case SynthEnvelopeStage.Decay:
                    _level -= _stageStep;
                    if (--_stageRemaining <= 0)
                    {
                        _level = _adsr.SustainLevel;
                        _stage = SynthEnvelopeStage.Sustain;
                    }

                    break;
            }

            if (_stage == SynthEnvelopeStage.Release)
            {
                // Exact sample countdown: a float-accumulated level subtraction
                // can hover above zero forever near the tail.
                if (_releaseRemaining <= 0)
                {
                    _level = 0f;
                    _stage = SynthEnvelopeStage.Done;
                    return;
                }

                _releaseRemaining--;
                _level -= _releaseStep;
                if (_releaseRemaining <= 0 || _level <= 0f)
                {
                    _level = 0f;
                    _stage = SynthEnvelopeStage.Done;
                }

                return;
            }

            // Gate countdown (attack/decay/sustain only).
            if (_gateRemaining > 0 && --_gateRemaining == 0)
                EnterRelease();
        }

        private void EnterRelease()
        {
            int releaseSamples = (int)Math.Round((double)_adsr.ReleaseSec * _sampleRate);
            _releaseRemaining = Math.Max(0, releaseSamples);
            _releaseStep = releaseSamples > 0 ? _level / releaseSamples : _level;
            if (_releaseStep <= 0f && _level > 0f)
                _releaseStep = _level; // degenerate 0-length release: silence next sample
            _stage = SynthEnvelopeStage.Release;
        }
    }

    /// <summary>
    /// Tracker-style note-token parser for pattern step strings: "C-4", "C#4",
    /// "Db4", "C4" (and lowercase); an optional ":N" suffix sets the gate
    /// length in steps ("E-4:2" = an eighth at 2 steps/beat). "." is a rest (no
    /// event — a held note keeps sounding per its own gate countdown) and "="
    /// is an explicit note-off.
    /// </summary>
    public static class SongNoteParser
    {
        private static readonly string[] NoteNames =
        {
            "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B",
        };

        /// <summary>Parses one step token. Returns false for rests ("." and unknown tokens).</summary>
        public static bool TryParseToken(
            string? token,
            out int midiNote,
            out int gateSteps,
            out bool isNoteOff)
        {
            midiNote = 0;
            gateSteps = 1;
            isNoteOff = false;

            if (string.IsNullOrWhiteSpace(token))
                return false;

            token = token.Trim();
            if (token == "." || token == "-")
                return false;

            if (token == "=" || token == "--")
            {
                isNoteOff = true;
                return true;
            }

            // Gate suffix ":N".
            int colon = token.IndexOf(':');
            if (colon >= 0)
            {
                var gatePart = token[(colon + 1)..].Trim();
                if (!int.TryParse(gatePart, System.Globalization.CultureInfo.InvariantCulture, out gateSteps) || gateSteps < 1)
                    gateSteps = 1;

                gateSteps = Math.Clamp(gateSteps, 1, 64);
                token = token[..colon].Trim();
            }

            return TryParsePitch(token, out midiNote);
        }

        /// <summary>Parses a pitch like "C-4", "F#3", "Gb2", "a4" (octave 0..9, C4 = MIDI 60; "-" or "_" may separate note and octave). False when not a note.</summary>
        public static bool TryParsePitch(string? token, out int midiNote)
        {
            midiNote = 0;
            if (string.IsNullOrWhiteSpace(token) || token.Length < 2)
                return false;

            token = token.Trim();
            int index = 0;
            char letter = char.ToUpperInvariant(token[index++]);

            int semitone;
            int flatShift = 0;
            if (index < token.Length && (token[index] == '#' || char.ToLowerInvariant(token[index]) == 'b'))
            {
                if (token[index] == '#')
                    semitone = Array.FindIndex(NoteNames, n => n == letter + "#");
                else
                {
                    semitone = Array.FindIndex(NoteNames, n => n == letter.ToString());
                    flatShift = -1; // flat → the semitone below the natural note
                }

                index++;
            }
            else
            {
                semitone = Array.FindIndex(NoteNames, n => n == letter.ToString());
            }

            if (semitone < 0)
                return false;

            // Optional tracker-style separator between note name and octave ("C-4", "A_3").
            if (index < token.Length && (token[index] == '-' || token[index] == '_'))
                index++;

            if (index >= token.Length ||
                !int.TryParse(token[index..], System.Globalization.CultureInfo.InvariantCulture, out int octave) ||
                octave is < 0 or > 9)
                return false;

            midiNote = Math.Clamp((octave + 1) * 12 + semitone + flatShift, 0, 127);
            return true;
        }
    }
}
