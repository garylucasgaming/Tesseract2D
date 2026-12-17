using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Shaders;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The Inspector Shader Parameters backend (P3): annotation parsing from the
/// .fx source on disk (<c>shader.params.describe</c>, including hand-written
/// files and absent/missing annotations), the typed values on a real
/// <see cref="ShaderComponent"/> (<c>shader.params.get</c>), and the
/// seed/prune write semantics (<c>shader.params.set</c>) with signature
/// invalidation. Runs against a scratch project fixture with a real scene on
/// disk, exactly like the JuiceFX service tests.
/// </summary>
public sealed class ShaderParameterServiceTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string EffectKey = "JuiceFX/Test";

    // Hand-written form: CRLF line endings, annotation not on the first line,
    // and the optional min/max slider bounds on the float parameter.
    private const string AnnotatedFx =
        "// a hand-written effect\r\n" +
        "#if OPENGL\r\n#define PS_SHADERMODEL ps_3_0\r\n#endif\r\n" +
        "// @juicefx {\"version\":1,\"source\":\"Shaders/Test.shaderfx\",\"parameters\":[" +
        "{\"name\":\"Glow\",\"kind\":\"float\",\"default\":1,\"min\":0,\"max\":2}," +
        "{\"name\":\"Tint\",\"kind\":\"color\",\"default\":[1,0,0,1]}," +
        "{\"name\":\"Mask\",\"kind\":\"texture2d\",\"default\":null}," +
        "{\"name\":\"Wave\",\"kind\":\"bool\",\"default\":true}," +
        "{\"name\":\"Steps\",\"kind\":\"int\",\"default\":4}," +
        "{\"name\":\"Origin\",\"kind\":\"float2\",\"default\":[0,0]}]}\r\n" +
        "float4 MainPS() : COLOR { return 0; }\r\n";

    private const string UnannotatedFx =
        "// a hand-written effect without metadata\r\n" +
        "float4 MainPS() : COLOR { return 0; }\r\n";

    private readonly string _root;
    private readonly EditorSceneSession _session;
    private readonly ShaderParameterService _service;
    private readonly Guid _entityId;
    private readonly ShaderComponent _component;

    public ShaderParameterServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-shaderparams-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        ProjectManifestSerializer.Save(
            ProjectLayout.GetManifestPath(_root),
            new ProjectManifest { ProjectName = "ShaderParamsTest" });

        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "ShaderParamsTest",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };

        // Stored values deliberately drift from the annotation: "Gone" is not
        // in the annotation (prune case), "Glow" is edited (preserve case),
        // everything else is missing (seed case).
        _component = new ShaderComponent
        {
            EffectPath = EffectKey,
        };
        _component.SetParameters(new List<ShaderParameterValue>
        {
            new() { Name = "Glow", Kind = ShaderParameterKind.Float, Number = 0.5f },
            new() { Name = "Gone", Kind = ShaderParameterKind.Float, Number = 9f },
        });
        _entityId = scene.Spawn("Sprite", _component).Id;

        var sceneFullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(sceneFullPath)!);
        SceneSerializer.SaveScene(scene, sceneFullPath);

        WriteEffect(AnnotatedFx);

        _session = new EditorSceneSession(new UserSettingsService(Path.Combine(_root, "settings.json")));
        _session.OpenProject(new ProjectInfoDto(
            _root,
            "ShaderParamsTest",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" }));

        _service = new ShaderParameterService(_session);
    }

    public void Dispose()
    {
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

    private void WriteEffect(string text)
    {
        var path = Path.Combine(_root, "Content", "Assets", "Effects", "JuiceFX", "Test.fx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void DescribeParsesAnnotationWithBoundsFromDiskSource()
    {
        var described = _service.Describe(EffectKey);

        Assert.True(described.FileExists);
        Assert.True(described.Annotated);
        Assert.Equal("Shaders/Test.shaderfx", described.Source);
        Assert.Equal(6, described.Parameters.Count);

        var glow = Assert.Single(described.Parameters, entry => entry.Name == "Glow");
        Assert.Equal("float", glow.Kind);
        Assert.Equal(1d, Convert.ToDouble(glow.Default));
        Assert.Equal(0d, glow.Min);
        Assert.Equal(2d, glow.Max);

        var tint = Assert.Single(described.Parameters, entry => entry.Name == "Tint");
        Assert.Equal("color", tint.Kind);
        Assert.Null(tint.Min);
        Assert.Null(tint.Max);
        Assert.Equal(new[] { 1d, 0d, 0d, 1d }, ToDoubles(tint.Default));

        var mask = Assert.Single(described.Parameters, entry => entry.Name == "Mask");
        Assert.Equal("texture2d", mask.Kind);
        Assert.Null(mask.Default);

        Assert.Contains(described.Parameters, entry => entry.Name == "Wave" && Equals(true, entry.Default));
        Assert.Contains(described.Parameters, entry =>
            entry.Name == "Steps" && Convert.ToDouble(entry.Default) == 4d);
        Assert.Contains(described.Parameters, entry =>
            entry.Name == "Origin" && new[] { 0d, 0d }.SequenceEqual(ToDoubles(entry.Default)));
    }

    /// <summary>
    /// The annotation's JSON-shaped defaults arrive as numbers (long/double)
    /// or a list of them; convert so assertions compare numeric values, not
    /// exact element types.
    /// </summary>
    private static IReadOnlyList<double> ToDoubles(object? value)
        => value is System.Collections.IEnumerable enumerable && value is not string
            ? enumerable.Cast<object?>().Select(entry => Convert.ToDouble(entry)).ToList()
            : new[] { Convert.ToDouble(value) };

    [Fact]
    public void DescribeNormalizesMissingFileAndMissingAnnotation()
    {
        var missing = _service.Describe("JuiceFX/DoesNotExist");
        Assert.False(missing.FileExists);
        Assert.False(missing.Annotated);
        Assert.Empty(missing.Parameters);

        WriteEffect(UnannotatedFx);
        try
        {
            var unannotated = _service.Describe(EffectKey);
            Assert.True(unannotated.FileExists);
            Assert.False(unannotated.Annotated);
            Assert.Empty(unannotated.Parameters);
        }
        finally
        {
            WriteEffect(AnnotatedFx);
        }
    }

    [Fact]
    public void DescribeNormalizesBackslashKeysAndTrims()
    {
        var described = _service.Describe("JuiceFX\\Test ");
        Assert.Equal("JuiceFX/Test", described.EffectKey);
        Assert.True(described.FileExists);
    }

    [Fact]
    public void GetReturnsTypedValuesFromTheLiveComponent()
    {
        var got = _service.Get(_entityId.ToString(), "ShaderComponent");

        Assert.Equal(EffectKey, got.EffectKey);
        var glow = Assert.Single(got.Parameters, entry => entry.Name == "Glow");
        Assert.Equal("float", glow.Kind);
        Assert.Equal(0.5, Convert.ToDouble(glow.Value));
        var gone = Assert.Single(got.Parameters, entry => entry.Name == "Gone");
        Assert.Equal("float", gone.Kind);
        Assert.Equal(9, Convert.ToDouble(gone.Value));
    }

    [Fact]
    public void GetMapsTextureColorAndVectorKinds()
    {
        // The session's scene was loaded from disk, so mutate the LIVE
        // component (the ctor's _component instance only fed the saved scene).
        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var live));
        ((ShaderComponent)live!).SetParameters(new List<ShaderParameterValue>
        {
            new() { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/foo" },
            new() { Name = "Tint", Kind = ShaderParameterKind.Color, Vector = new Microsoft.Xna.Framework.Vector4(0f, 1f, 0f, 1f) },
            new() { Name = "Origin", Kind = ShaderParameterKind.Vector2, Vector = new Microsoft.Xna.Framework.Vector4(3f, 4f, 0f, 0f) },
        });

        var got = _service.Get(_entityId.ToString(), "ShaderComponent");

        Assert.Contains(got.Parameters, entry =>
            entry.Name == "Mask" && entry.Kind == "texture2d" && Equals("masks/foo", entry.Value));
        Assert.Contains(got.Parameters, entry =>
            entry.Name == "Tint" && entry.Kind == "color" &&
            new[] { 0d, 1d, 0d, 1d }.SequenceEqual(ToDoubles(entry.Value)));
        Assert.Contains(got.Parameters, entry =>
            entry.Name == "Origin" && entry.Kind == "float2" &&
            new[] { 3d, 4d }.SequenceEqual(ToDoubles(entry.Value)));
    }

    [Fact]
    public void SetSeedsMissingValuesAndPrunesRemovedParameters()
    {
        // Only the edited Glow is written back; the annotation drives the rest.
        var result = _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Glow", "float", 0.75),
        });

        Assert.Equal(6, result.Parameters.Count);
        Assert.Contains(result.Parameters, entry => entry.Name == "Glow" && Equals(0.75, Convert.ToDouble(entry.Value)));
        // Seeded from the annotation defaults.
        Assert.Contains(result.Parameters, entry => entry.Name == "Tint" && entry.Kind == "color");
        Assert.Contains(result.Parameters, entry => entry.Name == "Wave" && Equals(true, entry.Value));
        Assert.Contains(result.Parameters, entry => entry.Name == "Steps" && Equals(4, entry.Value));
        Assert.Contains(result.Parameters, entry => entry.Name == "Origin");
        Assert.Contains(result.Parameters, entry => entry.Name == "Mask" && entry.Value is null);
        // Pruned: "Gone" is not part of the annotation.
        Assert.DoesNotContain(result.Parameters, entry => entry.Name == "Gone");

        // The write went through the mutators, so the live component matches.
        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(6, shader.Parameters.Count);
        Assert.DoesNotContain(shader.Parameters, entry => entry.Name == "Gone");
        Assert.Equal(0.75f, shader.Parameters.Single(entry => entry.Name == "Glow").Number);
    }

    [Fact]
    public void SetPreservesStoredValuesForUnchangedParameters()
    {
        var before = _service.Get(_entityId.ToString(), "ShaderComponent");
        var result = _service.Set(_entityId.ToString(), "ShaderComponent", before.Parameters);

        // Stored values that the annotation still declares survive verbatim;
        // pruned ones ("Gone") drop out and missing ones seed from defaults.
        var beforeByName = before.Parameters.ToDictionary(entry => entry.Name, entry => entry.Value);
        Assert.True(beforeByName.ContainsKey("Gone"));
        Assert.DoesNotContain(result.Parameters, entry => entry.Name == "Gone");
        foreach (var entry in result.Parameters)
        {
            if (beforeByName.TryGetValue(entry.Name, out var stored))
            {
                Assert.Equal(stored, entry.Value);
            }
            else
            {
                var meta = Assert.Single(_service.Describe(EffectKey).Parameters, candidate => candidate.Name == entry.Name);
                AssertValuesEqual(meta.Default, entry.Value);
            }
        }
    }

    /// <summary>
    /// Annotation defaults are JSON-shaped (long/double or a list of them)
    /// while stored values are engine-shaped (int/bool/double[]); compare
    /// numerically so element type differences do not fail the assert.
    /// </summary>
    private static void AssertValuesEqual(object? expected, object? actual)
    {
        if (expected is string || actual is string)
        {
            Assert.Equal(expected ?? string.Empty, actual ?? string.Empty);
        }
        else if (expected is System.Collections.IEnumerable || actual is System.Collections.IEnumerable)
        {
            Assert.Equal(ToDoubles(expected), ToDoubles(actual));
        }
        else
        {
            Assert.Equal(Convert.ToDouble(expected), Convert.ToDouble(actual));
        }
    }

    [Fact]
    public void SetInvalidatesTheBatchGroupSignature()
    {
        var componentSignature = () =>
        {
            Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
            return ((ShaderComponent)component!).GetParameterSignature();
        };

        var before = componentSignature();
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Glow", "float", 2),
        });

        Assert.NotEqual(before, componentSignature());
    }

    [Fact]
    public void SetCoercesKindsToTheStoredType()
    {
        var result = _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Steps", "int", 7.6),
            new("Wave", "bool", 0),
            new("Tint", "color", "#00ff00"),
            new("Glow", "float", "1.5"),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(8f, shader.Parameters.Single(entry => entry.Name == "Steps").Number); // 7.6 rounds away from zero
        Assert.Equal(0f, shader.Parameters.Single(entry => entry.Name == "Wave").Number);
        Assert.Equal(0f, shader.Parameters.Single(entry => entry.Name == "Tint").Vector.X);
        Assert.Equal(1f, shader.Parameters.Single(entry => entry.Name == "Tint").Vector.Y);
        Assert.Equal(1.5f, shader.Parameters.Single(entry => entry.Name == "Glow").Number);
        // The set result echoes the normalized typed values.
        Assert.Contains(result.Parameters, entry => entry.Name == "Steps" && Equals(8, entry.Value));
    }

    [Fact]
    public void SetAgainstUnannotatedEffectWritesValuesAsGiven()
    {
        WriteEffect(UnannotatedFx);
        try
        {
            var result = _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
            {
                new("Glow", "float", 2),
                new("Gone", "float", 9),
            });

            // No annotation to prune against: the input is preserved verbatim.
            Assert.Equal(2, result.Parameters.Count);
            Assert.Contains(result.Parameters, entry => entry.Name == "Gone");
        }
        finally
        {
            WriteEffect(AnnotatedFx);
        }
    }

    [Fact]
    public void GetAndSetRejectMissingShaderComponent()
    {
        Assert.Throws<InvalidOperationException>(() =>
            _service.Get(_entityId.ToString(), "TransformComponent"));
        Assert.Throws<InvalidOperationException>(() =>
            _service.Set(_entityId.ToString(), "TransformComponent", Array.Empty<ShaderParamValueDto>()));
    }

    [Fact]
    public void SceneRoundTripPreservesWrittenParameters()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Glow", "float", 1.25),
            new("Mask", "texture2d", "masks/hot"),
        });

        // The write is in-memory only (the frontend saves via scene.save); save
        // the session's live scene here, then load it back fresh from disk.
        var scenePath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(_session.RequireActiveScene(), scenePath);

        var loaded = SceneSerializer.LoadScene(scenePath);
        var entity = loaded.Entities.GetSerializableEntities().Single(candidate => candidate?.Id == _entityId);
        var component = (ShaderComponent)entity!.Components.Values.Single(candidate => candidate is ShaderComponent)!;

        Assert.Equal(1.25f, component.Parameters.Single(entry => entry.Name == "Glow").Number);
        Assert.Equal("masks/hot", component.Parameters.Single(entry => entry.Name == "Mask").TexturePath);
    }

    // ---------- JsonElement transport payloads (D4 audit bug) ----------

    /// <summary>
    /// The MCP/frontend transport deserializes <see cref="ShaderParamValueDto.Value"/>
    /// (an <c>object?</c>) into a <see cref="JsonElement"/>; the service must
    /// unwrap it instead of coercing every scalar/vector to zero.
    /// </summary>
    private static object? AsTransport(object? value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void SetUnwrapsJsonElementNumberIntoFloat()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Glow", "float", AsTransport(0.5)),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(0.5f, shader.Parameters.Single(entry => entry.Name == "Glow").Number);
    }

    [Fact]
    public void SetUnwrapsJsonElementStringIntoFloat()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Glow", "float", AsTransport("0.5")),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(0.5f, shader.Parameters.Single(entry => entry.Name == "Glow").Number);
    }

    [Fact]
    public void SetUnwrapsJsonElementNumberIntoInt()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Steps", "int", AsTransport(3)),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(3f, shader.Parameters.Single(entry => entry.Name == "Steps").Number);
    }

    [Fact]
    public void SetUnwrapsJsonElementBool()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Wave", "bool", AsTransport(true)),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(1f, shader.Parameters.Single(entry => entry.Name == "Wave").Number);
    }

    [Fact]
    public void SetUnwrapsJsonElementArrayIntoVector()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Tint", "color", AsTransport(new[] { 1, 0.5, 0, 0.25 })),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(
            new Microsoft.Xna.Framework.Vector4(1f, 0.5f, 0f, 0.25f),
            shader.Parameters.Single(entry => entry.Name == "Tint").Vector);
    }

    [Fact]
    public void SetUnwrapsJsonElementHexStringIntoColor()
    {
        _service.Set(_entityId.ToString(), "ShaderComponent", new List<ShaderParamValueDto>
        {
            new("Tint", "color", AsTransport("#ff8800")),
        });

        Assert.True(_session.TryGetComponent(_entityId.ToString(), "ShaderComponent", out var component));
        var shader = (ShaderComponent)component!;
        Assert.Equal(
            new Microsoft.Xna.Framework.Vector4(1f, 0x88 / 255f, 0f, 1f),
            shader.Parameters.Single(entry => entry.Name == "Tint").Vector);
    }
}

/// <summary>
/// The <c>shader.params.*</c> commands dispatch standalone through a plain
/// catalog; host registration (EditorBackendHost) is covered by
/// EditorBackendHostTests.
/// </summary>
public sealed class ShaderParameterCommandsTests
{
    private static (CommandCatalog Catalog, CommandDispatcher Dispatcher) CreateHost()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-shaderparams-cmd-{Guid.NewGuid():N}.json");
        var session = new EditorSceneSession(new UserSettingsService(settingsPath));
        var catalog = new CommandCatalog();
        ShaderParameterCommands.Register(catalog, new ShaderParameterService(session));
        return (catalog, new CommandDispatcher(catalog, new EventBus(), new DirtyState(new EventBus()), new UndoStack()));
    }

    [Fact]
    public async Task SetDeclaresThePropertyContract()
    {
        var (catalog, _) = CreateHost();
        var descriptions = await catalog.DescribeAsync();

        var set = Assert.Single(descriptions, entry => entry.Id == "shader.params.set");
        Assert.True(set.MutatesScene);
        Assert.False(set.Undoable);
        Assert.Contains(EditorEventTypes.PropertyChanged, set.EmittedEvents);
        Assert.Contains("property:write", set.Permissions);

        foreach (var id in new[] { "shader.params.describe", "shader.params.get" })
        {
            var read = Assert.Single(descriptions, entry => entry.Id == id);
            Assert.False(read.MutatesScene);
        }
    }

    [Fact]
    public async Task CommandsFailGracefullyWithoutAProject()
    {
        var (_, dispatcher) = CreateHost();

        var describe = await dispatcher.DispatchAsync(new CommandRequest(
            "shader.params.describe",
            JsonSerializer.SerializeToElement(new { effectKey = "JuiceFX/Test" })));
        Assert.False(describe.Success);

        var get = await dispatcher.DispatchAsync(new CommandRequest(
            "shader.params.get",
            JsonSerializer.SerializeToElement(new { entityId = Guid.NewGuid().ToString(), componentType = "ShaderComponent" })));
        Assert.False(get.Success);
    }

    [Fact]
    public async Task SetRejectsMissingRequiredInput()
    {
        var (_, dispatcher) = CreateHost();

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "shader.params.set",
            JsonSerializer.SerializeToElement(new { entityId = "e", componentType = "ShaderComponent" })));

        Assert.False(result.Success);
    }
}
