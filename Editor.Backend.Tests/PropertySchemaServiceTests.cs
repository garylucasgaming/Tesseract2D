using System.ComponentModel;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Properties;
using Editor.Backend.Session;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class PropertySchemaServiceTests
{
    private const string EntityId = "11111111-1111-1111-1111-111111111111";

    private readonly PropertySchemaService _service = new();

    [Fact]
    public void DescribeKnownComponentExposesOneFieldPerSupportedPublicMember()
    {
        var schema = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!);

        Assert.Equal(
            new[]
            {
                "Health",
                "Initial",
                "IsActive",
                "Label",
                "Linked",
                "Mode",
                "OnFire",
                "Position",
                "Target",
                "Values",
            },
            schema.Fields.Select(field => field.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.All(schema.Fields, field =>
        {
            Assert.True(field.Browsable);
            Assert.False(field.ReadOnly);
        });
    }

    [Fact]
    public void DescribeHidesBrowsableFalseAndDatabaseIgnoreMembers()
    {
        var schema = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!);

        Assert.DoesNotContain(schema.Fields, field => field.Name == "HiddenByBrowsable");
        Assert.DoesNotContain(schema.Fields, field => field.Name == "HiddenByDatabaseIgnore");
        Assert.DoesNotContain(schema.Fields, field => field.Name == "ReadOnlyValue");
    }

    [Fact]
    public void DescribeConditionPickerModeAddsGetOnlyAndInspectorHiddenMembers()
    {
        // The condition-picker mode (includeReadOnly) lifts the two
        // Inspector-only exclusions — get-only properties and [HideInInspector]
        // members — so read-only runtime state like StateComponent.CurrentState
        // is selectable as a condition source. The default describe keeps them
        // hidden, so the Inspector's rendering is unchanged.
        var picker = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!, includeReadOnly: true);

        Assert.Contains(picker.Fields, field => field.Name == "ReadOnlyValue" && field.ReadOnly);
        Assert.Contains(picker.Fields, field => field.Name == "HiddenByInspector");

        var strict = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!);
        Assert.DoesNotContain(strict.Fields, field => field.Name == "ReadOnlyValue");
        Assert.DoesNotContain(strict.Fields, field => field.Name == "HiddenByInspector");
    }

    [Fact]
    public void DescribeAssignsDistinctKindsForSupportedValueKinds()
    {
        var schema = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!);
        var fields = schema.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal);

        Assert.Equal("number", fields["Health"].Kind);
        Assert.Equal("string", fields["Initial"].Kind);
        Assert.Equal("boolean", fields["IsActive"].Kind);
        Assert.Equal("string", fields["Label"].Kind);
        Assert.Equal("enum", fields["Mode"].Kind);
        Assert.Equal("vector2", fields["Position"].Kind);
        Assert.Equal("collection", fields["Values"].Kind);
        Assert.Equal("gameObject", fields["Target"].Kind);
        Assert.Equal("component", fields["Linked"].Kind);
        Assert.Equal("gameEvent", fields["OnFire"].Kind);
        Assert.Equal(new[] { "First", "Second" }, fields["Mode"].AllowedValues);
        Assert.Equal(9, fields.Values.Select(field => field.Kind).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void GetValueReturnsAStableTokenAndCurrentCollectionCount()
    {
        var target = new PropertySchemaFixtureComponent();

        var mode = _service.GetValue(target, "Mode");
        var position = _service.GetValue(target, "Position");
        var values = _service.GetValue(target, "Values");

        Assert.NotNull(mode);
        Assert.Equal("enum", mode!.Kind);
        Assert.Equal("Second", mode.Value);
        Assert.NotNull(position);
        Assert.Equal("vector2", position!.Kind);
        Assert.Equal("1,2", position.Value);
        Assert.NotNull(values);
        Assert.Equal("collection", values!.Kind);
        Assert.Equal(2, values.Count);
    }

    [Fact]
    public void CollectionValueExposesEditableElementTokens()
    {
        var target = new PropertySchemaFixtureComponent();

        var values = _service.GetValue(target, "Values");

        Assert.NotNull(values);
        Assert.Equal(new[] { "1", "2" }, values!.Items);
    }

    [Fact]
    public void TrySetValueParsesCommaSeparatedNumericCollections()
    {
        var target = new PropertySchemaFixtureComponent();

        Assert.True(_service.TrySetValue(target, "Values", "0, 1, 2, 3", out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(new List<int> { 0, 1, 2, 3 }, target.Values);
    }

    [Fact]
    public void TrySetValueRejectsNonNumericCollectionTokensWithoutMutating()
    {
        var target = new PropertySchemaFixtureComponent();

        Assert.False(_service.TrySetValue(target, "Values", "a,b", out var error));
        Assert.Contains("Cannot convert", error, StringComparison.Ordinal);
        Assert.Equal(new List<int> { 1, 2 }, target.Values);
    }

    [Fact]
    public void TrySetValueAcceptsEmptyCollectionTextAsAnEmptyList()
    {
        var target = new PropertySchemaFixtureComponent();

        Assert.True(_service.TrySetValue(target, "Values", "", out var error));
        Assert.Equal(string.Empty, error);
        Assert.Empty(target.Values);
    }

    [Fact]
    public void TrySetValueParsesValidEnumAndNumberText()
    {
        var target = new PropertySchemaFixtureComponent();

        Assert.True(_service.TrySetValue(target, "Mode", "First", out var enumError));
        Assert.Equal(string.Empty, enumError);
        Assert.Equal(PropertySchemaFixtureMode.First, target.Mode);

        Assert.True(_service.TrySetValue(target, "Health", "13", out var numberError));
        Assert.Equal(string.Empty, numberError);
        Assert.Equal(13, target.Health);

        Assert.True(_service.TrySetValue(target, "Initial", "B", out var charError));
        Assert.Equal(string.Empty, charError);
        Assert.Equal('B', target.Initial);
    }

    [Fact]
    public void TrySetValueRejectsInvalidEnumTextWithReadableError()
    {
        var target = new PropertySchemaFixtureComponent();

        var accepted = _service.TrySetValue(target, "Mode", "NotAValue", out var error);

        Assert.False(accepted);
        Assert.Contains("Mode", error, StringComparison.Ordinal);
        Assert.Contains("NotAValue", error, StringComparison.Ordinal);
        Assert.Equal(PropertySchemaFixtureMode.Second, target.Mode);
    }

    [Fact]
    public void TrySetValueRejectsInvalidNumberTextWithReadableError()
    {
        var target = new PropertySchemaFixtureComponent();

        var accepted = _service.TrySetValue(target, "Health", "not-a-number", out var error);

        Assert.False(accepted);
        Assert.Contains("Health", error, StringComparison.Ordinal);
        Assert.Contains("not-a-number", error, StringComparison.Ordinal);
        Assert.Equal(7, target.Health);
    }

    [Fact]
    public void DescribeMergesSliderWidgetAndConstraintsFromRange()
    {
        var schema = _service.GetSchema(typeof(Engine.Core.ECS.Components.GameCameraComponent).FullName!);
        var zoom = schema.Fields.Single(field => field.Name == nameof(Engine.Core.ECS.Components.GameCameraComponent.Zoom));

        Assert.Equal("slider", zoom.Widget);
        Assert.NotNull(zoom.Constraints);
        Assert.Equal(0.1d, zoom.Constraints!.Min!.Value, 5);
        Assert.Equal(8d, zoom.Constraints.Max!.Value, 5);
        Assert.Equal(0.05d, zoom.Constraints.Step!.Value, 5);
        Assert.Equal(2, zoom.Constraints.Precision);
    }

    [Fact]
    public void DescribeMergesEntityHeaderAndShowIfFromAnnotations()
    {
        var entitySchema = _service.GetSchema(typeof(GameObject).FullName!);
        var name = entitySchema.Fields.Single(field => field.Name == nameof(GameObject.Name));
        Assert.Equal("Entity", name.Layout?.Header);

        var camera = _service.GetSchema(typeof(Engine.Core.ECS.Components.GameCameraComponent).FullName!);
        var limitLeft = camera.Fields.Single(field => field.Name == "LimitLeft");
        Assert.NotNull(limitLeft.ShowIf);
        Assert.Contains(
            limitLeft.ShowIf!,
            condition => condition.MemberName == nameof(Engine.Core.ECS.Components.GameCameraComponent.LimitEnabled));
    }

    [Fact]
    public void DescribeMergesAssetReferenceAndHelpBoxFromAnnotations()
    {
        var audio = _service.GetSchema(typeof(Engine.Core.ECS.Components.AudioComponent).FullName!);
        var soundPath = audio.Fields.Single(field => field.Name == nameof(Engine.Core.ECS.Components.AudioComponent.SoundPath));

        Assert.NotNull(soundPath.References);
        Assert.Contains("SoundEffect", soundPath.References!.AssetType, StringComparison.Ordinal);
        Assert.NotEmpty(soundPath.Layout?.HelpBoxes ?? Array.Empty<PropertyHelpBoxDto>());
    }

    [Fact]
    public void DescribeMergesReadOnlyLayoutFromAnnotations()
    {
        var prefab = _service.GetSchema(typeof(Engine.Core.ECS.Components.PrefabInstanceComponent).FullName!);
        var prefabId = prefab.Fields.Single(field => field.Name == nameof(Engine.Core.ECS.Components.PrefabInstanceComponent.PrefabId));

        Assert.True(prefabId.Layout?.ReadOnly);
        Assert.NotEmpty(prefabId.Layout!.HelpBoxes ?? Array.Empty<PropertyHelpBoxDto>());
    }

    [Fact]
    public void DescribeExcludesMembersMarkedOnlyHideInInspector()
    {
        var schema = _service.GetSchema(typeof(PropertySchemaFixtureComponent).FullName!);

        Assert.DoesNotContain(schema.Fields, field => field.Name == "HiddenByInspector");
    }

    [Fact]
    public void FlagsEnumRoundTripsAsANumericBitmask()
    {
        var target = new FlagsSchemaFixtureComponent();
        var schema = _service.GetSchema(typeof(FlagsSchemaFixtureComponent).FullName!);
        var layers = schema.Fields.Single(field => field.Name == nameof(FlagsSchemaFixtureComponent.Layers));

        Assert.Equal(new[] { "None", "First", "Second" }, layers.AllowedValues);
        Assert.Equal(new long[] { 0, 1, 2 }, layers.AllowedValueFlags);
        Assert.True(_service.TrySetValue(target, nameof(FlagsSchemaFixtureComponent.Layers), "3", out _));
        Assert.Equal(PropertySchemaFixtureFlags.First | PropertySchemaFixtureFlags.Second, target.Layers);
        Assert.Equal("3", _service.GetValue(target, nameof(FlagsSchemaFixtureComponent.Layers))!.Value);
    }

    [Fact]
    public async Task PropertyDescribeCommandReturnsTheComponentSchema()
    {
        var (dispatcher, _) = CreateDispatcher(new PropertySchemaFixtureComponent());

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "property.describe",
            JsonSerializer.SerializeToElement(new { typeName = typeof(PropertySchemaFixtureComponent).FullName })));

        Assert.True(result.Success);
        Assert.Equal(typeof(PropertySchemaFixtureComponent).FullName, result.Output.GetProperty("typeName").GetString());
        Assert.Contains(
            result.Output.GetProperty("fields").EnumerateArray(),
            field => field.GetProperty("name").GetString() == "Health" && field.GetProperty("kind").GetString() == "number");
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task PropertyGetCommandReadsTheResolvedLiveTarget()
    {
        var target = new PropertySchemaFixtureComponent();
        var (dispatcher, _) = CreateDispatcher(target);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "property.get",
            JsonSerializer.SerializeToElement(new
            {
                entityId = EntityId,
                componentTypeName = nameof(PropertySchemaFixtureComponent),
                propertyName = "Health",
            })));

        Assert.True(result.Success);
        Assert.Equal("number", result.Output.GetProperty("kind").GetString());
        Assert.Equal("7", result.Output.GetProperty("value").GetString());
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task PropertyGetCommandResolvesTheEntityTargetForGameObject()
    {
        var entity = new GameObject { Name = "Entity Card" };
        var (dispatcher, _) = CreateDispatcher(null, entity);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "property.get",
            JsonSerializer.SerializeToElement(new
            {
                entityId = EntityId,
                componentTypeName = typeof(GameObject).FullName,
                propertyName = nameof(GameObject.Name),
            })));

        Assert.True(result.Success);
        Assert.Equal("Entity Card", result.Output.GetProperty("value").GetString());
    }

    [Fact]
    public async Task PropertySetCommandWritesTheResolvedTargetAndPublishesPropertyChanged()
    {
        var target = new PropertySchemaFixtureComponent();
        var (dispatcher, published) = CreateDispatcher(target);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "property.set",
            JsonSerializer.SerializeToElement(new
            {
                entityId = EntityId,
                componentTypeName = nameof(PropertySchemaFixtureComponent),
                propertyName = "Health",
                rawValue = "42",
            })));

        Assert.True(result.Success);
        Assert.Equal(42, target.Health);
        Assert.Equal("42", result.Output.GetProperty("value").GetString());
        Assert.Equal(
            new[] { EditorEventTypes.PropertyChanged, EditorEventTypes.DirtyStateChanged },
            result.Events.Select(editorEvent => editorEvent.Type));
        Assert.Equal(
            new[] { EditorEventTypes.PropertyChanged, EditorEventTypes.DirtyStateChanged },
            published.Select(editorEvent => editorEvent.Type));
    }

    [Fact]
    public async Task PropertySetCommandFailsWhenTheLiveTargetCannotBeResolved()
    {
        var (dispatcher, published) = CreateDispatcher(null);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "property.set",
            JsonSerializer.SerializeToElement(new
            {
                entityId = EntityId,
                componentTypeName = "MissingComponent",
                propertyName = "Health",
                rawValue = "42",
            })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(editorEvent => editorEvent.Type));
        Assert.Contains(
            "MissingComponent",
            published[0].Payload.GetProperty("message").GetString() ?? string.Empty,
            StringComparison.Ordinal);
    }

    private (CommandDispatcher Dispatcher, List<EditorEvent> Published) CreateDispatcher(
        object? target,
        GameObject? entity = null)
    {
        var catalog = new CommandCatalog();
        var eventBus = new EventBus();
        PropertyCommands.Register(
            catalog,
            _service,
            (_, componentTypeName) => string.Equals(
                componentTypeName,
                nameof(PropertySchemaFixtureComponent),
                StringComparison.OrdinalIgnoreCase)
                ? target
                : null,
            _ => entity);

        var published = new List<EditorEvent>();
        eventBus.Subscribe(published.Add);

        return (new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack()), published);
    }
}

public enum PropertySchemaFixtureMode
{
    First,
    Second,
}

public sealed class PropertySchemaFixtureComponent : GameComponent
{
    public int Health { get; set; } = 7;

    public bool IsActive { get; set; }

    public char Initial { get; set; } = 'A';

    public string Label { get; set; } = "fixture";

    public PropertySchemaFixtureMode Mode { get; set; } = PropertySchemaFixtureMode.Second;

    public Vector2 Position { get; set; } = new(1f, 2f);

    public List<int> Values { get; set; } = [1, 2];

    public GameObject? Target { get; set; }

    public TestComponent? Linked { get; set; }

    public GameEvent? OnFire { get; set; } = new();

    [Browsable(false)]
    public int HiddenByBrowsable { get; set; }

    [DatabaseIgnore]
    public string HiddenByDatabaseIgnore { get; set; } = "hidden";

    [HideInInspector]
    public int HiddenByInspector { get; set; }

    public int ReadOnlyValue => 3;
}

[Flags]
public enum PropertySchemaFixtureFlags
{
    None = 0,
    First = 1,
    Second = 2,
}

public sealed class FlagsSchemaFixtureComponent : GameComponent
{
    public PropertySchemaFixtureFlags Layers { get; set; } = PropertySchemaFixtureFlags.None;
}
