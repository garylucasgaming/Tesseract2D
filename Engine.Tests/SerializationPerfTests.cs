using Engine.Core.ECS;
using Engine.Core.Serialization;
using System.Linq;
using Xunit;

namespace Engine.Tests;

// BF30 — serialization perf batch: per-type reflection metadata cache, $ref
// dispatch dictionary, load fast path, and registry-flag system filtering.
public class SerializationPerfTests
{
    // Public top-level so TypeResolver can resolve it by name on import.
    public sealed class EnableProbeComponent : GameComponent
    {
        public int EnabledCount { get; private set; }

        public override void OnEnabled() => EnabledCount++;
    }

    public sealed class SelfAddingProbeComponent : GameComponent
    {
        public int EnabledCount { get; private set; }

        public GameComponent? AutoAdded { get; private set; }

        public override void OnEnabled()
        {
            EnabledCount++;
            // Reproduces the AnimationComponent auto-add case: an enable hook
            // registers another component before the DTO's own entry imports.
            AutoAdded = new OtherFixtureComponent();
            gameObject?.AddComponent(AutoAdded);
        }
    }

    [Fact]
    public void ExportPreservesFieldThenPropertyOrder()
    {
        var component = new PrimitiveFixtureComponent
        {
            Count = 1,
            Label = "x",
            Kind = FixtureKind.Beta,
            Position = new Microsoft.Xna.Framework.Vector2(1, 2),
            Items = { "a" }
        };

        var exported = ComponentSerializer.ExportComponent(component);

        // Fields in metadata order, then properties — the order the uncached
        // GetFields/GetProperties passes produced, so YAML output is unchanged.
        Assert.Equal(new[] { "Count", "Kind", "Position", "Items", "Label" }, exported.Keys.ToArray());
        Assert.False(exported.ContainsKey("Skipped"));
    }

    [Fact]
    public void GameObjectRefResolvesUnderCanonicalFullName()
    {
        var target = new GameObject { Name = "Target" };
        var source = new ReferenceFixtureComponent();
        var state = new Dictionary<string, object>
        {
            ["TargetObject"] = new Dictionary<string, string>
            {
                ["$ref"] = typeof(GameObject).FullName!,
                ["Id"] = target.Id.ToString()
            }
        };

        ComponentSerializer.ResolveComponentReferences(
            source, state, new Dictionary<Guid, GameObject> { [target.Id] = target });

        Assert.Same(target, source.TargetObject);
    }

    [Theory]
    [InlineData("GameObject")]     // legacy short name (BF13)
    [InlineData("gameobject")]     // case-insensitive legacy match
    [InlineData("GAMEOBJECT")]
    public void GameObjectRefResolvesUnderLegacyShortNames(string refName)
    {
        var target = new GameObject { Name = "Target" };
        var source = new ReferenceFixtureComponent();
        var state = new Dictionary<string, object>
        {
            ["TargetObject"] = new Dictionary<string, string>
            {
                ["$ref"] = refName,
                ["Id"] = target.Id.ToString()
            }
        };

        ComponentSerializer.ResolveComponentReferences(
            source, state, new Dictionary<Guid, GameObject> { [target.Id] = target });

        Assert.Same(target, source.TargetObject);
    }

    [Fact]
    public void UnknownRefKindLeavesMemberUnresolved()
    {
        var target = new GameObject { Name = "Target" };
        var source = new ReferenceFixtureComponent();
        var state = new Dictionary<string, object>
        {
            ["TargetObject"] = new Dictionary<string, string>
            {
                ["$ref"] = "not-a-known-ref",
                ["Id"] = target.Id.ToString()
            }
        };

        ComponentSerializer.ResolveComponentReferences(
            source, state, new Dictionary<Guid, GameObject> { [target.Id] = target });

        Assert.Null(source.TargetObject);
    }

    [Fact]
    public void ImportUsesFastPathAndStillFiresEnableHook()
    {
        var dto = new EntityDataDto
        {
            Name = "fast-path",
            Id = Guid.NewGuid().ToString(),
            ParentId = string.Empty,
            Components =
            {
                [nameof(EnableProbeComponent)] = new Dictionary<string, object>()
            }
        };

        var go = GameObjectSerializer.ImportGameObject(dto);
        var probe = (EnableProbeComponent)go.Components[typeof(EnableProbeComponent)];

        // Component registered directly into the table (no AddComponent) but
        // the enable hook still fired through the isEnabled setter.
        Assert.True(probe.isEnabled);
        Assert.Equal(1, probe.EnabledCount);
        Assert.Same(go, probe.gameObject);
    }

    [Fact]
    public void ImportReplacesAutoAddedDuplicateAndEnablesIt()
    {
        var dto = new EntityDataDto
        {
            Name = "duplicate-import",
            Id = Guid.NewGuid().ToString(),
            ParentId = string.Empty,
            Components =
            {
                [nameof(SelfAddingProbeComponent)] = new Dictionary<string, object>(),
                [nameof(OtherFixtureComponent)] = new Dictionary<string, object>()
            }
        };

        var go = GameObjectSerializer.ImportGameObject(dto);

        // The DTO's own entry replaced the auto-added instance, exactly like
        // the old duplicate branch.
        Assert.Equal(1, go.Components.Values.Count(c => c is OtherFixtureComponent));
        var replaced = (OtherFixtureComponent)go.Components[typeof(OtherFixtureComponent)];
        Assert.True(replaced.isEnabled);
        Assert.Same(go, replaced.gameObject);
        // Enable hooks on the importing component still ran exactly once.
        Assert.Equal(1, go.GetComponent<SelfAddingProbeComponent>()!.EnabledCount);
        Assert.NotNull(go.GetComponent<SelfAddingProbeComponent>()!.AutoAdded);
    }

    [Fact]
    public void NormalAddComponentStillFiresRegistrationEvent()
    {
        // The import fast path skips GameObject.OnComponentAdded deliberately;
        // the runtime AddComponent path must keep firing it.
        var go = new GameObject();
        GameComponent? received = null;
        go.OnComponentAdded += (owner, component) => received = component;

        var component = new EnableProbeComponent();
        go.AddComponent(component);

        Assert.Same(component, received);
        Assert.True(component.isEnabled);
        Assert.Equal(1, component.EnabledCount);
    }
}
