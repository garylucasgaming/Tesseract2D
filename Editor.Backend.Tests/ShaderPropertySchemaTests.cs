using System.Text.Json;
using System.Text.Json.Nodes;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Editor.Backend.Properties;
using Xunit;
namespace Editor.Backend.Tests;

/// <summary>
/// Verifies the ShaderComponent inspector path end-to-end at the schema layer:
/// the annotated schema surfaces EffectPath as an effect asset reference, Color
/// as a colorPicker vector4, Strength as a slider, and hides the runtime
/// Effect/isEffectLoaded state; values round-trip through TrySetValue/GetValue
/// using the same tokens the React inspector sends.
/// </summary>
public sealed class ShaderPropertySchemaTests
{
    private const string TypeName = "Engine.Core.ECS.Components.ShaderComponent";

    [Fact]
    public void SchemaExposesEffectPathAsEffectAssetReference()
    {
        var schema = new PropertySchemaService().GetSchema(TypeName);

        var effectPath = Assert.Single(schema.Fields, field => field.Name == "EffectPath");
        Assert.Equal(PropertySchemaKinds.String, effectPath.Kind);
        // [AssetRef(typeof(Effect))] — the CLR full name the React picker maps
        // to the 'inspector-effect-keys' datalist (Microsoft.Xna.Framework.Graphics.Effect).
        Assert.Equal("assetRef", effectPath.Widget);
        Assert.Equal("Microsoft.Xna.Framework.Graphics.Effect", effectPath.References?.AssetType);
    }

    [Fact]
    public void SchemaExposesColorAsColorPickerVector4()
    {
        var schema = new PropertySchemaService().GetSchema(TypeName);

        var color = Assert.Single(schema.Fields, field => field.Name == "Color");
        Assert.Equal(PropertySchemaKinds.Vector4, color.Kind);
        Assert.Equal("colorPicker", color.Widget);
    }

    [Fact]
    public void SchemaExposesStrengthAsRangeSlider()
    {
        var schema = new PropertySchemaService().GetSchema(TypeName);

        var strength = Assert.Single(schema.Fields, field => field.Name == "Strength");
        Assert.Equal(PropertySchemaKinds.Number, strength.Kind);
        Assert.Equal("slider", strength.Widget);
        Assert.Equal(0, strength.Constraints?.Min);
        Assert.Equal(1, strength.Constraints?.Max);
        Assert.Equal(0.01, strength.Constraints?.Step);
    }

    [Fact]
    public void SchemaHidesRuntimeEffectState()
    {
        var schema = new PropertySchemaService().GetSchema(TypeName);

        Assert.DoesNotContain(schema.Fields, field => field.Name == "Effect");
        Assert.DoesNotContain(schema.Fields, field => field.Name == "isEffectLoaded");
    }

    [Fact]
    public void EffectPathTokenRoundTrips()
    {
        var service = new PropertySchemaService();
        var component = new ShaderComponent();

        Assert.True(service.TrySetValue(component, "EffectPath", "duotone", out _));
        var value = service.GetValue(component, "EffectPath");
        Assert.Equal("duotone", value?.Value);
    }

    [Fact]
    public void ColorVector4TokenRoundTrips()
    {
        var service = new PropertySchemaService();
        var component = new ShaderComponent();

        Assert.True(service.TrySetValue(component, "Color", "1,0.5,0,1", out var error), error);
        var value = service.GetValue(component, "Color");
        Assert.Equal("1,0.5,0,1", value?.Value);
    }

    [Fact]
    public void StrengthTokenRoundTrips()
    {
        var service = new PropertySchemaService();
        var component = new ShaderComponent();

        Assert.True(service.TrySetValue(component, "Strength", "0.25", out var error), error);
        var value = service.GetValue(component, "Strength");
        Assert.Equal("0.25", value?.Value);
    }
}

/// <summary>
/// Scene-level round-trip through the real command catalog on a scratch
/// project: attach a ShaderComponent, describe its schema, and set/get the
/// effect key, color, and strength exactly as the React inspector does.
/// </summary>
public sealed class ShaderSceneRoundTripTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string ComponentTypeName = "ShaderComponent";
    private static readonly string ScratchRoot = Path.Combine(
        @"D:\Temp\opencode\shader-phase3-scratch",
        $"shader-e2e-{Guid.NewGuid():N}");

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public ShaderSceneRoundTripTests()
    {
        _root = ScratchRoot;
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        var properties = new PropertySchemaService(entityId =>
            _session.TryGetEntity(entityId, out var entity) ? entity : null);
        _catalog = new CommandCatalog();
        ComponentCommands.Register(_catalog, _session);
        PropertyCommands.Register(
            _catalog,
            properties,
            (entityId, componentTypeName) =>
                _session.TryGetComponent(entityId, componentTypeName, out var component) ? component : null,
            entityId => _session.TryGetEntity(entityId, out var entity) ? entity : null);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        _session.Clear();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ShaderComponentSchemaAndValuesRoundTripThroughCommands()
    {
        var entityId = EntityId("Quad");

        var added = await Dispatch("component.add", new { entityId, componentType = "Engine.Core.ECS.Components.ShaderComponent" });
        Assert.True(added.Success, added.Error);

        var described = await Dispatch("property.describe", new { typeName = "Engine.Core.ECS.Components.ShaderComponent" });
        Assert.True(described.Success, described.Error);
        var fields = described.Output.GetProperty("fields").EnumerateArray()
            .Select(field => (
                Name: field.GetProperty("name").GetString(),
                Kind: field.GetProperty("kind").GetString(),
                Widget: field.TryGetProperty("widget", out var widget) ? widget.GetString() : null,
                AssetType: field.TryGetProperty("references", out var references) &&
                           references.ValueKind == JsonValueKind.Object &&
                           references.TryGetProperty("assetType", out var assetType)
                    ? assetType.GetString()
                    : null))
            .ToDictionary(entry => entry.Name!, StringComparer.Ordinal);

        // EffectPath: effect asset picker through [AssetRef(typeof(Effect))].
        Assert.Equal("string", fields["EffectPath"].Kind);
        Assert.Equal("assetRef", fields["EffectPath"].Widget);
        Assert.Equal("Microsoft.Xna.Framework.Graphics.Effect", fields["EffectPath"].AssetType);
        // Color: color picker on a Vector4 token.
        Assert.Equal("vector4", fields["Color"].Kind);
        Assert.Equal("colorPicker", fields["Color"].Widget);
        // Strength: slider from [Range(0, 1, 0.01)].
        Assert.Equal("number", fields["Strength"].Kind);
        Assert.Equal("slider", fields["Strength"].Widget);
        // Runtime effect state never leaks into the schema.
        Assert.DoesNotContain(fields.Keys, name => name == "Effect");
        Assert.DoesNotContain(fields.Keys, name => name == "isEffectLoaded");

        // Value round-trip: the picker commits the bare key; the get echo
        // returns the same token so the datalist shows it as selected.
        var setKey = await Dispatch("property.set", new
        {
            entityId,
            componentTypeName = ComponentTypeName,
            propertyName = "EffectPath",
            rawValue = "duotone",
        });
        Assert.True(setKey.Success, setKey.Error);
        Assert.Equal("duotone", setKey.Output.GetProperty("value").GetString());

        var getColor = await Dispatch("property.get", new
        {
            entityId,
            componentTypeName = ComponentTypeName,
            propertyName = "EffectPath",
        });
        Assert.Equal("duotone", getColor.Output.GetProperty("value").GetString());

        var setColor = await Dispatch("property.set", new
        {
            entityId,
            componentTypeName = ComponentTypeName,
            propertyName = "Color",
            rawValue = "1,0.5,0,1",
        });
        Assert.True(setColor.Success, setColor.Error);
        Assert.Equal("1,0.5,0,1", setColor.Output.GetProperty("value").GetString());

        var setStrength = await Dispatch("property.set", new
        {
            entityId,
            componentTypeName = ComponentTypeName,
            propertyName = "Strength",
            rawValue = "0.4",
        });
        Assert.True(setStrength.Success, setStrength.Error);
        Assert.Equal("0.4", setStrength.Output.GetProperty("value").GetString());

        Assert.True(_session.TryGetComponent(entityId, ComponentTypeName, out var component));
        var shader = Assert.IsType<ShaderComponent>(component);
        Assert.Equal("duotone", shader.EffectPath);
        Assert.Equal(new Microsoft.Xna.Framework.Vector4(1f, 0.5f, 0f, 1f), shader.Color);
        Assert.Equal(0.4f, shader.Strength, 3f);
    }

    private string EntityId(string name)
        => _session.GetHierarchy().Entities.Single(entity => entity.Name == name).Id;

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" });

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("Quad", 0f, 0f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
