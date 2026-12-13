using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Serialization;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

// ---------------------------------------------------------------------------
// Fakes
// ---------------------------------------------------------------------------

/// <summary>In-memory clip source: deterministic PCM without a device or content pipeline.</summary>
internal sealed class StaticClipSource : IAudioClipSource
{
    private readonly Dictionary<string, AudioClipData> _clips = new(StringComparer.OrdinalIgnoreCase);

    public StaticClipSource Add(string key, AudioClipData clip)
    {
        _clips[key] = clip;
        return this;
    }

    public AudioClipData? Load(string assetKey) => _clips.TryGetValue(assetKey, out var clip) ? clip : null;

    public static AudioClipData Constant(float value, int frames = 48000, int channels = 1, int sampleRate = 48000)
    {
        var pcm = new float[frames * channels];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = value;
        return new AudioClipData(pcm, channels, sampleRate);
    }

    public static AudioClipData AlternatingChannels(float left, float right, int frames = 48000, int sampleRate = 48000)
    {
        var pcm = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            pcm[i * 2] = left;
            pcm[i * 2 + 1] = right;
        }

        return new AudioClipData(pcm, 2, sampleRate);
    }

    /// <summary>Single 1.0 sample at <paramref name="impulseFrame"/>, silence elsewhere (mono).</summary>
    public static AudioClipData Impulse(int impulseFrame = 100, int frames = 48000, int sampleRate = 48000)
    {
        var pcm = new float[frames];
        pcm[impulseFrame] = 1f;
        return new AudioClipData(pcm, 1, sampleRate);
    }
}

/// <summary>Records every submitted quantum instead of driving a device.</summary>
internal sealed class RecordingOutputSink : IAudioOutputSink
{
    public List<float[]> Buffers { get; } = new();
    public int PendingQueued { get; set; }
    public bool Disposed { get; private set; }

    public int SampleRate => AudioGraph.SampleRate;
    public int Channels => AudioGraph.Channels;
    public int PendingBuffers => PendingQueued;

    public void Submit(ReadOnlySpan<float> interleavedStereo) => Buffers.Add(interleavedStereo.ToArray());

    public void Dispose() => Disposed = true;
}

/// <summary>Internal <c>IAudioEffect</c> fake (Engine.Core exposes internals to Engine.Tests).</summary>
internal sealed class GainEffect : IAudioEffect
{
    public float Factor { get; set; } = 0.5f;
    public int ResetCount { get; private set; }

    public void Process(Span<float> interleavedStereo, int sampleRate)
    {
        for (int i = 0; i < interleavedStereo.Length; i++)
            interleavedStereo[i] *= Factor;
    }

    public void Reset() => ResetCount++;
}

// ---------------------------------------------------------------------------
// Graph render surface
// ---------------------------------------------------------------------------

public sealed class AudioGraphTests
{
    private static void AssertFrames(float[] buffer, int frameCount, float expectedLeft, float expectedRight, string because)
    {
        for (int frame = 0; frame < frameCount; frame++)
        {
            Assert.True(Math.Abs(buffer[frame * 2] - expectedLeft) < 1e-4f,
                $"{because}: L frame {frame} was {buffer[frame * 2]}, expected {expectedLeft}");
            Assert.True(Math.Abs(buffer[frame * 2 + 1] - expectedRight) < 1e-4f,
                $"{because}: R frame {frame} was {buffer[frame * 2 + 1]}, expected {expectedRight}");
        }
    }

    /// <summary>Creates a voice over pre-built PCM and starts it (graph-level test path).</summary>
    private static VoiceHandle AddPlayingVoice(
        AudioGraph graph,
        AudioClipData clip,
        float gain = 1f,
        float pan = 0f,
        float pitch = 0f,
        string bus = AudioMixer.MasterBusName)
    {
        var voice = graph.CreateVoice(bus);
        voice.Pcm = clip.InterleavedPcm;
        voice.SourceChannels = clip.Channels;
        voice.SourceSampleRate = clip.SampleRate;
        voice.Gain = gain;
        voice.Pan = pan;
        voice.RateRatio = clip.SampleRate * Math.Pow(2d, pitch) / AudioGraph.SampleRate;
        graph.PlayVoice(voice);
        return voice;
    }

    [Fact]
    public void VoiceRendersAtVoiceGainInBothChannels()
    {
        var graph = new AudioGraph();
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f);

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "centered voice at gain 0.5");
    }

    [Fact]
    public void PanSplitsLinearlyWithUnityCenter()
    {
        var graph = new AudioGraph();

        AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f, pan: 0.5f);
        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        // Linear split: L = gain * (1 - pan), R = gain (pan >= 0 keeps R at full).
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.25f, 0.5f, "pan +0.5");

        graph = new AudioGraph();
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f, pan: -1f);
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0f, "pan -1 (hard left)");
    }

    [Fact]
    public void MultipleVoicesOnABusSumThenApplyBusGain()
    {
        var graph = new AudioGraph();
        // Create the bus node first (mirrors Update's sync-before-voices order).
        graph.SetBusGain("Music", 1f);
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 2f, 2f, "two unity voices summed at unity bus");

        graph.SetBusGain("Music", 0.25f);
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "bus gain 0.25 applied after the sum");
    }

    [Fact]
    public void BusGainsFollowResolveBusGainMuteSoloSemantics()
    {
        // Mirrors AudioSystem.SyncSoftwareBusGains: the update thread evaluates
        // AudioMixer.ResolveBusGain per bus and pushes the result into the graph.
        var mixer = new AudioMixer(new List<AudioBus>
        {
            new("Music") { Gain = 0.5f, Mute = true },
            new("Sfx"),
        });

        var graph = new AudioGraph();
        void Sync()
        {
            foreach (var bus in mixer.Buses)
                graph.SetBusGain(bus.Name, mixer.ResolveBusGain(bus.Name));
        }

        // Sync first so the bus nodes exist before voices route to them.
        Sync();
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Sfx");

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "muted Music collapses to 0, Sfx stays audible");

        mixer.Buses[2].Solo = true;
        Sync();
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "solo Sfx silences Music; Sfx stays audible at unity");

        // Master.Mute is absolute — it silences the whole output even in solo mode.
        mixer.Buses[0].Mute = true;
        Sync();
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0f, 0f, "Master.Mute silences everything");
    }

    [Fact]
    public void MasterMuteSilencesMixButPreviewBypassesIt()
    {
        var graph = new AudioGraph();
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f);
        var preview = AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f);
        preview.BypassMixing = true;

        graph.SetBusGain(AudioMixer.MasterBusName, 0f);

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // Previews sum straight to the output after the whole bus/master chain.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "preview bypasses muted master");
    }

    [Fact]
    public void UnknownBusNameRoutesToMasterLikeTheHardwareFallback()
    {
        var graph = new AudioGraph();
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "TypoBus");

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "unknown bus falls back to Master behavior");
    }

    [Fact]
    public void PitchShiftsTheResamplerRate()
    {
        // Impulse at source frame 100: at ratio 1 it surfaces at output frame 100,
        // at ratio 2 (pitch +1) at frame 50, at ratio 0.5 (pitch -1) at frame 200.
        var clip = StaticClipSource.Impulse();

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];

        var plain = new AudioGraph();
        AddPlayingVoice(plain, clip);
        plain.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        Assert.Equal(1f, buffer[100 * 2]);
        Assert.Equal(0f, buffer[99 * 2]);

        var fast = new AudioGraph();
        AddPlayingVoice(fast, clip, pitch: 1f);
        fast.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        Assert.Equal(1f, buffer[50 * 2]);
        Assert.Equal(0f, buffer[49 * 2]);

        var slow = new AudioGraph();
        AddPlayingVoice(slow, clip, pitch: -1f);
        slow.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        Assert.Equal(1f, buffer[200 * 2]);
        // The linear interpolator ramps into the impulse: frame 199 reads pos 99.5.
        Assert.Equal(0.5f, buffer[199 * 2]);
    }

    [Fact]
    public void NonLoopingVoiceFinishesAndLoopingVoiceKeepsPlaying()
    {
        var graph = new AudioGraph();
        var voice = AddPlayingVoice(graph, StaticClipSource.Constant(0.5f, frames: 48000));

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        for (int chunk = 0; chunk < 102; chunk++) // 48960 frames > 48000
            graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        Assert.False(voice.Playing, "non-looping voice must finish at the clip end");
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0f, 0f, "finished voice stays silent");

        var loopingGraph = new AudioGraph();
        var looping = AddPlayingVoice(loopingGraph, StaticClipSource.Constant(0.5f, frames: 48000));
        looping.Looping = true;

        for (int chunk = 0; chunk < 110; chunk++)
            loopingGraph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        Assert.True(looping.Playing, "looping voice keeps playing past the clip end");
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "looped DC stays at voice gain");
    }

    [Fact]
    public void StereoClipKeepsChannelSeparation()
    {
        var graph = new AudioGraph();
        AddPlayingVoice(graph, StaticClipSource.AlternatingChannels(left: 1f, right: 0.5f));

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 0.5f, "stereo source channels preserved");
    }

    [Fact]
    public void VoiceBudgetStealsTheOldestNonLoopingVoice()
    {
        var graph = new AudioGraph(maxVoices: 2);
        var oldest = AddPlayingVoice(graph, StaticClipSource.Constant(1f), pan: -1f);
        var second = AddPlayingVoice(graph, StaticClipSource.Constant(1f), pan: 1f);
        var third = AddPlayingVoice(graph, StaticClipSource.Constant(1f)); // center, triggers the steal

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer); // drains the queued plays; the steal happens here

        Assert.True(oldest.Removed, "oldest non-looping voice is stolen when the budget is full");
        Assert.False(second.Removed);
        Assert.False(third.Removed);

        // Stolen (hard-left) voice is gone; hard-right voice and the centered one remain.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 2f, "voice stealing keeps the two newest voices");
    }

    [Fact]
    public void PerVoiceEffectChainRunsBeforeGainAndResetsOnRemove()
    {
        var graph = new AudioGraph();
        var voice = AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 1f);
        var effect = new GainEffect { Factor = 0.5f };
        voice.Effects.Add(effect);

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "per-voice effect halved the signal pre-gain");

        graph.RemoveVoice(voice);
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        Assert.Equal(1, effect.ResetCount);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0f, 0f, "removed voice is silent");
    }

    [Fact]
    public void BusInsertRunsPreGain()
    {
        var graph = new AudioGraph();
        // Create + gain the bus before routing voices (sync-before-voices order).
        graph.SetBusGain("Music", 0.5f);
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        graph.GetBusNode("Music").Inserts.Add(new GainEffect { Factor = 0.5f });

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // Insert halves the bus signal, then the 0.5 bus gain applies: 1 * 0.5 * 0.5.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.25f, 0.25f, "bus insert runs pre-gain");
    }

    [Fact]
    public void RenderIntoRejectsATooSmallDestination()
    {
        var graph = new AudioGraph();
        Assert.Throws<ArgumentException>(() => graph.RenderInto(new float[4], AudioGraph.FramesPerBuffer));
    }

    [Fact]
    public void RenderCycleDrainsCommandsRendersAndSubmits()
    {
        var graph = new AudioGraph();
        var sink = new RecordingOutputSink();
        var source = new StaticClipSource().Add("Audio/const", StaticClipSource.Constant(1f));
        using var bank = new SoftwareAudioClipBank(graph, source, () => sink, startOutputThread: false);

        var playback = Assert.IsType<SoftwareAudioPlayback>(bank.CreateInstance("Audio/const"));
        playback.Volume = 0.75f;
        playback.Play();

        using var thread = new AudioOutputThread(graph, sink, framesPerBuffer: AudioGraph.FramesPerBuffer);
        thread.RenderCycle();

        var submitted = Assert.Single(sink.Buffers);
        Assert.Equal(AudioGraph.FramesPerBuffer * 2, submitted.Length);
        AssertFrames(submitted, AudioGraph.FramesPerBuffer, 0.75f, 0.75f, "one render cycle produced one quantum");

        // The thread keeps MaxQueuedBuffers device-side; the fake sink reports pending.
        sink.PendingQueued = AudioOutputThread.MaxQueuedBuffers;
        Assert.Equal(AudioOutputThread.MaxQueuedBuffers, sink.PendingBuffers);
    }
}

// ---------------------------------------------------------------------------
// Backend selection + component-facing contract
// ---------------------------------------------------------------------------

public sealed class SoftwareBackendSelectionTests
{
    private static (GameScene Scene, EngineContext Context, SessionGlobals Session) SceneInPlay(
        FakeAudioClipBank? bank = null)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);
        if (bank is not null)
            scene.Systems.audioSystem.Bank = bank;
        return (scene, context, session);
    }

    private static AudioComponent AddAudio(GameObject entity, string soundPath = "beep", bool playOnStart = true)
    {
        var component = entity.AddComponent<AudioComponent>();
        component.SoundPath = soundPath;
        component.PlayOnStart = playOnStart;
        return component;
    }

    private static GameObject AddListener(GameScene scene, float x = 0f, float y = 0f)
    {
        var entity = scene.Spawn("Listener", x, y);
        entity.AddComponent<AudioListenerComponent>();
        return entity;
    }

    /// <summary>Scene with the software backend selected and fully deterministic seams (fake source + recording sink, no live thread).</summary>
    private static (GameScene Scene, EngineContext Context) SceneInSoftware(StaticClipSource? source = null)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);
        context.CurrentProjectManifest = new ProjectManifest { AudioSoftwareMixing = true };
        scene.Systems.audioSystem.SoftwareClipSource =
            source ?? new StaticClipSource().Add("Audio/beep", StaticClipSource.Constant(1f));
        scene.Systems.audioSystem.SoftwareSinkFactory = () => new RecordingOutputSink();
        return (scene, context);
    }

    [Fact]
    public void ManifestFlagOffKeepsTheHardwareBank()
    {
        var (scene, context, _) = SceneInPlay();
        context.CurrentProjectManifest = new ProjectManifest(); // AudioSoftwareMixing defaults false

        scene.Update(0.016f, playModeActive: true);

        Assert.IsType<ContentAudioClipBank>(scene.Systems.audioSystem.Bank);
    }

    [Fact]
    public void ManifestFlagOnSelectsTheSoftwareGraphBank()
    {
        var (scene, _) = SceneInSoftware();

        scene.Update(0.016f, playModeActive: true);

        Assert.IsType<SoftwareAudioClipBank>(scene.Systems.audioSystem.Bank);
    }

    [Fact]
    public void ExternalBankWinsOverTheSoftwareFlag()
    {
        var (scene, context, _) = SceneInPlay(new FakeAudioClipBank());
        context.CurrentProjectManifest = new ProjectManifest { AudioSoftwareMixing = true };

        scene.Update(0.016f, playModeActive: true);

        Assert.IsType<FakeAudioClipBank>(scene.Systems.audioSystem.Bank);
    }

    [Fact]
    public void SoftwareBackendScenePlaysTheClipThroughTheGraph()
    {
        var (scene, _) = SceneInSoftware();

        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.5f;

        scene.Update(0.016f, playModeActive: true);

        var bank = Assert.IsType<SoftwareAudioClipBank>(scene.Systems.audioSystem.Bank);
        var playback = Assert.IsType<SoftwareAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.5f, playback.LatestVolume); // component volume; bus gain stays at the bus node
        Assert.Equal(0f, playback.LatestPan);

        // Drive one quantum: PlayOnStart queued a Play, the graph renders at 0.5.
        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        bank.Graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        for (int frame = 0; frame < AudioGraph.FramesPerBuffer; frame++)
        {
            Assert.True(Math.Abs(buffer[frame * 2] - 0.5f) < 1e-4f, $"L frame {frame} was {buffer[frame * 2]}");
            Assert.True(Math.Abs(buffer[frame * 2 + 1] - 0.5f) < 1e-4f, $"R frame {frame} was {buffer[frame * 2 + 1]}");
        }
    }

    [Fact]
    public void SoftwareBackendPushesTheSameSpatialValuesAsTheHardwareBackend()
    {
        // Hardware reference (existing Phase 1 math, FakeAudioPlayback values).
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        var emitter = scene.Spawn("Music", 500f, 0f);
        var component = AddAudio(emitter);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;
        component.RolloffExponent = 2f;
        component.Pitch = 0.25f;
        scene.Update(0.016f, playModeActive: true);
        var hardware = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));

        // Software backend: identical component setup, same ApplySpatial code path.
        var (swScene, _) = SceneInSoftware();
        AddListener(swScene);
        var swEmitter = swScene.Spawn("Music", 500f, 0f);
        var swComponent = AddAudio(swEmitter);
        swComponent.SpatialEnabled = true;
        swComponent.Volume = 0.8f;
        swComponent.RolloffExponent = 2f;
        swComponent.Pitch = 0.25f;
        swScene.Update(0.016f, playModeActive: true);

        var swBank = Assert.IsType<SoftwareAudioClipBank>(swScene.Systems.audioSystem.Bank);
        var software = Assert.IsType<SoftwareAudioPlayback>(Assert.Single(swBank.Created));

        Assert.Equal(hardware.Pan, software.LatestPan);
        Assert.Equal(hardware.Volume, software.LatestVolume);
        Assert.Equal(hardware.Pitch, software.LatestPitch);
        Assert.Equal(0.5f, software.LatestPan); // offset.X / MaxDistance
        Assert.Equal(0.2f, software.LatestVolume); // 0.8 * (1 - 0.5)^2, no bus bake
        Assert.Equal(0.25f, software.LatestPitch);
    }

    [Fact]
    public void SoftwareBackendPreviewBypassesMixing()
    {
        var (scene, _) = SceneInSoftware();
        scene.Systems.audioSystem.Mixer = new AudioMixer(new List<AudioBus> { new("Master") { Mute = true } });

        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.8f;

        scene.Systems.audioSystem.RequestPreview(component);

        var bank = Assert.IsType<SoftwareAudioClipBank>(scene.Systems.audioSystem.Bank);
        var playback = Assert.IsType<SoftwareAudioPlayback>(Assert.Single(bank.Created));

        Assert.True(playback.BypassMixing, "previews bypass bus/master mixing like they bypass spatialization");
        Assert.Equal(0.8f, playback.LatestVolume); // unmixed: no bus bake, no mute collapse
        Assert.Equal(0f, playback.LatestPan);

        // Even with a muted Master the preview quantum is audible.
        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        bank.Graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        Assert.True(Math.Abs(buffer[0] - 0.8f) < 1e-4f, $"preview survived muted master: {buffer[0]}");
    }
}

// ---------------------------------------------------------------------------
// WAV source decoding
// ---------------------------------------------------------------------------

public sealed class WavPcmReaderTests
{
    private static byte[] BuildWav(short[] samples, int channels, int sampleRate)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        int dataBytes = samples.Length * 2;

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples)
            writer.Write(sample);
        writer.Flush();

        return stream.ToArray();
    }

    [Fact]
    public void Parses16BitMonoWav()
    {
        var wav = BuildWav(new short[] { 0, 16384, 32767, -32768 }, channels: 1, sampleRate: 48000);

        var clip = WavPcmReader.Read16Bit(new MemoryStream(wav));

        Assert.NotNull(clip);
        Assert.Equal(1, clip!.Channels);
        Assert.Equal(48000, clip.SampleRate);
        Assert.Equal(4, clip.InterleavedPcm.Length);
        Assert.Equal(0f, clip.InterleavedPcm[0]);
        Assert.Equal(0.5f, clip.InterleavedPcm[1]);
        Assert.Equal(32767f / 32768f, clip.InterleavedPcm[2]);
        Assert.Equal(-1f, clip.InterleavedPcm[3]);
    }

    [Fact]
    public void RejectsNonRiffJunk()
    {
        Assert.Null(WavPcmReader.Read16Bit(new MemoryStream(new byte[] { 1, 2, 3, 4 })));
    }
}

// ---------------------------------------------------------------------------
// Phase 3b: built-in DSP effects, mixer-asset effect slots, bus sends and
// sidechain. Effect unit tests use the internal instances directly; graph tests
// exercise the attachment + render paths (inserts, sends, sidechain ducking).
// ---------------------------------------------------------------------------

public sealed class AudioEffectsPhase3bTests
{
    private const int Rate = AudioGraph.SampleRate;

    // --- Built-in effect units ---------------------------------------------

    [Fact]
    public void DelayImpulseEchoesAtDelayTimeAndResetClearsState()
    {
        var delay = new DelayEffect(timeMs: 20f, feedback: 0f, mix: 1f, sampleRate: Rate);
        int delayFrames = (int)(0.02f * Rate); // 960 frames

        var input = new float[1200 * 2];
        input[100 * 2] = 1f;
        input[100 * 2 + 1] = 1f;
        delay.Process(input, Rate);

        // Mix = 1 removes the dry impulse; the echo appears exactly one delay later.
        Assert.Equal(0f, input[100 * 2], 4);
        Assert.Equal(1f, input[(100 + delayFrames) * 2], 4);
        Assert.Equal(1f, input[(100 + delayFrames) * 2 + 1], 4);

        // Reset drops the line: replaying silence produces silence.
        delay.Reset();
        var silence = new float[1200 * 2];
        delay.Process(silence, Rate);
        for (int i = 0; i < silence.Length; i++)
            Assert.Equal(0f, silence[i], 4);
    }

    [Fact]
    public void LowPassPassesLowTonesAndAttenuatesHighs()
    {
        var lowPass = new BiquadFilterEffect(BiquadKind.LowPass, cutoffHz: 500f, q: 0.707f, sampleRate: Rate);

        var high = BuildSine(10000f, frames: 4800);
        lowPass.Process(high, Rate);
        Assert.True(Peak(high, lastFrames: 960) < 0.05f,
            $"10 kHz through a 500 Hz low-pass should vanish (peak {Peak(high, 960)})");

        lowPass.Reset();
        var low = BuildSine(100f, frames: 4800);
        lowPass.Process(low, Rate);
        Assert.True(Peak(low, lastFrames: 960) > 0.6f,
            $"100 Hz through a 500 Hz low-pass should pass (peak {Peak(low, 960)})");
    }

    [Fact]
    public void CompressorReducesSteadyPeaks()
    {
        // Threshold -20 dBFS (0.1 linear), ratio 4, no make-up: a steady 0.5
        // level settles at 0.1 * (0.5 / 0.1)^(1/4) ≈ 0.1495.
        var compressor = new CompressorEffect(
            thresholdDb: -20f, ratio: 4f, attackMs: 1f, releaseMs: 100f, makeupDb: 0f, mix: 1f, sampleRate: Rate);

        var input = new float[4800 * 2];
        for (int frame = 0; frame < 4800; frame++)
        {
            input[frame * 2] = 0.5f;
            input[frame * 2 + 1] = 0.5f;
        }

        compressor.Process(input, Rate);

        float steady = Peak(input, lastFrames: 960);
        Assert.True(Math.Abs(steady - 0.1495f) < 0.01f, $"compressed peak {steady} should be ≈ 0.1495");
    }

    [Fact]
    public void FactoryMapsSerializedTypeNamesAndRejectsUnknown()
    {
        Assert.IsType<ReverbEffect>(AudioEffectFactory.Create(new AudioEffectSlot { Type = "Reverb", Mix = 0.4f }, Rate));
        Assert.IsType<DelayEffect>(AudioEffectFactory.Create(new AudioEffectSlot { Type = "echo", TimeMs = 120f }, Rate));
        Assert.IsType<CompressorEffect>(AudioEffectFactory.Create(new AudioEffectSlot { Type = "Limiter" }, Rate));
        Assert.IsType<BiquadFilterEffect>(AudioEffectFactory.Create(new AudioEffectSlot { Type = "low-pass" }, Rate));
        Assert.Null(AudioEffectFactory.Create(new AudioEffectSlot { Type = "Granulator" }, Rate));
    }

    // --- Bus insert chain from serialized slots ------------------------------

    [Fact]
    public void BusInsertsFromSerializedSlotsProcessTheSumPreGain()
    {
        var graph = new AudioGraph();
        var slot = new AudioEffectSlot { Type = "Delay", TimeMs = 20f, Feedback = 0f, Mix = 0.5f };
        graph.SetBusInserts("Music", new[] { slot }, slot.GetSignature());
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        // Delay is empty this quantum: dry 0.5 only.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "delay insert, first quantum");

        // After one full delay line the delayed signal is a unity echo too:
        // 0.5 dry + 0.5 wet = 1.
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "delay insert steady state");

        // Changing the signature rebuilds the chain (fresh delay line).
        var slot2 = new AudioEffectSlot { Type = "Delay", TimeMs = 20f, Feedback = 0f, Mix = 0f };
        graph.SetBusInserts("Music", new[] { slot2 }, slot2.GetSignature());
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "mix 0 rebuild passes dry only");
    }

    [Fact]
    public void BusInsertSignatureChangeRebuildsOnlyOnValueChange()
    {
        var graph = new AudioGraph();
        var slot = new AudioEffectSlot { Type = "Delay", TimeMs = 20f, Feedback = 0f, Mix = 0.5f };
        graph.SetBusInserts("Music", new[] { slot }, slot.GetSignature());

        // Same signature twice: second call must not reset the chain. Observe
        // by priming the delay line with a quantum, re-attaching the same
        // signature, and checking the echo is still primed (a rebuild would
        // silence the wet path for another full delay time).
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        graph.SetBusInserts("Music", new[] { slot }, slot.GetSignature());

        int delayFrames = (int)(0.02f * Rate);
        int quantaNeeded = delayFrames / AudioGraph.FramesPerBuffer + 2; // past the echo point
        for (int i = 0; i < quantaNeeded; i++)
        {
            graph.SetBusInserts("Music", new[] { slot }, slot.GetSignature());
            graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);
        }

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "chain survived identical re-attach");
    }

    // --- Sends --------------------------------------------------------------

    [Fact]
    public void SendSumsIntoTheTargetBusPreGain()
    {
        var graph = new AudioGraph();
        graph.SetBusGain("Music", 1f);
        graph.SetBusGain("Fx", 1f);
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        graph.SetBusSends("Music", new[] { new AudioBusSend("Fx", 0.5f) });

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // Master sum: Music 1.0 (post-insert × gain) + Fx 0.5 (send × gain).
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1.5f, 1.5f, "send level 0.5 reached Fx and summed into Master");
    }

    [Fact]
    public void SendIntoTargetFeedsTheTargetInsertChain()
    {
        var graph = new AudioGraph();
        graph.SetBusGain("Music", 1f);
        graph.SetBusGain("Fx", 1f);
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        graph.SetBusSends("Music", new[] { new AudioBusSend("Fx", 1f) });
        // Fx is a higher-indexed bus: its insert hears the sent signal.
        graph.GetBusNode("Fx").Inserts.Add(new GainEffect { Factor = 0.5f });

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // Music direct 1.0 + Fx (send 1.0 × insert 0.5 × gain 1) = 1.5.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1.5f, 1.5f, "send passed through the target insert chain");
    }

    [Fact]
    public void UnknownAndSelfSendTargetsAreDropped()
    {
        var graph = new AudioGraph();
        graph.SetBusGain("Music", 1f); // create the node BEFORE the voice routes to it
        AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        graph.SetBusSends("Music", new[]
        {
            new AudioBusSend("DoesNotExist", 1f),
            new AudioBusSend("Music", 1f), // self-send
        });

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 1f, 1f, "unknown and self sends are dropped, not re-routed");
    }

    // --- Sidechain -----------------------------------------------------------

    [Fact]
    public void SidechainDucksTargetWhileSourceIsLoudAndRecoversAfterRelease()
    {
        var graph = new AudioGraph();
        // Music is the detection source only: muted in the sum so the Master
        // output carries just the ducked Sfx bus (detection is pre-gain, so the
        // mute does not affect the follower).
        graph.SetBusGain("Music", 0f);
        graph.SetBusGain("Sfx", 1f);
        var musicVoice = AddPlayingVoice(graph, StaticClipSource.Constant(1f), bus: "Music");
        var sfxVoice = AddPlayingVoice(graph, StaticClipSource.Constant(0.5f), bus: "Sfx");
        graph.SetBusSidechain("Sfx", "Music", thresholdDb: -20f, ratio: 4f, attackMs: 1f, releaseMs: 20f);

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];

        // Steady loud source: envelope = 1.0, gain = 0.1 * 10^(1/4) ≈ 0.1778,
        // so the 0.5 Sfx voice lands at ≈ 0.0889.
        for (int i = 0; i < 4; i++)
            graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        float steady = Peak(buffer, AudioGraph.FramesPerBuffer);
        Assert.True(Math.Abs(steady - 0.0889f) < 0.005f, $"ducked level {steady} should be ≈ 0.0889");

        // Silence the source; with a 20 ms release the envelope decays below
        // the threshold within a handful of quanta and Sfx recovers to 0.5.
        graph.StopVoice(musicVoice);
        for (int i = 0; i < 8; i++)
            graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        float recovered = Peak(buffer, AudioGraph.FramesPerBuffer);
        Assert.True(Math.Abs(recovered - 0.5f) < 0.005f, $"recovered level {recovered} should be ≈ 0.5");
    }

    [Fact]
    public void SidechainWithInvalidSourceIsOff()
    {
        var graph = new AudioGraph();
        graph.SetBusGain("Sfx", 1f);
        AddPlayingVoice(graph, StaticClipSource.Constant(0.5f), bus: "Sfx");
        graph.SetBusSidechain("Sfx", "Master", -20f, 4f, 1f, 20f); // Master is not a legal source

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "invalid sidechain source leaves the bus untouched");
    }

    // --- Per-voice component slots --------------------------------------------

    [Fact]
    public void SoftwarePlaybackAppliesComponentEffectSlots()
    {
        var graph = new AudioGraph();
        var source = new StaticClipSource().Add("Audio/const", StaticClipSource.Constant(1f));
        using var bank = new SoftwareAudioClipBank(graph, source, startOutputThread: false);
        var playback = (SoftwareAudioPlayback)bank.CreateInstance("Audio/const");

        playback.SetEffectSlots(
            new[] { new AudioEffectSlot { Type = "Delay", TimeMs = 20f, Feedback = 0f, Mix = 1f } },
            revision: 1);
        playback.Play();

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // Mix = 1 removes the dry signal and the delay line is still empty, so
        // the per-voice chain swallows the first quantum (no effects → 1.0).
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0f, 0f, "per-voice delay swallows the first quantum");
    }

    [Fact]
    public void VoiceEffectSlotsRunPerVoiceBeforeGain()
    {
        var graph = new AudioGraph();
        var slot = new AudioEffectSlot { Type = "Distortion", Drive = 3f, Mix = 1f };
        var built = new List<IAudioEffect>();
        var effect = AudioEffectFactory.Create(slot, Rate)!;
        built.Add(effect);
        var voice = AddPlayingVoice(graph, StaticClipSource.Constant(1f), gain: 0.5f);
        voice.ReplaceEffects(built);

        var buffer = new float[AudioGraph.FramesPerBuffer * 2];
        graph.RenderInto(buffer, AudioGraph.FramesPerBuffer);

        // tanh(3)/tanh(3) = 1 per sample, then voice gain 0.5.
        AssertFrames(buffer, AudioGraph.FramesPerBuffer, 0.5f, 0.5f, "distorted voice then gain");
    }

    // --- Helpers --------------------------------------------------------------

    private static void AssertFrames(float[] buffer, int frameCount, float expectedLeft, float expectedRight, string because)
    {
        for (int frame = 0; frame < frameCount; frame++)
        {
            Assert.True(Math.Abs(buffer[frame * 2] - expectedLeft) < 1e-4f,
                $"{because}: L frame {frame} was {buffer[frame * 2]}, expected {expectedLeft}");
            Assert.True(Math.Abs(buffer[frame * 2 + 1] - expectedRight) < 1e-4f,
                $"{because}: R frame {frame} was {buffer[frame * 2 + 1]}, expected {expectedRight}");
        }
    }

    /// <summary>Creates a voice over pre-built PCM and starts it (graph-level test path).</summary>
    private static VoiceHandle AddPlayingVoice(
        AudioGraph graph,
        AudioClipData clip,
        float gain = 1f,
        float pan = 0f,
        float pitch = 0f,
        string bus = AudioMixer.MasterBusName)
    {
        var voice = graph.CreateVoice(bus);
        voice.Pcm = clip.InterleavedPcm;
        voice.SourceChannels = clip.Channels;
        voice.SourceSampleRate = clip.SampleRate;
        voice.Gain = gain;
        voice.Pan = pan;
        voice.RateRatio = clip.SampleRate * Math.Pow(2d, pitch) / AudioGraph.SampleRate;
        graph.PlayVoice(voice);
        return voice;
    }

    private static float[] BuildSine(float frequencyHz, int frames)
    {
        var buffer = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            float sample = MathF.Sin(2f * MathF.PI * frequencyHz * frame / Rate);
            buffer[frame * 2] = sample;
            buffer[frame * 2 + 1] = sample;
        }

        return buffer;
    }

    private static float Peak(float[] interleavedStereo, int lastFrames)
    {
        float peak = 0f;
        for (int frame = interleavedStereo.Length / 2 - lastFrames; frame < interleavedStereo.Length / 2; frame++)
        {
            peak = Math.Max(peak, Math.Abs(interleavedStereo[frame * 2]));
            peak = Math.Max(peak, Math.Abs(interleavedStereo[frame * 2 + 1]));
        }

        return peak;
    }
}
