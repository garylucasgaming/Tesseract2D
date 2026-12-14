using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Properties;
using Editor.Backend.Session;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using GameComponent = Engine.Core.ECS.GameComponent;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the property command layer the React inspector consumes.
/// Values are DTO tokens; no live engine object may cross the command boundary.
/// </summary>
public sealed class PropertyCommandTests
{
    private const string EntityId = "11111111-1111-1111-1111-111111111111";
    private const string OtherEntityId = "22222222-2222-2222-2222-222222222222";

    [Fact]
    public async Task PropertyDescribeExposesConstructorDefaultValues()
    {
        var target = new PropertyCommandFixtureComponent { OnFire = new GameEvent() };
        var (dispatcher, _, _) = CreateDispatcher(target, id => id == EntityId ? target.gameObject : null);

        var described = await Dispatch(dispatcher, "property.describe", new { typeName = typeof(PropertyCommandFixtureComponent).FullName });
        Assert.True(described.Success);

        var fields = described.Output.GetProperty("fields").EnumerateArray()
            .ToDictionary(field => field.GetProperty("name").GetString()!, field => field);

        // Tokens use the same encoding as property.get on a default instance.
        Assert.Equal("7", fields["Health"].GetProperty("defaultValue").GetString());
        Assert.Equal("fixture", fields["Label"].GetProperty("defaultValue").GetString());
        Assert.Equal("Second", fields["Mode"].GetProperty("defaultValue").GetString());

        // Reference members default to null; the token is the empty-string
        // encoding property.get uses, never an invented id.
        Assert.Equal(string.Empty, fields["Target"].GetProperty("defaultValue").GetString());
    }

    [Fact]
    public async Task PropertyGetReturnsKindCompatibleTokensForEverySchemaField()
    {
        var target = new PropertyCommandFixtureComponent { OnFire = new GameEvent() };
        var (dispatcher, _, _) = CreateDispatcher(target, id => id == EntityId ? target.gameObject : null);

        var described = await Dispatch(dispatcher, "property.describe", new { typeName = typeof(PropertyCommandFixtureComponent).FullName });
        Assert.True(described.Success);

        var fields = described.Output.GetProperty("fields").EnumerateArray().ToArray();
        Assert.NotEmpty(fields);
        foreach (var field in fields)
        {
            var name = field.GetProperty("name").GetString()!;
            var kind = field.GetProperty("kind").GetString();

            var result = await Dispatch(dispatcher, "property.get", new
            {
                entityId = EntityId,
                componentTypeName = nameof(PropertyCommandFixtureComponent),
                propertyName = name,
            });

            Assert.True(result.Success, $"property.get failed for '{name}': {result.Error}");
            Assert.Equal(name, result.Output.GetProperty("name").GetString());
            Assert.Equal(kind, result.Output.GetProperty("kind").GetString());
            Assert.Equal(JsonValueKind.String, result.Output.GetProperty("value").ValueKind);
        }

        // Null-valued reference members must still return a kind-compatible token,
        // not a command failure.
        foreach (var propertyName in new[] { "Target", "Linked" })
        {
            var result = await Dispatch(dispatcher, "property.get", new
            {
                entityId = EntityId,
                componentTypeName = nameof(PropertyCommandFixtureComponent),
                propertyName,
            });

            Assert.True(result.Success, $"property.get failed for nullable '{propertyName}'.");
            Assert.Equal(string.Empty, result.Output.GetProperty("value").GetString());
        }
    }

    [Fact]
    public async Task PropertySetMarksDirtyOnlyWhenMutationSucceeds()
    {
        var target = new PropertyCommandFixtureComponent();
        var (dispatcher, published, dirty) = CreateDispatcher(target, _ => null);

        var rejected = await Dispatch(dispatcher, "property.set", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "Mode",
            rawValue = "NotAValue",
        });

        Assert.False(rejected.Success);
        Assert.DoesNotContain(EditorEventTypes.DirtyStateChanged, Events(rejected));
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(item => item.Type));
        Assert.False(dirty.IsDirty);
        Assert.Equal(PropertyCommandFixtureMode.Second, target.Mode);

        var accepted = await Dispatch(dispatcher, "property.set", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "Mode",
            rawValue = "First",
        });

        Assert.True(accepted.Success);
        Assert.Contains(EditorEventTypes.DirtyStateChanged, Events(accepted));
        Assert.True(dirty.IsDirty);
        Assert.Equal(PropertyCommandFixtureMode.First, target.Mode);
    }

    [Fact]
    public async Task PropertySetGameEventTargetClearsComponentAndMethod()
    {
        var target = new PropertyCommandFixtureComponent { OnFire = new GameEvent() };
        var first = new GameObject { Id = Guid.Parse(EntityId) };
        var second = new GameObject { Id = Guid.Parse(OtherEntityId) };
        var (dispatcher, _, _) = CreateDispatcher(target, id => id switch
        {
            EntityId => first,
            OtherEntityId => second,
            _ => null,
        });

        var componentType = typeof(PropertyCommandFixtureComponent).FullName!;

        // WinForms assigns target, component, then method in separate edits. Each
        // upstream change clears its downstream fields, even when stale segments
        // are supplied by the caller.
        var bound = await SetGameEvent(dispatcher, $"{EntityId}|{componentType}|FirstMethod");
        Assert.True(bound.Success);
        Assert.Same(first, target.OnFire!.TargetGameObject);
        Assert.Equal(string.Empty, target.OnFire.TargetComponentTypeName);
        Assert.Equal(string.Empty, target.OnFire.MethodName);

        var componentSelected = await SetGameEvent(dispatcher, $"{EntityId}|{componentType}|FirstMethod");
        Assert.True(componentSelected.Success);
        Assert.Equal(componentType, target.OnFire.TargetComponentTypeName);
        Assert.Equal(string.Empty, target.OnFire.MethodName);

        var methodSelected = await SetGameEvent(dispatcher, $"{EntityId}|{componentType}|FirstMethod");
        Assert.True(methodSelected.Success);
        Assert.Equal("FirstMethod", target.OnFire.MethodName);

        // A new target must discard the previous target's component and method.
        var rebound = await SetGameEvent(dispatcher, $"{OtherEntityId}|{componentType}|FirstMethod");
        Assert.True(rebound.Success);
        Assert.Same(second, target.OnFire!.TargetGameObject);
        Assert.Equal(string.Empty, target.OnFire.TargetComponentTypeName);
        Assert.Equal(string.Empty, target.OnFire.MethodName);

        // A component change on the same target discards only the method.
        var reselected = await SetGameEvent(dispatcher, $"{OtherEntityId}|{componentType}|FirstMethod");
        Assert.True(reselected.Success);
        Assert.Equal(componentType, target.OnFire.TargetComponentTypeName);
        Assert.Equal(string.Empty, target.OnFire.MethodName);

        var componentChanged = await SetGameEvent(
            dispatcher,
            $"{OtherEntityId}|{typeof(PropertyCommandOtherFixtureComponent).FullName}|FirstMethod");
        Assert.True(componentChanged.Success);
        Assert.Equal(typeof(PropertyCommandOtherFixtureComponent).FullName, target.OnFire!.TargetComponentTypeName);
        Assert.Equal(string.Empty, target.OnFire.MethodName);
    }

    [Fact]
    public async Task PropertySetGameObjectRoundTripsEntityReference()
    {
        var target = new PropertyCommandFixtureComponent();
        var referenced = new GameObject { Id = Guid.Parse(OtherEntityId) };
        var (dispatcher, _, _) = CreateDispatcher(target, id => id == OtherEntityId ? referenced : null);

        // Set accepts the GUID string the getter produces.
        var set = await Dispatch(dispatcher, "property.set", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "Target",
            rawValue = OtherEntityId,
        });
        Assert.True(set.Success, set.Error);
        Assert.Same(referenced, target.Target);

        // Get returns the GUID string again.
        var get = await Dispatch(dispatcher, "property.get", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "Target",
        });
        Assert.True(get.Success);
        Assert.Equal(OtherEntityId, get.Output.GetProperty("value").GetString());

        // Empty text clears the reference.
        var cleared = await Dispatch(dispatcher, "property.set", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "Target",
            rawValue = string.Empty,
        });
        Assert.True(cleared.Success, cleared.Error);
        Assert.Null(target.Target);
    }

    [Fact]
    public async Task PropertyGetExposesOnlyDeclaredPublicVoidZeroParameterMethods()
    {
        var target = new PropertyCommandFixtureComponent { OnFire = new GameEvent() };
        var (dispatcher, _, _) = CreateDispatcher(target, _ => null);

        var result = await Dispatch(dispatcher, "property.get", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "OnFire",
            gameEventComponentTypeName = typeof(PropertyCommandFixtureComponent).FullName,
        });

        Assert.True(result.Success);
        Assert.Equal("gameEvent", result.Output.GetProperty("kind").GetString());
        var choices = result.Output.GetProperty("methodChoices").EnumerateArray()
            .Select(item => item.GetString())
            .ToArray();
        Assert.Contains("FirstMethod", choices);
        Assert.Contains("SecondMethod", choices);
        Assert.DoesNotContain("ReturnsValue", choices);
        Assert.DoesNotContain("TakesParameter", choices);
        Assert.DoesNotContain("HiddenMethod", choices);
        Assert.DoesNotContain("StaticMethod", choices);
        Assert.DoesNotContain("InheritedMethod", choices);
    }

    private static Task<CommandResult> SetGameEvent(CommandDispatcher dispatcher, string token)
        => Dispatch(dispatcher, "property.set", new
        {
            entityId = EntityId,
            componentTypeName = nameof(PropertyCommandFixtureComponent),
            propertyName = "OnFire",
            rawValue = token,
        });

    private static async Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => await dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static string[] Events(CommandResult result)
        => result.Events.Select(item => item.Type).ToArray();

    private static (
        CommandDispatcher Dispatcher,
        List<EditorEvent> Published,
        DirtyState Dirty) CreateDispatcher(
            object? target,
            Func<string, GameObject?> entityResolver)
    {
        var catalog = new CommandCatalog();
        var eventBus = new EventBus();
        var service = new PropertySchemaService(entityResolver);
        PropertyCommands.Register(
            catalog,
            service,
            (_, componentTypeName) => string.Equals(
                componentTypeName,
                nameof(PropertyCommandFixtureComponent),
                StringComparison.OrdinalIgnoreCase)
                ? target
                : null,
            entityResolver);

        var published = new List<EditorEvent>();
        eventBus.Subscribe(published.Add);
        var dirty = new DirtyState(eventBus);
        return (new CommandDispatcher(catalog, eventBus, dirty, new UndoStack()), published, dirty);
    }
}

public enum PropertyCommandFixtureMode
{
    First,
    Second,
}

public abstract class PropertyCommandFixtureBase : GameComponent
{
    public void InheritedMethod()
    {
    }
}

public sealed class PropertyCommandFixtureComponent : PropertyCommandFixtureBase
{
    public int Health { get; set; } = 7;

    public string Label { get; set; } = "fixture";

    public PropertyCommandFixtureMode Mode { get; set; } = PropertyCommandFixtureMode.Second;

    public GameObject? Target { get; set; }

    public PropertyCommandOtherFixtureComponent? Linked { get; set; }

    public GameEvent? OnFire { get; set; } = new();

    public void FirstMethod()
    {
    }

    public void SecondMethod()
    {
    }

    public int ReturnsValue() => 0;

    public void TakesParameter(int value)
    {
    }

    private void HiddenMethod()
    {
    }

    public static void StaticMethod()
    {
    }
}

public sealed class PropertyCommandOtherFixtureComponent : GameComponent
{
    public void FirstMethod()
    {
    }
}
