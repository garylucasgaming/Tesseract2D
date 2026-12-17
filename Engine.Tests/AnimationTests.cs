using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public sealed class AnimationTests
{
    private static Spritesheet Sheet(int columns = 4, int rows = 2) => new()
    {
        Name = "heroes",
        TexturePath = "tiles/hero",
        CellWidth = 16,
        CellHeight = 16,
    };

    private static Spritesheet SheetWithGrid(int columns, int rows)
    {
        var sheet = Sheet();
        sheet.ConfigureGrid(columns * 16, rows * 16);
        return sheet;
    }

    private static (GameScene Scene, EngineContext Context) Scene(bool playing)
    {
        var context = new EngineContext { PlayState = playing };
        var scene = new GameScene(context);
        return (scene, context);
    }

    private static AnimationComponent AddAnimation(
        GameObject entity,
        string sheetPath = "heroes",
        bool addSprite = true)
    {
        if (addSprite)
            entity.AddComponent<SpriteComponent>();
        var animation = entity.AddComponent<AnimationComponent>();
        animation.SpriteSheetPath = sheetPath;
        return animation;
    }

    [Fact]
    public void OnEnabledAutoAddsAEnabledSpriteWhenMissing()
    {
        var entity = new GameObject { Name = "Hero" };
        var animation = entity.AddComponent<AnimationComponent>();

        var sprite = entity.GetComponent<SpriteComponent>();
        Assert.NotNull(sprite);
        Assert.True(sprite!.isEnabled);
        Assert.Same(sprite, animation.Sprite);
    }

    [Fact]
    public void OnDisabledHandsTheAuthoredLookBack()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        animation.Frames = new List<int> { 0, 1, 2 };

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.016f, playModeActive: true);
        Assert.NotNull(sprite.OverrideSourceRectangle);

        animation.isEnabled = false;

        Assert.Null(sprite.OverrideTexture);
        Assert.Null(sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void PlayModePushesFrameRectanglesOntoTheSpriteOverrideSurface()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        animation.Frames = new List<int> { 3, 1 };
        animation.Fps = 10f;

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        // Half a frame interval: no advance, so slice Frames[0] = 3 shows.
        scene.Update(0.05f, playModeActive: true);

        Assert.Equal(new Rectangle(48, 0, 16, 16), sprite.OverrideSourceRectangle);
        Assert.Equal(0, animation.CurrentFrame);

        // A full interval advances to Frames[1] = 1.
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(new Rectangle(16, 0, 16, 16), sprite.OverrideSourceRectangle);
        Assert.Equal(1, animation.CurrentFrame);
    }

    [Fact]
    public void EmptyFramesPlaysEverySheetCellInRowMajorOrder()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 1);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        Assert.Empty(animation.Frames);
        animation.Fps = 10f;

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        // One interval: index 0 -> 1 of the four implicit cells.
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, animation.CurrentFrame);
        Assert.Equal(sheet.CellRectangle(1), sprite.OverrideSourceRectangle);

        // Wraps after the last of the four cells.
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, animation.CurrentFrame);
        Assert.Equal(sheet.CellRectangle(0), sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void PushFrameClampsStaleCurrentFrameToTheResolvedFrames()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        animation.Frames = new List<int> { 5 };
        animation.CurrentFrame = 7; // stale authored index beyond the one-frame list

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(sheet.CellRectangle(5), sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void LoopWrapsAndNonLoopStopsOnTheLastFrame()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        AddAnimation(entity);
        var animation = entity.GetComponent<AnimationComponent>()!;
        animation.Frames = new List<int> { 0, 1 };
        animation.Fps = 10f;

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, animation.CurrentFrame);

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, animation.CurrentFrame);

        animation.Loop = false;
        animation.CurrentFrame = 1;
        animation.Playing = true;
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, animation.CurrentFrame);
        Assert.False(animation.Playing);
    }

    [Fact]
    public void FpsAndSpeedGateAdvancement()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        AddAnimation(entity);
        var animation = entity.GetComponent<AnimationComponent>()!;
        animation.Frames = new List<int> { 0, 1 };
        animation.Fps = 2f;   // one frame per 0.5 s

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, animation.CurrentFrame);

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(0, animation.CurrentFrame);

        scene.Update(0.4f, playModeActive: true);
        Assert.Equal(1, animation.CurrentFrame);

        // Speed 2 doubles the effective rate.
        animation.CurrentFrame = 0;
        animation.Speed = 2f;
        scene.Update(0.25f, playModeActive: true);
        Assert.Equal(1, animation.CurrentFrame);
    }

    [Fact]
    public void StoppedSceneClearsOverridesAndReseedsTheStartFrame()
    {
        var (scene, context) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        animation.Frames = new List<int> { 0, 1, 2 };
        animation.Fps = 10f;

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.1f, playModeActive: true);
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(2, animation.CurrentFrame);
        Assert.NotNull(sprite.OverrideSourceRectangle);

        context.PlayState = false;
        scene.Systems.animationSystem.TickWhenNotPlaying();

        Assert.Null(sprite.OverrideSourceRectangle);
        Assert.Equal(0, animation.CurrentFrame);

        context.PlayState = true;
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(new Rectangle(0, 0, 16, 16), sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void ComponentRemovalHandsTheLookBack()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        var animation = AddAnimation(entity);
        animation.Frames = new List<int> { 0 };

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.016f, playModeActive: true);
        Assert.NotNull(sprite.OverrideSourceRectangle);

        scene.Entities.RemoveComponentFromEntity<AnimationComponent>(entity);
        scene.Update(0.016f, playModeActive: true);

        Assert.Null(sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void OutOfRangeSlicesAreSkippedWithOneWarning()
    {
        var (scene, _) = Scene(playing: true);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        AddAnimation(entity);
        var animation = entity.GetComponent<AnimationComponent>()!;
        animation.Frames = new List<int> { 99 };

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.016f, playModeActive: true);
        scene.Update(0.016f, playModeActive: true);
        scene.Update(0.016f, playModeActive: true);

        Assert.Null(sprite.OverrideTexture);
        Assert.Null(sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void MissingSheetKeepsTheAuthoredSpriteLook()
    {
        var (scene, _) = Scene(playing: true);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.TexturePath = "tiles/hero";
        AddAnimation(entity);

        scene.Systems.animationSystem.SheetResolver = _ => null;

        scene.Update(0.016f, playModeActive: true);

        Assert.Null(sprite.OverrideTexture);
        Assert.Null(sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void EditModeNeverDrivesTheSprite()
    {
        var (scene, _) = Scene(playing: false);
        var sheet = SheetWithGrid(4, 2);
        var entity = scene.Spawn("Hero");
        var sprite = entity.AddComponent<SpriteComponent>();
        AddAnimation(entity);

        scene.Systems.animationSystem.SheetResolver = _ => sheet;

        scene.Update(0.016f, playModeActive: false);

        Assert.Null(sprite.OverrideSourceRectangle);
    }

    [Fact]
    public void AnimationComponentSettingsRoundTrip()
    {
        var source = new AnimationComponent
        {
            SpriteSheetPath = "heroes",
            Frames = new List<int> { 3, 1, 0 },
            Fps = 12f,
            Loop = false,
            Speed = 1.5f,
            Playing = true,
            CurrentFrame = 2,
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var loaded = new AnimationComponent();
        ComponentSerializer.ImportComponent(loaded, exported);

        Assert.Equal("heroes", loaded.SpriteSheetPath);
        Assert.Equal(new[] { 3, 1, 0 }, loaded.Frames);
        Assert.Equal(12f, loaded.Fps);
        Assert.False(loaded.Loop);
        Assert.Equal(1.5f, loaded.Speed);
        Assert.True(loaded.Playing);
        Assert.Equal(2, loaded.CurrentFrame);
    }

    [Fact]
    public void SerializerRepairRoundTripsVector3Colours()
    {
        var source = new SpriteComponent { Colour = new Vector3(120f, 20f, 220f) };

        var exported = ComponentSerializer.ExportComponent(source);
        var loaded = new SpriteComponent();
        ComponentSerializer.ImportComponent(loaded, exported);

        Assert.Equal(new Vector3(120f, 20f, 220f), loaded.Colour);
    }

    [Fact]
    public void SerializerRepairRoundTripsVector4AndEmbeddedPrimitives()
    {
        var source = new Vector4FixtureComponent
        {
            Tint = new Vector4(0.25f, 0.5f, 0.75f, 1f),
            Steps = new List<int> { 3, 1, 4, 1, 5 },
        };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.IsType<Dictionary<string, float>>(exported["Tint"]);
        Assert.Equal(new List<int> { 3, 1, 4, 1, 5 }, exported["Steps"]);

        var loaded = new Vector4FixtureComponent();
        ComponentSerializer.ImportComponent(loaded, exported);
        ComponentSerializer.ResolveComponentReferences(loaded, exported, new Dictionary<Guid, GameObject>());

        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1f), loaded.Tint);
        Assert.Equal(new List<int> { 3, 1, 4, 1, 5 }, loaded.Steps);
    }

    [Fact]
    public void SpriteImportStaysEnabledInBothComponentOrders()
    {
        // Animation listed before the sprite: OnEnabled auto-adds a sprite, and
        // the DTO's own sprite entry takes the replacement branch in
        // GameObjectSerializer — which must enable the imported sprite.
        var animatedFirst = new GameObject { Name = "A" };
        animatedFirst.AddComponent<AnimationComponent>();
        animatedFirst.AddComponent<SpriteComponent>();

        // Sprite listed first: the normal AddComponent path.
        var spriteFirst = new GameObject { Name = "B" };
        spriteFirst.AddComponent<SpriteComponent>();
        spriteFirst.AddComponent<AnimationComponent>();

        foreach (var go in new[] { animatedFirst, spriteFirst })
        {
            var dto = GameObjectSerializer.ExportGameObject(go);
            var imported = GameObjectSerializer.ImportGameObject(dto);

            var sprite = imported.GetComponent<SpriteComponent>();
            var animation = imported.GetComponent<AnimationComponent>();
            Assert.True(sprite!.isEnabled, $"{go.Name}: imported sprite must be enabled");
            Assert.True(animation!.isEnabled, $"{go.Name}: imported animation must be enabled");
        }
    }

    [Fact]
    public void PlayingUpdateDefersSheetTextureLoadUntilContentManagerIsWired()
    {
        // Regression: editor Stop reloads the host while a stale play flag can
        // run one Update before Render wires the ContentManager. The animation
        // system used to call Spritesheet.LoadTexture(null) and throw.
        var root = Path.Combine(Path.GetTempPath(), $"t2d-anim-content-{Guid.NewGuid():N}");
        var sheets = Path.Combine(root, "Content", "Assets", "Spritesheets");
        Directory.CreateDirectory(sheets);
        try
        {
            File.WriteAllText(Path.Combine(sheets, "heroes.sprsheet"),
                "Version: 1\nName: heroes\nTexturePath: heroes\nCellWidth: 16\nCellHeight: 16\nSpacing: 0\nMargin: 0\nSlices: []\n");

            var context = new EngineContext { PlayState = true, CurrentProjectRoot = root };
            var scene = new GameScene(context);
            var entity = scene.Spawn("Hero");
            entity.AddComponent<SpriteComponent>();
            var animation = entity.AddComponent<AnimationComponent>();
            animation.SpriteSheetPath = "heroes";

            var exception = Record.Exception(() => scene.Update(0.016f, playModeActive: true));

            Assert.Null(exception);
            Assert.Null(entity.GetComponent<SpriteComponent>()!.OverrideSourceRectangle);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class Vector4FixtureComponent : GameComponent
{
    public Vector4 Tint;
    public List<int> Steps = new();
}
