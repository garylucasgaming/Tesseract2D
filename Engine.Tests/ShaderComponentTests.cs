using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

public class ShaderComponentTests
{
    [Fact]
    public void ShaderComponentSettingsRoundTripThroughComponentSerializer()
    {
        var source = new ShaderComponent
        {
            EffectPath = "Effects/duotone",
            Color = new Vector4(0.25f, 0.5f, 0.75f, 1f),
            Strength = 0.65f
        };

        var exported = ComponentSerializer.ExportComponent(source);

        Assert.Equal("Effects/duotone", exported["EffectPath"]);
        Assert.IsType<Dictionary<string, float>>(exported["Color"]);
        Assert.Equal(0.65f, Convert.ToSingle(exported["Strength"]));
        // The runtime Effect instance is never serialized.
        Assert.False(exported.ContainsKey("Effect"));
        Assert.False(exported.ContainsKey("isEffectLoaded"));

        var target = new ShaderComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal("Effects/duotone", target.EffectPath);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1f), target.Color);
        Assert.Equal(0.65f, target.Strength);
    }

    [Fact]
    public void QueueHotReloadDropsTheInstanceAndPreservesParameters()
    {
        var shader = new ShaderComponent
        {
            EffectPath = "Effects/duotone",
            Color = new Vector4(0.25f, 0.5f, 0.75f, 1f),
            Strength = 0.65f,
            isEffectLoaded = true
        };

        shader.QueueHotReload();

        // The reload only queues a fresh GPU load: the authored binding and the
        // parameter values survive, and the next LoadEffect pass reloads.
        Assert.False(shader.isEffectLoaded);
        Assert.Null(shader.Effect);
        Assert.Equal("Effects/duotone", shader.EffectPath);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1f), shader.Color);
        Assert.Equal(0.65f, shader.Strength);
    }

    [Fact]
    public void SceneYamlRoundTripsShaderComponent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-shader-scene-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var context = new EngineContext { CurrentProjectRoot = root };
            var session = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: session) { SceneName = "ShaderRoundTrip" };

            var gameObject = new GameObject { Name = "ShaderSprite" };
            gameObject.AddComponent(new SpriteComponent { TexturePath = "Textures/defaultBox" });
            gameObject.AddComponent(new ShaderComponent
            {
                EffectPath = "Effects/duotone",
                Color = new Vector4(0.2f, 0.4f, 0.6f, 0.8f),
                Strength = 0.65f
            });
            scene.AddGameObject(gameObject);

            var path = Path.Combine(root, "ShaderRoundTrip.scene");
            SceneSerializer.SaveScene(scene, path);
            var loaded = SceneSerializer.LoadScene(path);

            var loadedGameObject = loaded.Entities.GetSerializableEntities()
                .First(e => e.Name == "ShaderSprite");
            var shader = loadedGameObject.GetComponent<ShaderComponent>();

            Assert.NotNull(shader);
            Assert.Equal("Effects/duotone", shader!.EffectPath);
            Assert.Equal(new Vector4(0.2f, 0.4f, 0.6f, 0.8f), shader.Color);
            Assert.Equal(0.65f, shader.Strength);
            Assert.Null(shader.Effect); // GPU instance reloads through LoadEffect

            var sprite = loadedGameObject.GetComponent<SpriteComponent>();
            Assert.NotNull(sprite);
            Assert.Equal("Textures/defaultBox", sprite!.TexturePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SceneWithoutShaderComponentRoundTripsUnchanged()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-plain-scene-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var context = new EngineContext { CurrentProjectRoot = root };
            var session = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: session) { SceneName = "PlainRoundTrip" };

            var gameObject = new GameObject { Name = "PlainSprite" };
            var sprite = new SpriteComponent { TexturePath = "Textures/defaultBox" };
            gameObject.AddComponent(sprite);
            scene.AddGameObject(gameObject);

            var path = Path.Combine(root, "PlainRoundTrip.scene");
            SceneSerializer.SaveScene(scene, path);
            var loaded = SceneSerializer.LoadScene(path);

            var loadedGameObject = loaded.Entities.GetSerializableEntities()
                .First(e => e.Name == "PlainSprite");

            Assert.Null(loadedGameObject.GetComponent<ShaderComponent>());
            var loadedSprite = loadedGameObject.GetComponent<SpriteComponent>();
            Assert.NotNull(loadedSprite);
            Assert.Equal("Textures/defaultBox", loadedSprite!.TexturePath);
            Assert.Equal(sprite.Colour, loadedSprite.Colour);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
