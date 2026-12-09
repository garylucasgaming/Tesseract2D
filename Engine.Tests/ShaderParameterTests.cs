using System.Collections;
using System.Globalization;
using System.Reflection;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Xunit;

namespace Engine.Tests;

public class ShaderParameterTests
{
    private static ShaderComponent ComponentWithAllParameterKinds()
    {
        var shader = new ShaderComponent
        {
            EffectPath = "JuiceFX/wobble",
            Color = new Vector4(0.25f, 0.5f, 0.75f, 1f),
            Strength = 0.65f
        };
        shader.SetParameters(new[]
        {
            new ShaderParameterValue { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1.5f },
            new ShaderParameterValue { Name = "Steps", Kind = ShaderParameterKind.Int, Number = 4 },
            new ShaderParameterValue { Name = "Enabled", Kind = ShaderParameterKind.Bool, Number = 1 },
            new ShaderParameterValue { Name = "Offset", Kind = ShaderParameterKind.Vector2, Vector = new Vector4(0.25f, 0.75f, 0f, 0f) },
            new ShaderParameterValue { Name = "Normal", Kind = ShaderParameterKind.Vector3, Vector = new Vector4(0f, 1f, 0f, 0f) },
            new ShaderParameterValue { Name = "Tint", Kind = ShaderParameterKind.Vector4, Vector = new Vector4(1f, 0.5f, 0.25f, 0.75f) },
            new ShaderParameterValue { Name = "Hue", Kind = ShaderParameterKind.Color, Vector = new Vector4(0.2f, 0.4f, 0.6f, 1f) },
            new ShaderParameterValue { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/noise" }
        });
        return shader;
    }

    [Fact]
    public void ShaderComponentParametersRoundTripThroughComponentSerializer()
    {
        var source = ComponentWithAllParameterKinds();

        var exported = ComponentSerializer.ExportComponent(source);

        var exportedParameters = Assert.IsType<List<object>>(exported["Parameters"]);
        Assert.Equal(8, exportedParameters.Count);
        var exportedMask = Assert.IsType<Dictionary<string, object>>(exportedParameters[7]);
        Assert.Equal("Mask", exportedMask["Name"]);
        Assert.Equal("Texture", exportedMask["Kind"]);
        Assert.Equal("masks/noise", exportedMask["TexturePath"]);
        // Vector2 params carry only their authored value; the storage vector
        // holds xyzw, matching the shared Vector4 export form.
        var exportedOffset = Assert.IsType<Dictionary<string, object>>(exportedParameters[3]);
        Assert.Equal(0.25f, Convert.ToSingle(((IDictionary)exportedOffset["Vector"])["X"]));

        var target = new ShaderComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal("JuiceFX/wobble", target.EffectPath);
        Assert.Equal(source.Parameters.Count, target.Parameters.Count);
        for(var i = 0; i < source.Parameters.Count; i++)
        {
            var expected = source.Parameters[i];
            var actual = target.Parameters[i];
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Number, actual.Number);
            Assert.Equal(expected.Vector, actual.Vector);
            Assert.Equal(expected.TexturePath, actual.TexturePath);
        }

        // The signature survives a serializer round trip unchanged.
        Assert.Equal(source.GetParameterSignature(), target.GetParameterSignature());
    }

    [Fact]
    public void SceneYamlRoundTripsShaderParametersWithTextureKeys()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t2d-shader-params-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scene = new GameScene();
            var entity = scene.Spawn("JuicedSprite");
            entity.AddComponent<SpriteComponent>();
            var shader = entity.AddComponent<ShaderComponent>();
            shader.EffectPath = "JuiceFX/wobble";
            shader.SetParameters(new[]
            {
                new ShaderParameterValue { Name = "Strength", Kind = ShaderParameterKind.Float, Number = 0.5f },
                new ShaderParameterValue { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/vignette" }
            });

            string path = Path.Combine(dir, "Scene.yaml");
            SceneSerializer.SaveScene(scene, path);
            string yaml = File.ReadAllText(path);
            Assert.Contains("Parameters:", yaml);
            Assert.Contains("masks/vignette", yaml);

            var loaded = SceneSerializer.LoadScene(path);
            var loadedShader = loaded.Entities
                .GetSerializableEntities()
                .Select(e => e.GetComponent<ShaderComponent>())
                .First(c => c != null);

            Assert.Equal("JuiceFX/wobble", loadedShader.EffectPath);
            Assert.Equal(2, loadedShader.Parameters.Count);
            Assert.Equal(ShaderParameterKind.Texture, loadedShader.Parameters[1].Kind);
            Assert.Equal("masks/vignette", loadedShader.Parameters[1].TexturePath);
            Assert.Equal(0.5f, loadedShader.Parameters[0].Number);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // --- grouping signature (pure helper) ------------------------------------

    [Fact]
    public void ParameterSignatureIsOrderInsensitiveAndIncludesTextureKeys()
    {
        var a = new List<ShaderParameterValue>
        {
            new() { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1.5f },
            new() { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/noise" }
        };
        var b = new List<ShaderParameterValue>
        {
            new() { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/noise" },
            new() { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1.5f }
        };

        Assert.Equal(ShaderParameterSignature.Compute(a), ShaderParameterSignature.Compute(b));
        Assert.Contains("Mask=t:masks/noise", ShaderParameterSignature.Compute(a));

        // A differing value (or texture key) splits the batch group.
        var different = new List<ShaderParameterValue>
        {
            new() { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1.5f },
            new() { Name = "Mask", Kind = ShaderParameterKind.Texture, TexturePath = "masks/other" }
        };
        Assert.NotEqual(ShaderParameterSignature.Compute(a), ShaderParameterSignature.Compute(different));

        // Empty/absent parameter lists collapse to one group.
        Assert.Equal(string.Empty, ShaderParameterSignature.Compute(null));
        Assert.Equal(string.Empty, ShaderParameterSignature.Compute(new List<ShaderParameterValue>()));
    }

    [Fact]
    public void ParameterSignatureIgnoresCurrentCulture()
    {
        var parameters = new List<ShaderParameterValue>
        {
            new() { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1.5f }
        };

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            var signature = ShaderParameterSignature.Compute(parameters);

            // Invariant culture: decimal point, never a comma.
            Assert.Contains("Wobble=f:1.5", signature);
            Assert.DoesNotContain(",", signature);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void SignatureIsCachedAndInvalidatedOnTrackedMutations()
    {
        var shader = new ShaderComponent();
        shader.AddParameter(new ShaderParameterValue { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1f });
        var initial = shader.GetParameterSignature();

        // Cached: repeated reads are stable.
        Assert.Equal(initial, shader.GetParameterSignature());

        shader.AddParameter(new ShaderParameterValue { Name = "Steps", Kind = ShaderParameterKind.Int, Number = 3 });
        Assert.NotEqual(initial, shader.GetParameterSignature());

        // Direct in-place list mutation needs the explicit dirty mark.
        var afterAdd = shader.GetParameterSignature();
        shader.Parameters[0].Number = 2f;
        Assert.Equal(afterAdd, shader.GetParameterSignature());
        shader.MarkParametersDirty();
        Assert.NotEqual(afterAdd, shader.GetParameterSignature());

        shader.RemoveParameter("Wobble");
        var afterRemove = shader.GetParameterSignature();
        Assert.DoesNotContain("Wobble", afterRemove);

        shader.ClearParameters();
        Assert.Equal(string.Empty, shader.GetParameterSignature());

        shader.SetParameters(new[] { new ShaderParameterValue { Name = "Hue", Kind = ShaderParameterKind.Color, Vector = Vector4.One } });
        Assert.Contains("Hue=c4:1,1,1,1", shader.GetParameterSignature());
    }

    // --- binder ---------------------------------------------------------------

    [Fact]
    public void BinderToleratesNullEffectAndEmptyInputs()
    {
        var parameters = new List<ShaderParameterValue>
        {
            new() { Name = "Wobble", Kind = ShaderParameterKind.Float, Number = 1f }
        };

        // A missing/failed effect (or a component with no parameters) must not
        // throw — the render pass degrades to plain drawing.
        ShaderParameterBinder.Apply(null, parameters, null, new ShaderBuiltIns());
        ShaderParameterBinder.Apply(null, null, null, null);
    }

    // --- hot reload -------------------------------------------------------------

    [Fact]
    public void QueueHotReloadPreservesParametersAndClearsLoadedTextures()
    {
        var shader = ComponentWithAllParameterKinds();
        var signatureBefore = shader.GetParameterSignature();

        // Seed the non-serialized texture cache through reflection (Texture2D
        // needs a GraphicsDevice to construct; an uninitialized instance is
        // enough to prove cache clearing).
        var textures = (Dictionary<string, Texture2D>)typeof(ShaderComponent)
            .GetField("_textures", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(shader)!;
        textures["masks/noise"] = (Texture2D)System.Runtime.Serialization.FormatterServices
            .GetUninitializedObject(typeof(Texture2D));
        Assert.True(shader.GetLoadedTextures().ContainsKey("masks/noise"));

        shader.QueueHotReload();

        // The reload only queues a fresh GPU load: the binding and the authored
        // parameter values (including the signature) survive, while loaded
        // textures are cleared together with the effect.
        Assert.False(shader.isEffectLoaded);
        Assert.Null(shader.Effect);
        Assert.Equal("JuiceFX/wobble", shader.EffectPath);
        Assert.Equal(8, shader.Parameters.Count);
        Assert.Equal(signatureBefore, shader.GetParameterSignature());
        Assert.Empty(shader.GetLoadedTextures());
    }

    [Fact]
    public void SetEffectInstanceAndReleaseEffectKeepParameters()
    {
        var shader = ComponentWithAllParameterKinds();
        var signatureBefore = shader.GetParameterSignature();

        shader.ReleaseEffect();
        Assert.Equal(signatureBefore, shader.GetParameterSignature());
        Assert.Equal(8, shader.Parameters.Count);
        Assert.Empty(shader.GetLoadedTextures());
    }
}
