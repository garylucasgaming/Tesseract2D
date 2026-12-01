using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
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
}
