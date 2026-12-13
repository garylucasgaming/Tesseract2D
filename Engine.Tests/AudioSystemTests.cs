using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public sealed class FakeAudioClipBank : IAudioClipBank
{
    public List<string> CreatedKeys { get; } = new();
    public List<FakeAudioPlayback> Created { get; } = new();

    public IAudioPlayback CreateInstance(string assetKey)
    {
        var playback = new FakeAudioPlayback(assetKey);
        CreatedKeys.Add(assetKey);
        Created.Add(playback);
        return playback;
    }
}

public sealed class FakeAudioPlayback : IAudioPlayback
{
    public FakeAudioPlayback(string assetKey)
    {
        AssetKey = assetKey;
    }

    public string AssetKey { get; }
    public float Volume { get; set; } = 1f;
    public float Pitch { get; set; }
    public float Pan { get; set; }
    public bool IsLooping { get; set; }
    public bool Disposed { get; private set; }
    public int PlayCount { get; private set; }
    public int StopCount { get; private set; }
    public bool IsPlaying { get; private set; }

    public void Play()
    {
        PlayCount++;
        IsPlaying = true;
    }

    public void Stop()
    {
        StopCount++;
        IsPlaying = false;
    }

    public void Dispose()
    {
        Disposed = true;
        IsPlaying = false;
    }
}

public sealed class AudioSystemTests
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

    /// <summary>Spawns a positioned GameObject carrying the scene's audio listener.</summary>
    private static GameObject AddListener(GameScene scene, float x = 0f, float y = 0f)
    {
        var entity = scene.Spawn("Listener", x, y);
        entity.AddComponent<AudioListenerComponent>();
        return entity;
    }

    [Fact]
    public void PlayOnStartPlaysOncePerSessionAndAppliesSettings()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.5f;
        component.Pitch = 0.25f;
        component.IsLooping = true;

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal("Audio/beep", playback.AssetKey);
        Assert.Equal(1, playback.PlayCount);
        Assert.Equal(0.5f, playback.Volume);
        Assert.Equal(0.25f, playback.Pitch);
        Assert.True(playback.IsLooping);
        Assert.True(playback.IsPlaying);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(1, playback.PlayCount);
    }

    [Fact]
    public void StoppedSceneReleasesVoicesAndRestartReplays()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        AddAudio(entity);

        scene.Update(0.016f, playModeActive: true);
        var first = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.True(first.IsPlaying);

        context.PlayState = false;
        scene.Systems.audioSystem.TickWhenNotPlaying();

        Assert.True(first.Disposed);
        Assert.False(first.IsPlaying);

        context.PlayState = true;
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(2, bank.Created.Count);
        var second = bank.Created[1];
        Assert.Equal(1, second.PlayCount);
        Assert.True(second.IsPlaying);
    }

    [Fact]
    public void ComponentRemovalStopsAndDisposesTheVoice()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        AddAudio(entity);

        scene.Update(0.016f, playModeActive: true);
        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.True(playback.IsPlaying);

        scene.Entities.RemoveComponentFromEntity<AudioComponent>(entity);
        scene.Update(0.016f, playModeActive: true);

        Assert.True(playback.Disposed);
        Assert.False(playback.IsPlaying);
    }

    [Fact]
    public void DisabledComponentStaysSilent()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.isEnabled = false;

        scene.Update(0.016f, playModeActive: true);

        Assert.Empty(bank.Created);
    }

    [Fact]
    public void EmptySoundPathNeverLoads()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        AddAudio(entity, soundPath: "");

        scene.Update(0.016f, playModeActive: true);

        Assert.Empty(bank.Created);
    }

    [Fact]
    public void PathChangeRestartsWithANewVoice()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);

        scene.Update(0.016f, playModeActive: true);
        component.SoundPath = "siren";
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(2, bank.Created.Count);
        Assert.Equal("Audio/beep", bank.Created[0].AssetKey);
        Assert.Equal("Audio/siren", bank.Created[1].AssetKey);
        Assert.True(bank.Created[0].Disposed);
        Assert.Equal(1, bank.Created[1].PlayCount);
    }

    [Fact]
    public void PreviewPlaysWhileStoppedAndSurvivesTheAlwaysOnTick()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        context.PlayState = false;

        scene.Systems.audioSystem.RequestPreview(component);
        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(1, playback.PlayCount);

        scene.Systems.audioSystem.TickWhenNotPlaying();
        scene.Systems.audioSystem.TickWhenNotPlaying();

        Assert.False(playback.Disposed);
        Assert.True(playback.IsPlaying);

        scene.Systems.audioSystem.StopPreview();

        Assert.True(playback.Disposed);
        Assert.False(playback.IsPlaying);
    }

    [Fact]
    public void ComponentPlayAndStopRouteThroughTheSceneSystem()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        context.PlayState = false;
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);

        component.Play();

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(1, playback.PlayCount);
        Assert.True(playback.IsPlaying);

        component.Stop();

        Assert.True(playback.Disposed);
        Assert.False(playback.IsPlaying);
    }

    [Fact]
    public void DisposeReleasesEverythingAndIgnoresLaterCalls()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);

        scene.Update(0.016f, playModeActive: true);
        context.PlayState = false;
        scene.Systems.audioSystem.RequestPreview(component);
        scene.Systems.audioSystem.Dispose();

        Assert.All(bank.Created, playback => Assert.True(playback.Disposed));

        var count = bank.Created.Count;
        scene.Update(0.016f, playModeActive: true);
        scene.Systems.audioSystem.TickWhenNotPlaying();
        scene.Systems.audioSystem.RequestPreview(component);
        scene.Systems.audioSystem.StopPreview();
        context.PlayState = true;
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(count, bank.Created.Count);
    }

    [Fact]
    public void SystemsShutdownAllDisposesDisposableSystems()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        AddAudio(entity);

        scene.Update(0.016f, playModeActive: true);
        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));

        scene.Systems.ShutdownAll();

        Assert.True(playback.Disposed);
        Assert.Null(scene.Systems.GetSystem<AudioSystem>());
        scene.Update(0.016f, playModeActive: true);
        Assert.Single(bank.Created);
    }

    [Fact]
    public void HostShutdownDisposesSceneSystems()
    {
        var context = new EngineContext();
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());
        var bank = new FakeAudioClipBank();
        var scene = new GameScene(context, session: session);
        scene.Systems.audioSystem.Bank = bank;
        var entity = new GameObject { Name = "Music" };
        AddAudio(entity);
        scene.AddGameObject(entity);

        host.RegisterScene("Main", scene, 0);
        host.ActivateScene("Main");
        host.Shutdown();

        Assert.Empty(bank.Created);
        Assert.Null(scene.Systems.GetSystem<AudioSystem>());
    }

    [Fact]
    public void AudioComponentSettingsRoundTrip()
    {
        var source = new AudioComponent
        {
            SoundPath = "beep",
            Volume = 0.75f,
            Pitch = -0.5f,
            IsLooping = true,
            PlayOnStart = false,
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var target = new AudioComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal("beep", target.SoundPath);
        Assert.Equal(0.75f, target.Volume);
        Assert.Equal(-0.5f, target.Pitch);
        Assert.True(target.IsLooping);
        Assert.False(target.PlayOnStart);
    }

    [Fact]
    public void SpatialDefaultsRoundTripAndPreserveTodayBehavior()
    {
        // Loading an existing scene (no spatial keys in the YAML) must keep the
        // new fields at their defaults, which reproduce pre-spatialization output.
        var exported = ComponentSerializer.ExportComponent(new AudioComponent { SoundPath = "beep" });
        var target = new AudioComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.False(target.SpatialEnabled);
        Assert.Equal(AudioComponent.DefaultMaxDistance, target.MaxDistance);
        Assert.Equal(1f, target.RolloffExponent);
        Assert.Equal(0f, target.DopplerLevel);
    }

    [Fact]
    public void SpatializedEmitterWithoutListenerStaysCenteredAtFullVolume()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music", 500f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0f, playback.Pan);
        Assert.Equal(0.8f, playback.Volume);
    }

    [Fact]
    public void SpatializedEmitterOnTheListenerPlaysCenteredAtFullVolume()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        var entity = scene.Spawn("Music", 0f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0f, playback.Pan);
        Assert.Equal(0.8f, playback.Volume);
    }

    [Fact]
    public void SpatializedEmitterOffCenterPansAndAttenuatesLinearly()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        var entity = scene.Spawn("Music", 500f, 0f); // half of the default MaxDistance
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.5f, playback.Pan);
        Assert.Equal(0.4f, playback.Volume); // 0.8 * (1 - 0.5)^1

        // A squared rolloff drops the same distance faster.
        component.RolloffExponent = 2f;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(0.2f, playback.Volume); // 0.8 * (1 - 0.5)^2
    }

    [Fact]
    public void SpatializedEmitterBeyondMaxDistanceIsSilentAndClamped()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        var entity = scene.Spawn("Music", 3000f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(1f, playback.Pan); // clamped hard right
        Assert.Equal(0f, playback.Volume);
    }

    [Fact]
    public void DopplerShiftsPitchFromRelativeVelocityAndCanBeDisabled()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        var entity = scene.Spawn("Music", 100f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.DopplerLevel = 0.5f;
        component.Pitch = 0.25f;

        // Frame 1: no history, so no Doppler yet.
        scene.Update(0.016f, playModeActive: true);
        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.25f, playback.Pitch);

        // Recede along the axis at 600 px/s (0.016 s * 600 = 9.6 px): shift -0.5.
        var transform = entity.GetComponent<TransformComponent>();
        transform!.X = 109.6f;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(-0.25f, playback.Pitch, 3);

        // DopplerLevel 0 leaves the component pitch untouched.
        component.DopplerLevel = 0f;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(0.25f, playback.Pitch);
    }

    [Fact]
    public void PreviewAlwaysBypassesSpatialization()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        AddListener(scene);
        var entity = scene.Spawn("Music", 250f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.8f;
        context.PlayState = false;

        scene.Systems.audioSystem.RequestPreview(component);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0f, playback.Pan);
        Assert.Equal(0.8f, playback.Volume); // component volume, not attenuated

        // Even with play running afterwards, the preview voice stays centered.
        context.PlayState = true;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(0f, playback.Pan);
        Assert.Equal(0.8f, playback.Volume);
    }

    // --- Phase 2 mixing: buses + AudioMixer asset --------------------------

    [Fact]
    public void BusGainMultipliesVoiceVolume()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.8f;
        component.Bus = "Music";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Music") { Gain = 0.25f },
        ]);

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.2f, playback.Volume, 3); // 0.8 × 0.25
    }

    [Fact]
    public void MutedBusSilencesItsVoices()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Bus = "Music";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Music") { Mute = true },
        ]);

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0f, playback.Volume);
    }

    [Fact]
    public void SoloMutesNonSoloedBusesAndKeepsMasterAudible()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var musicEntity = scene.Spawn("Music");
        var musicComponent = AddAudio(musicEntity);
        musicComponent.Bus = "Music";
        var sfxEntity = scene.Spawn("Sfx");
        var sfxComponent = AddAudio(sfxEntity, "sfx");
        sfxComponent.Bus = "SFX";
        // Default (Master) routing during solo mode: the output bus stays audible.
        AddAudio(scene.Spawn("Ui"), "ui");
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Music") { Gain = 0.5f, Solo = true },
            new AudioBus("SFX") { Gain = 0.8f },
        ]);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(3, bank.Created.Count);
        // Soloed Music passes with its bus gain; non-soloed SFX is muted.
        // Master-routed voices stay audible through the exempt output bus.
        // (Playback order is HashSet-dependent, so resolve by clip key.)
        var music = bank.Created.Single(voice => voice.AssetKey == "Audio/beep");
        var sfx = bank.Created.Single(voice => voice.AssetKey == "Audio/sfx");
        var ui = bank.Created.Single(voice => voice.AssetKey == "Audio/ui");
        Assert.Equal(0.5f, music.Volume, 3);
        Assert.Equal(0f, sfx.Volume);
        Assert.Equal(1f, ui.Volume, 3);
    }

    [Fact]
    public void MasterMuteSilencesEveryVoice()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Bus = "Music";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Master") { Mute = true },
            new AudioBus("Music") { Gain = 0.5f },
        ]);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(0f, Assert.Single(bank.Created).Volume);
    }

    [Fact]
    public void UnknownBusFallsBackToImplicitMaster()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Bus = "Nope";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Master") { Gain = 0.5f },
        ]);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(0.5f, Assert.Single(bank.Created).Volume, 3);
    }

    [Fact]
    public void NoMixerKeepsUnityGainPreMixingBehavior()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.6f;
        component.Bus = "Music";

        scene.Update(0.016f, playModeActive: true);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.6f, playback.Volume, 3);
    }

    [Fact]
    public void PreviewBypassesBusMute()
    {
        var bank = new FakeAudioClipBank();
        var (scene, context, _) = SceneInPlay(bank);
        var entity = scene.Spawn("Music");
        var component = AddAudio(entity);
        component.Volume = 0.7f;
        component.Bus = "Music";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Music") { Mute = true },
        ]);
        context.PlayState = false;

        scene.Systems.audioSystem.RequestPreview(component);

        var playback = Assert.IsType<FakeAudioPlayback>(Assert.Single(bank.Created));
        Assert.Equal(0.7f, playback.Volume, 3); // component volume, un-mixed
    }

    [Fact]
    public void BusGainStacksWithSpatialAttenuation()
    {
        var bank = new FakeAudioClipBank();
        var (scene, _, _) = SceneInPlay(bank);
        AddListener(scene);
        // Same position as the listener: attenuation 1, so the mixer gain shows directly.
        var entity = scene.Spawn("Music", 0f, 0f);
        var component = AddAudio(entity);
        component.SpatialEnabled = true;
        component.Volume = 0.9f;
        component.Bus = "Music";
        scene.Systems.audioSystem.Mixer = new AudioMixer(
        [
            new AudioBus("Music") { Gain = 0.5f },
        ]);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(0.45f, Assert.Single(bank.Created).Volume, 3); // 0.9 × 0.5
    }
}
