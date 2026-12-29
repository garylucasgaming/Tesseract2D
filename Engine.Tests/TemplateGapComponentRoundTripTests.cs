using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Serialization coverage for the template-gap components: the
/// inspector-authored settings survive a GameObject round trip through
/// <see cref="GameObjectSerializer"/>, and the system-owned runtime state
/// (getter-only members) is never exported.
/// </summary>
public class TemplateGapComponentRoundTripTests
{
    [Fact]
    public void OneWayPlatformComponent_RoundTrips()
    {
        var source = new GameObject { Name = "Platform" };
        source.AddComponent(new OneWayPlatformComponent { PlatformNormal = new Vector2(0.6f, -0.8f) });

        var imported = GameObjectSerializer.ImportGameObject(GameObjectSerializer.ExportGameObject(source));
        var restored = imported.GetComponent<OneWayPlatformComponent>();

        Assert.NotNull(restored);
        Assert.Equal(0.6f, restored.PlatformNormal.X, 3);
        Assert.Equal(-0.8f, restored.PlatformNormal.Y, 3);
    }

    [Fact]
    public void PathFollowerComponent_SettingsRoundTrip_RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "Mover" };
        source.AddComponent(new TransformComponent());
        source.AddComponent(new PathFollowerComponent
        {
            MoveSpeed = 77.5f,
            LoopMode = PathLoopMode.PingPong,
            PauseAtWaypoint = 1.5f,
            ArrivalEpsilon = 2f,
            AbsolutePath = true,
            Waypoints = new List<Vector2> { new(1f, 2f), new(3f, 4f) },
        });
        var follower = source.GetComponent<PathFollowerComponent>()!;

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exported = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(PathFollowerComponent)]);

        foreach(var runtimeKey in new[] { "CurrentWaypointIndex", "IsMoving", "Completed", "PathOrigin" })
            Assert.False(exported.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<PathFollowerComponent>();

        Assert.NotNull(restored);
        Assert.Equal(77.5f, restored.MoveSpeed);
        Assert.Equal(PathLoopMode.PingPong, restored.LoopMode);
        Assert.Equal(1.5f, restored.PauseAtWaypoint);
        Assert.Equal(2f, restored.ArrivalEpsilon);
        Assert.True(restored.AbsolutePath);

        // List<Vector2> members resolve item-by-item in the scene-load pass 2;
        // run it here exactly like the loader does.
        var state = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(PathFollowerComponent)]);
        ComponentSerializer.ResolveComponentReferences(restored, state, new Dictionary<Guid, GameObject>());

        Assert.Equal(2, restored.Waypoints.Count);
        Assert.Equal(new Vector2(1f, 2f), restored.Waypoints[0]);
        Assert.Equal(new Vector2(3f, 4f), restored.Waypoints[1]);

        // Runtime state resets to fresh defaults on load.
        Assert.Equal(0, restored.CurrentWaypointIndex);
        Assert.False(restored.IsMoving);
        Assert.False(restored.Completed);
    }

    [Fact]
    public void InteractionComponent_SettingsRoundTrip_RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "NPC" };
        source.AddComponent(new InteractionComponent
        {
            Radius = 64f,
            InteractAction = "Talk",
            Prompt = "Press E to talk",
            OneShot = true,
            OnInteract = new GameEvent { TargetGameObject = source, TargetComponentTypeName = "Foo", MethodName = "Bar" },
        });
        var interaction = source.GetComponent<InteractionComponent>()!;

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exported = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(InteractionComponent)]);

        foreach(var runtimeKey in new[] { "InRange", "LastInteractor" })
            Assert.False(exported.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");

        // The GameEvent payload exports as a $ref dictionary with the target
        // component/method (the same shape the scene loader re-resolves).
        var exportedEvent = Assert.IsType<Dictionary<string, object>>(exported["OnInteract"]);
        Assert.Equal("Foo", exportedEvent["TargetComponentTypeName"]);
        Assert.Equal("Bar", exportedEvent["MethodName"]);

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<InteractionComponent>();

        Assert.NotNull(restored);
        Assert.Equal(64f, restored.Radius);
        Assert.Equal("Talk", restored.InteractAction);
        Assert.Equal("Press E to talk", restored.Prompt);
        Assert.True(restored.OneShot);

        // Reference members resolve in the scene-load pass 2; run it here
        // with the imported graph's entity map (the event targets this same
        // entity, whose Id survives the round trip).
        var state = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(InteractionComponent)]);
        var idMap = new Dictionary<Guid, GameObject> { { imported.Id, imported } };
        ComponentSerializer.ResolveComponentReferences(restored, state, idMap);

        Assert.NotNull(restored.OnInteract);
        Assert.Equal("Bar", restored.OnInteract!.MethodName);
        Assert.Equal(imported, restored.OnInteract.TargetGameObject);
    }

    [Fact]
    public void DragDropComponents_SettingsRoundTrip_RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "Card" };
        source.AddComponent(new UIDragDropComponent());
        source.AddComponent(new UIDropTargetComponent { });

        var dragExported = Assert.IsType<Dictionary<string, object>>(
            GameObjectSerializer.ExportGameObject(source).Components[nameof(UIDragDropComponent)]);
        var dropExported = Assert.IsType<Dictionary<string, object>>(
            GameObjectSerializer.ExportGameObject(source).Components[nameof(UIDropTargetComponent)]);

        foreach(var runtimeKey in new[] { "IsDragging", "LastDropTarget" })
            Assert.False(dragExported.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");
        Assert.False(dropExported.ContainsKey("LastDraggedElement"), "runtime state 'LastDraggedElement' must not be serialized");

        var imported = GameObjectSerializer.ImportGameObject(GameObjectSerializer.ExportGameObject(source));
        Assert.NotNull(imported.GetComponent<UIDragDropComponent>());
        Assert.NotNull(imported.GetComponent<UIDropTargetComponent>());
    }

    [Fact]
    public void RaycastViewComponent_SettingsRoundTrip()
    {
        // Doc 29 §3: pure projection/atmosphere data — no runtime state to
        // withhold, everything inspector-authored round-trips as-is.
        var source = new GameObject { Name = "RayCam" };
        source.AddComponent(new TransformComponent());
        source.AddComponent(new RaycastViewComponent
        {
            FovDegrees = 75f,
            ViewDistance = 640f,
            ResolutionScale = 0.5f,
            ViewYawRadians = 1.25f,
            Pitch = 0.35f,
            DistanceShading = 0.6f,
            EyeHeight = 24f,
            MaxStepUp = 12f,
            SkyColor = new Microsoft.Xna.Framework.Vector4(0.1f, 0.2f, 0.3f, 1f),
            EnableLighting = true,
        });

        var dto = GameObjectSerializer.ExportGameObject(source);
        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<RaycastViewComponent>();

        Assert.NotNull(restored);
        Assert.Equal(75f, restored!.FovDegrees, 3);
        Assert.Equal(640f, restored.ViewDistance, 3);
        Assert.Equal(0.5f, restored.ResolutionScale, 3);
        Assert.Equal(1.25f, restored.ViewYawRadians, 3);
        Assert.Equal(0.35f, restored.Pitch, 3);
        Assert.Equal(0.6f, restored.DistanceShading, 3);
        Assert.Equal(24f, restored.EyeHeight, 3);
        Assert.Equal(12f, restored.MaxStepUp, 3);
        Assert.Equal(new Microsoft.Xna.Framework.Vector4(0.1f, 0.2f, 0.3f, 1f), restored.SkyColor);
        Assert.True(restored.EnableLighting);
    }

    [Fact]
    public void TransformComponent_ZAndBodyHeight_RoundTrip_TweenStateIsNotExported()
    {
        var source = new GameObject { Name = "Mover" };
        source.AddComponent(new TransformComponent
        {
            WorldPosition = new Vector2(10f, 20f),
            Z = 12.5f,
            BodyHeight = 48f,
        });
        var transform = source.GetComponent<TransformComponent>()!;
        transform.SetZTweenTarget(24f);

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exported = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(TransformComponent)]);
        Assert.Equal(12.5f, Convert.ToSingle(exported["Z"]), 3);
        Assert.Equal(48f, Convert.ToSingle(exported["BodyHeight"]), 3);
        Assert.False(exported.ContainsKey("IsZTweening"));
        Assert.False(exported.ContainsKey("ZTweenTarget"));

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<TransformComponent>()!;
        Assert.Equal(12.5f, restored.Z, 3);
        Assert.Equal(48f, restored.BodyHeight, 3);
        Assert.False(restored.IsZTweening);

        // Defaults for flat 2D scenes.
        var defaults = new TransformComponent();
        Assert.Equal(0f, defaults.Z);
        Assert.Equal(32f, defaults.BodyHeight);
    }

    [Fact]
    public void RaycastCameraComponent_RoundTripsFlattenedAndBaseFields()
    {
        // The integrated camera: its own raycast fields flatten onto the
        // concrete type, while the inherited GameCameraComponent properties
        // serialize through the same public-property pass.
        var source = new GameObject { Name = "RayCam" };
        source.AddComponent(new TransformComponent());
        source.AddComponent(new RaycastCameraComponent
        {
            Offset = new Vector2(0f, 16f),
            FovDegrees = 75f,
            ViewDistance = 640f,
            ResolutionScale = 0.5f,
            ViewYawRadians = 1.25f,
            Pitch = -0.4f,
            DistanceShading = 0.6f,
            EyeHeight = 32f,
            MaxStepUp = 10f,
            SkyColor = new Microsoft.Xna.Framework.Vector4(0.04f, 0.05f, 0.1f, 1f),
            EnableLighting = true,
        });

        var dto = GameObjectSerializer.ExportGameObject(source);
        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<RaycastCameraComponent>();

        Assert.NotNull(restored);
        Assert.Equal(new Vector2(0f, 16f), restored!.Offset);
        Assert.Equal(75f, restored.FovDegrees, 3);
        Assert.Equal(640f, restored.ViewDistance, 3);
        Assert.Equal(0.5f, restored.ResolutionScale, 3);
        Assert.Equal(1.25f, restored.ViewYawRadians, 3);
        Assert.Equal(-0.4f, restored.Pitch, 3);
        Assert.Equal(0.6f, restored.DistanceShading, 3);
        Assert.Equal(32f, restored.EyeHeight, 3);
        Assert.Equal(10f, restored.MaxStepUp, 3);
        Assert.Equal(new Microsoft.Xna.Framework.Vector4(0.04f, 0.05f, 0.1f, 1f), restored.SkyColor);
        Assert.True(restored.EnableLighting);
    }
}
