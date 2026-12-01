using System.Drawing;
using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Frontend.Bridge;
using Engine.Frontend.Shell;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Frontend.Tests;

public sealed class SimulationViewportTests
{
    [Fact]
    public void EditorModeSuppressesSystemsThatAreNotUsedInEditor()
    {
        var state = new ViewportSimulationState();
        var playOnly = new TestSystem();
        var editorSystem = new TestSystem { UsedInEditor = true };

        Assert.Equal(SimulationModes.Editor, state.Mode);
        Assert.False(state.PlayModeActive);
        Assert.False(state.ShouldRunSystem(playOnly));
        Assert.True(state.ShouldRunSystem(editorSystem));
    }

    [Fact]
    public void PlayModeEventReceivedByShellAllowsEverySystem()
    {
        var state = new ViewportSimulationState();
        var controller = CreateController(state);
        var playOnly = new TestSystem();

        Assert.True(controller.TryHandleSimulationState(SimEvent(SimulationModes.Playing)));

        Assert.Equal(SimulationModes.Playing, state.Mode);
        Assert.True(state.PlayModeActive);
        Assert.True(state.ShouldRunSystem(playOnly));
    }

    [Fact]
    public void PublishedSimulationStateChangedUpdatesViewportStateThroughEventBus()
    {
        var state = new ViewportSimulationState();
        var bus = new EventBus();
        using var bridge = new SimulationStateBridge(bus, state);
        var playOnly = new TestSystem();
        var payloadOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        bus.Publish(new EditorEvent(
            EditorEventTypes.SimulationStateChanged,
            JsonSerializer.SerializeToElement(
                new SimulationStateDto(SimulationModes.Playing, "Scenes/Main.scene", "Temp/SimulationSnapshot.scene"),
                payloadOptions),
            "simulation.play"));

        Assert.Equal(SimulationModes.Playing, state.Mode);
        Assert.Equal("Scenes/Main.scene", state.ActiveScenePath);
        Assert.Equal("Temp/SimulationSnapshot.scene", state.SnapshotPath);
        Assert.True(state.PlayModeActive);
        Assert.True(state.ShouldRunSystem(playOnly));

        bus.Publish(new EditorEvent(
            EditorEventTypes.SimulationStateChanged,
            JsonSerializer.SerializeToElement(
                new SimulationStateDto(SimulationModes.Paused, "Scenes/Main.scene", "Temp/SimulationSnapshot.scene"),
                payloadOptions),
            "simulation.pause"));

        Assert.Equal(SimulationModes.Paused, state.Mode);
        Assert.False(state.PlayModeActive);
        Assert.False(state.ShouldRunSystem(playOnly));
    }

    [Fact]
    public void ActiveGameCameraSnapshotPreservedAcrossModeChanges()
    {
        var state = new ViewportSimulationState();
        var controller = CreateController(state);
        Assert.NotNull(state.ActiveGameCamera);

        state.ActiveGameCamera.Position = new Vector2(56f, 78f);

        Assert.True(controller.TryHandleSimulationState(SimEvent(SimulationModes.Playing)));
        Assert.True(controller.TryHandleSimulationState(SimEvent(SimulationModes.Paused)));

        Assert.Equal(new Vector2(56f, 78f), state.ActiveGameCamera.Position);
    }

    private static EditorShellController CreateController(ViewportSimulationState state)
        => new(() => new System.Drawing.Point(10, 20), () => { }, _ => { }, () => { }, state);

    private static string SimEvent(string mode)
        => BridgeMessages.SerializeEvent(new EditorEvent(
            EditorEventTypes.SimulationStateChanged,
            JsonSerializer.SerializeToElement(new SimulationStateDto(mode, "Content/Assets/Scenes/Main.scene", null)),
            "test"));

    private sealed class TestSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; } = Query.Has<TransformComponent>();

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
        }
    }
}
