using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 2 mixing: the <c>.mixer</c> YAML asset round-trip (buses, gain, mute,
/// solo), the manifest's project-level <c>AudioMixer</c> reference, the
/// declarative <c>AudioComponent.Bus</c> routing field, and the mixer's
/// mute/solo rule (<see cref="AudioMixer.ResolveBusGain"/>).
/// </summary>
public class AudioMixerSerializationTests
{
    [Fact]
    public void MixerRoundTripsBusesGainMuteSolo()
    {
        var source = new AudioMixer(
        [
            new AudioBus("Master"),
            new AudioBus("Music") { Gain = 0.25f },
            new AudioBus("Ambience") { Gain = 0.75f, Mute = true },
            new AudioBus("UI") { Gain = 1f, Solo = true },
        ]);

        var restored = AudioMixerSerializer.LoadFromString(AudioMixerSerializer.SaveToString(source));

        Assert.NotNull(restored);
        Assert.Equal(4, restored!.Buses.Count);
        Assert.Equal("Master", restored.Buses[0].Name);
        Assert.Equal(0.25f, restored.FindBus("Music")!.Gain, 3);
        Assert.True(restored.FindBus("Ambience")!.Mute);
        Assert.Equal(0.75f, restored.FindBus("Ambience")!.Gain, 3);
        Assert.True(restored.FindBus("UI")!.Solo);
    }

    [Fact]
    public void EmptyYamlLoadsUnityGainMasterOnly()
    {
        var restored = AudioMixerSerializer.LoadFromString("{}");

        Assert.NotNull(restored);
        var bus = Assert.Single(restored!.Buses);
        Assert.Equal("Master", bus.Name);
        Assert.Equal(1f, bus.Gain);
        Assert.False(bus.Mute);
        Assert.False(bus.Solo);
    }

    [Fact]
    public void MixerWithoutMasterBusGainsOne()
    {
        var restored = AudioMixerSerializer.LoadFromString(
            "Version: 1\nBuses:\n- Name: Music\n  Gain: 0.5\n");

        Assert.NotNull(restored);
        Assert.Equal(2, restored!.Buses.Count);
        Assert.Equal("Master", restored.Buses[0].Name);
        Assert.Equal(1f, restored.Buses[0].Gain);
    }

    [Fact]
    public void FutureMixerVersionThrows()
    {
        Assert.Throws<SerializationVersionException>(
            () => AudioMixerSerializer.LoadFromString("Version: 999\nBuses: []\n"));
    }

    [Fact]
    public void MixerFileRoundTripsThroughDisk()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-mixer-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var mixerPath = Path.Combine(root, "Mixer.mixer");
            var source = new AudioMixer(
            [
                new AudioBus("Music") { Gain = 0.4f, Mute = true },
                new AudioBus("SFX") { Gain = 2f, Solo = true },
            ]);

            AudioMixerSerializer.Save(source, mixerPath);
            var restored = AudioMixerSerializer.Load(mixerPath);

            Assert.NotNull(restored);
            Assert.True(restored!.FindBus("Music")!.Mute);
            Assert.Equal(0.4f, restored.FindBus("Music")!.Gain, 3);
            Assert.Equal(2f, restored.FindBus("SFX")!.Gain, 3);
            Assert.True(restored.FindBus("SFX")!.Solo);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingMixerFileLoadsNull()
    {
        Assert.Null(AudioMixerSerializer.Load(Path.Combine(
            Path.GetTempPath(), $"t2d-mixer-missing-{Guid.NewGuid():N}", "Mixer.mixer")));
    }

    [Fact]
    public void ManifestAudioMixerPathRoundTrips()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-mixer-manifest-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var manifestPath = Path.Combine(root, "ProjectManifest.db");
            var manifest = new ProjectManifest
            {
                ProjectName = "Mixing",
                AudioMixer = "Content/Assets/Audio/Mixer.mixer",
            };

            ProjectManifestSerializer.Save(manifestPath, manifest);
            var restored = ProjectManifestSerializer.Load(manifestPath);

            Assert.Equal("Content/Assets/Audio/Mixer.mixer", restored.AudioMixer);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OldManifestWithoutAudioMixerLoadsEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-mixer-manifest-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var manifestPath = Path.Combine(root, "ProjectManifest.db");
            File.WriteAllText(manifestPath, "{}");

            var restored = ProjectManifestSerializer.Load(manifestPath);

            Assert.Equal(string.Empty, restored.AudioMixer);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // --- AudioMixer.ResolveBusGain semantics -------------------------------

    [Fact]
    public void BusLookupIsCaseInsensitiveAndEmptyResolvesMaster()
    {
        var mixer = new AudioMixer([new AudioBus("Music") { Gain = 0.5f }]);

        Assert.Same(mixer.FindBus("Music"), mixer.FindBus("music"));
        Assert.Equal("Master", mixer.FindBus(string.Empty)!.Name);
        Assert.Equal("Master", mixer.FindBus(null)!.Name);
    }

    [Fact]
    public void NoSoloHonorsPerBusMuteOnly()
    {
        var mixer = new AudioMixer(
        [
            new AudioBus("Music") { Gain = 0.5f },
            new AudioBus("SFX") { Gain = 0.8f, Mute = true },
        ]);

        Assert.Equal(0.5f, mixer.ResolveBusGain("Music"));
        Assert.Equal(0f, mixer.ResolveBusGain("SFX"));
        Assert.Equal(1f, mixer.ResolveBusGain("Master"));
    }

    [Fact]
    public void SoloMutesNonSoloedBusesButMasterStaysAudible()
    {
        var mixer = new AudioMixer(
        [
            new AudioBus("Music") { Gain = 0.5f, Solo = true },
            new AudioBus("SFX") { Gain = 0.8f },
        ]);

        Assert.Equal(0.5f, mixer.ResolveBusGain("Music"));
        Assert.Equal(0f, mixer.ResolveBusGain("SFX"));
        // Master is the output bus: exempt from solo exclusion, its own gain applies.
        Assert.Equal(1f, mixer.ResolveBusGain("Master"));
    }

    [Fact]
    public void MasterMuteSilencesTheEntireOutput()
    {
        var mixer = new AudioMixer(
        [
            new AudioBus("Master") { Mute = true },
            new AudioBus("Music") { Gain = 0.5f },
        ]);

        Assert.Equal(0f, mixer.ResolveBusGain("Master"));
        Assert.Equal(0f, mixer.ResolveBusGain("Music"));
    }

    [Fact]
    public void UnknownBusFallsBackToMasterRules()
    {
        var mixer = new AudioMixer([new AudioBus("Master") { Gain = 0.5f }]);

        Assert.Equal(0.5f, mixer.ResolveBusGain("Nope"));
    }

    [Fact]
    public void MuteStaysAbsoluteDuringSoloMode()
    {
        var mixer = new AudioMixer(
        [
            new AudioBus("Music") { Mute = true, Solo = true },
            new AudioBus("Master") { Mute = true },
        ]);

        // A muted+soloed bus is silent; Master.Mute silences the whole output.
        Assert.Equal(0f, mixer.ResolveBusGain("Music"));
        Assert.Equal(0f, mixer.ResolveBusGain("Master"));
    }

    // --- Declarative AudioComponent.Bus routing ----------------------------

    [Fact]
    public void BusFieldDefaultsToMasterAndRoundTrips()
    {
        var source = new AudioComponent { SoundPath = "beep", Bus = "Music" };

        var exported = ComponentSerializer.ExportComponent(source);

        Assert.Equal("Master", new AudioComponent().Bus);
        Assert.Equal("Music", exported["Bus"]);

        var withoutBus = new Dictionary<string, object>();
        foreach(var pair in exported)
        {
            if(!string.Equals(pair.Key, "Bus", StringComparison.Ordinal))
                withoutBus[pair.Key] = pair.Value;
        }

        var legacy = new AudioComponent();
        ComponentSerializer.ImportComponent(legacy, withoutBus);
        // Old scenes carry no Bus member and load unchanged: Master-equivalent.
        Assert.Equal("Master", legacy.Bus);

        var restored = new AudioComponent();
        ComponentSerializer.ImportComponent(restored, exported);
        Assert.Equal("Music", restored.Bus);
    }

    [Fact]
    public void BusSetterNormalizesNullToMaster()
    {
        var component = new AudioComponent { Bus = null! };

        Assert.Equal("Master", component.Bus);
    }

    // --- Phase 3b: effect slots, sends, sidechain ----------------------------

    [Fact]
    public void EffectSlotsSendsAndSidechainRoundTrip()
    {
        var source = new AudioMixer(
        [
            new AudioBus("Music")
            {
                Effects =
                {
                    new AudioEffectSlot { Type = "Delay", TimeMs = 300f, Feedback = 0.4f, Mix = 0.5f },
                    new AudioEffectSlot { Type = "Reverb", RoomSize = 0.8f, Damp = 0.2f, Mix = 0.35f },
                },
                Sends = { new AudioBusSend("EchoBus", 0.4f) },
            },
            new AudioBus("Sfx")
            {
                SidechainSource = "Music",
                SidechainThresholdDb = -24f,
                SidechainRatio = 8f,
                SidechainAttackMs = 2f,
                SidechainReleaseMs = 90f,
            },
        ]);

        var restored = AudioMixerSerializer.LoadFromString(AudioMixerSerializer.SaveToString(source));

        Assert.NotNull(restored);
        var music = restored!.FindBus("Music")!;
        Assert.Equal(2, music.Effects.Count);
        Assert.Equal("Delay", music.Effects[0].Type);
        Assert.Equal(300f, music.Effects[0].TimeMs, 3);
        Assert.Equal(0.4f, music.Effects[0].Feedback, 3);
        Assert.Equal(0.5f, music.Effects[0].Mix, 3);
        Assert.Equal("Reverb", music.Effects[1].Type);
        Assert.Equal(0.8f, music.Effects[1].RoomSize, 3);
        Assert.Equal(0.2f, music.Effects[1].Damp, 3);
        Assert.Equal(0.35f, music.Effects[1].Mix, 3);
        var send = Assert.Single(music.Sends);
        Assert.Equal("EchoBus", send.Target);
        Assert.Equal(0.4f, send.Level, 3);

        var sfx = restored.FindBus("Sfx")!;
        Assert.Equal("Music", sfx.SidechainSource);
        Assert.True(sfx.HasSidechain);
        Assert.Equal(-24f, sfx.SidechainThresholdDb, 3);
        Assert.Equal(8f, sfx.SidechainRatio, 3);
        Assert.Equal(2f, sfx.SidechainAttackMs, 3);
        Assert.Equal(90f, sfx.SidechainReleaseMs, 3);
    }

    [Fact]
    public void OldSchemaMixerWithoutSlotsOrSidechainLoadsUnchanged()
    {
        // A Phase 2 .mixer file carries no Effects/Sends/Sidechain keys. The
        // schema stays additive at Version 1: defaults are none-of-everything,
        // so the bus behaves exactly like before.
        var restored = AudioMixerSerializer.LoadFromString(
            "Version: 1\nBuses:\n- Name: Music\n  Gain: 0.5\n");

        Assert.NotNull(restored);
        var music = restored!.FindBus("Music")!;
        Assert.Empty(music.Effects);
        Assert.Empty(music.Sends);
        Assert.False(music.HasSidechain);
        Assert.Equal(0.5f, music.Gain, 3);
    }

    [Fact]
    public void UnknownEffectTypeIsSkippedAndKnownSlotsSurvive()
    {
        var restored = AudioMixerSerializer.LoadFromString(
            "Version: 1\nBuses:\n- Name: Music\n  Effects:\n  - Type: Granulator\n    Mix: 0.5\n  - Type: Delay\n    TimeMs: 120\n");

        Assert.NotNull(restored);
        var music = restored!.FindBus("Music")!;
        var slot = Assert.Single(music.Effects);
        Assert.Equal("Delay", slot.Type);
        Assert.Equal(120f, slot.TimeMs, 3);
    }

    [Fact]
    public void SlotAndSidechainParametersAreClampedOnLoad()
    {
        var restored = AudioMixerSerializer.LoadFromString(
            "Version: 1\nBuses:\n- Name: Music\n  Effects:\n  - Type: Delay\n    TimeMs: 99999\n    Feedback: 5\n    Mix: 2\n  Sends:\n  - Target: ReverbBus\n    Level: 5\n  SidechainSource: Sfx\n  SidechainThresholdDb: -99\n  SidechainRatio: 0.1\n  SidechainAttackMs: 0\n  SidechainReleaseMs: 99999\n");

        Assert.NotNull(restored);
        var music = restored!.FindBus("Music")!;
        var slot = Assert.Single(music.Effects);
        Assert.Equal(2000f, slot.TimeMs, 3);
        Assert.Equal(0.95f, slot.Feedback, 3);
        Assert.Equal(1f, slot.Mix, 3);

        var send = Assert.Single(music.Sends);
        Assert.Equal(1f, send.Level, 3);

        Assert.Equal(-60f, music.SidechainThresholdDb, 3);
        Assert.Equal(1f, music.SidechainRatio, 3);
        Assert.Equal(0.1f, music.SidechainAttackMs, 3);
        Assert.Equal(2000f, music.SidechainReleaseMs, 3);
    }

    [Fact]
    public void EmptyTargetAndSelfSendsAreDropped()
    {
        var restored = AudioMixerSerializer.LoadFromString(
            "Version: 1\nBuses:\n- Name: Music\n  Sends:\n  - Target: ''\n    Level: 0.5\n  - Target: Music\n    Level: 0.5\n  - Target: EchoBus\n    Level: 0.25\n");

        Assert.NotNull(restored);
        var music = restored!.FindBus("Music")!;
        var send = Assert.Single(music.Sends);
        Assert.Equal("EchoBus", send.Target);
        Assert.Equal(0.25f, send.Level, 3);
    }

    // --- Phase 3b: AudioComponent effect slots --------------------------------

    [Fact]
    public void ComponentEffectSlotsRoundTripThroughComponentSerializer()
    {
        var source = new AudioComponent
        {
            SoundPath = "beep",
            Bus = "Music",
            EffectSlots =
            {
                new AudioEffectSlot { Type = "Delay", TimeMs = 120f, Feedback = 0.2f, Mix = 0.7f },
                new AudioEffectSlot { Type = "Chorus", RateHz = 0.8f, DepthMs = 4f, Mix = 0.5f },
            },
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new AudioComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal(2, restored.EffectSlots.Count);
        Assert.Equal("Delay", restored.EffectSlots[0].Type);
        Assert.Equal(120f, restored.EffectSlots[0].TimeMs, 3);
        Assert.Equal(0.2f, restored.EffectSlots[0].Feedback, 3);
        Assert.Equal(0.7f, restored.EffectSlots[0].Mix, 3);
        Assert.Equal("Chorus", restored.EffectSlots[1].Type);
        Assert.Equal(0.8f, restored.EffectSlots[1].RateHz, 3);
        Assert.Equal(4f, restored.EffectSlots[1].DepthMs, 3);
        Assert.Equal(0.5f, restored.EffectSlots[1].Mix, 3);
        Assert.Equal("Music", restored.Bus);
    }

    [Fact]
    public void ComponentWithoutEffectSlotsLoadsUnchanged()
    {
        // Old scenes carry no EffectSlots member: the component keeps an empty
        // chain (and the software voice applies no effects).
        var exported = ComponentSerializer.ExportComponent(new AudioComponent { SoundPath = "beep" });
        var withoutSlots = new Dictionary<string, object>();
        foreach(var pair in exported)
        {
            if(!string.Equals(pair.Key, "EffectSlots", StringComparison.Ordinal))
                withoutSlots[pair.Key] = pair.Value;
        }

        var restored = new AudioComponent();
        ComponentSerializer.ImportComponent(restored, withoutSlots);

        Assert.Empty(restored.EffectSlots);
        Assert.Equal("beep", restored.SoundPath);
    }

    [Fact]
    public void ComponentEffectSlotParametersAreClampedAndUnknownTypesDropped()
    {
        var source = new AudioComponent
        {
            SoundPath = "beep",
            EffectSlots =
            {
                new AudioEffectSlot { Type = "Delay", TimeMs = 99999f, Mix = -1f },
                new AudioEffectSlot { Type = "Granulator" },
            },
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new AudioComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        var slot = Assert.Single(restored.EffectSlots);
        Assert.Equal("Delay", slot.Type);
        Assert.Equal(2000f, slot.TimeMs, 3);
        Assert.Equal(0f, slot.Mix, 3);
    }
}
