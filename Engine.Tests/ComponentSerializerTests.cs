using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

public class ComponentSerializerTests
{
    [Fact]
    public void SupportedValueKindsRoundTrip()
    {
        var source = new PrimitiveFixtureComponent
        {
            Count = 7,
            Label = "hello",
            Kind = FixtureKind.Beta,
            Position = new Vector2(12.5f, -3f)
        };

        var exported = ComponentSerializer.ExportComponent(source);

        Assert.Equal(7, Convert.ToInt32(exported["Count"]));
        Assert.Equal("hello", exported["Label"]);
        Assert.Equal("Beta", exported["Kind"]);
        Assert.IsType<Dictionary<string, float>>(exported["Position"]);
        Assert.False(exported.ContainsKey("Skipped"));

        var target = new PrimitiveFixtureComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(7, target.Count);
        Assert.Equal("hello", target.Label);
        Assert.Equal(FixtureKind.Beta, target.Kind);
        Assert.Equal(new Vector2(12.5f, -3f), target.Position);
    }

    [Fact]
    public void ReferencePayloadsResolveAgainstIdMap()
    {
        var first = new GameObject { Name = "First" };
        var second = new GameObject { Name = "Second" };
        var secondComponent = new PrimitiveFixtureComponent();
        second.AddComponent(secondComponent);

        var source = new ReferenceFixtureComponent
        {
            TargetObject = second,
            TargetComponent = secondComponent,
            Targets = new List<GameObject> { first, second },
            OnActivate = new GameEvent
            {
                TargetGameObject = second,
                TargetComponentTypeName = nameof(PrimitiveFixtureComponent),
                MethodName = "Ping"
            }
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var target = new ReferenceFixtureComponent();
        var idMap = new Dictionary<Guid, GameObject>
        {
            [first.Id] = first,
            [second.Id] = second
        };

        ComponentSerializer.ImportComponent(target, exported);
        ComponentSerializer.ResolveComponentReferences(target, exported, idMap);

        Assert.Same(second, target.TargetObject);
        Assert.Same(secondComponent, target.TargetComponent);
        Assert.Equal(2, target.Targets.Count);
        Assert.Same(first, target.Targets[0]);
        Assert.Same(second, target.Targets[1]);
        Assert.NotNull(target.OnActivate);
        Assert.Same(second, target.OnActivate.TargetGameObject);
        Assert.Equal(nameof(PrimitiveFixtureComponent), target.OnActivate.TargetComponentTypeName);
        Assert.Equal("Ping", target.OnActivate.MethodName);
    }

    // Regression: the old Convert.ChangeType probe threw a first-chance
    // InvalidCastException for every Guid member on every component (both the
    // string and non-IConvertible payload variants) which the per-member catch
    // swallowed — an exception storm during Database/TileMap/Scene loads.
    [Fact]
    public void GuidMemberImportParsesStringFormWithoutExceptions()
    {
        var id = Guid.NewGuid();
        var source = new FixtureTileDataComponent { AssetID = id, DisplayName = "row" };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal(id.ToString(), exported["AssetID"]);

        var target = new FixtureTileDataComponent { AssetID = Guid.NewGuid() };
        ComponentSerializer.ImportComponent(target, exported);
        Assert.Equal(id, target.AssetID);
        Assert.Equal("row", target.DisplayName);

        // Direct helper: the happy path throws no exception (previously
        // Convert.ChangeType(string, typeof(Guid)) always threw).
        Assert.True(ComponentSerializer.ImportValue(typeof(Guid), id.ToString(), out var parsed));
        Assert.Equal(id, parsed);
        Assert.True(ComponentSerializer.ImportValue(typeof(Guid), id, out var direct));
        Assert.Equal(id, direct);
    }

    [Fact]
    public void MalformedGuidMemberFailsWithoutException()
    {
        var fallback = Guid.NewGuid();
        var target = new FixtureTileDataComponent { AssetID = fallback };

        // Malformed value: member is skipped, identical to the old
        // throw-and-swallow recovery path (no value is written).
        ComponentSerializer.ImportComponent(
            target,
            new Dictionary<string, object> { ["AssetID"] = "not-a-guid" });
        Assert.Equal(fallback, target.AssetID);

        Assert.False(ComponentSerializer.ImportValue(typeof(Guid), "not-a-guid", out var skipped));
        Assert.Null(skipped);

        // Non-IConvertible payload (reference dictionary) for a Guid member:
        // previously "Object must implement IConvertible"; now no exception.
        var refPayload = new Dictionary<string, string>
        {
            ["$ref"] = typeof(Engine.Core.ECS.GameObject).FullName!,
            ["Id"] = Guid.NewGuid().ToString()
        };
        Assert.False(ComponentSerializer.ImportValue(typeof(Guid), refPayload, out var refSkipped));
        Assert.Null(refSkipped);

        // Null raw: matches the old ChangeType(null, T) -> null path.
        Assert.True(ComponentSerializer.ImportValue(typeof(Guid), null!, out var nullValue));
        Assert.Null(nullValue);
    }

    [Fact]
    public void ScriptLifecycleFlagIsNotExportedAndStaleImportIsIgnored()
    {
        // Runtime-only lifecycle state must never reach disk: a pre-[Ignore]
        // build persisted hasStarted:true into saved scenes, which made the
        // next play session skip ScriptComponent.Start entirely ("already
        // won" scenes). Export skips it...
        var started = new ScriptComponent { hasStarted = true };
        var exported = ComponentSerializer.ExportComponent(started);
        Assert.False(exported.ContainsKey("hasStarted"));

        // ...and a stale key left in an old file must not apply on import:
        // the flag stays false so Start() runs again on the next play.
        var fresh = new ScriptComponent();
        ComponentSerializer.ImportComponent(
            fresh,
            new Dictionary<string, object> { ["hasStarted"] = true });
        Assert.False(fresh.hasStarted);
    }
}
