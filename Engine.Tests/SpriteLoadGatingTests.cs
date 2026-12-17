using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Xunit;

namespace Engine.Tests;

// Load-pass gating: SystemsManager.ContentLoadVersion is the version
// SpriteRenderSystem.LoadSprites compares against to skip the per-frame
// re-check of every hooked sprite's load state. These tests pin the bump
// sites that feed it (the LoadSprites early-out itself needs a live
// ContentManager and is exercised by the render pass).
public class SpriteLoadGatingTests
{
    [Fact]
    public void AddingAComponentBumpsTheSceneLoadVersion()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        int before = scene.Systems.ContentLoadVersion;

        entity.AddComponent(new SpriteComponent());

        // AddComponent bumps via both the registration path and the
        // component's (re)enable — assert the version moved, not an exact
        // bump count.
        Assert.True(scene.Systems.ContentLoadVersion > before);
    }

    [Fact]
    public void ChangingSpriteAssetKeysBumpsTheSceneLoadVersion()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());
        var sprite = entity.GetComponent<SpriteComponent>()!;

        int before = scene.Systems.ContentLoadVersion;
        sprite.TexturePath = "some/texture";
        Assert.Equal(before + 1, scene.Systems.ContentLoadVersion);

        before = scene.Systems.ContentLoadVersion;
        sprite.NormalMapPath = "some/normal";
        Assert.Equal(before + 1, scene.Systems.ContentLoadVersion);

        before = scene.Systems.ContentLoadVersion;
        sprite.ReleaseLoadedAssets();
        Assert.Equal(before + 1, scene.Systems.ContentLoadVersion);
    }

    [Fact]
    public void UnattachedSpriteKeyChangeDoesNotThrow()
    {
        // Deserialization constructs and imports components before they are
        // attached to a scene: the bump must be a no-op there (the
        // AddComponent registration bump covers the pass).
        var sprite = new SpriteComponent();
        sprite.TexturePath = "some/texture";
        sprite.NormalMapPath = "some/normal";
        sprite.ReleaseLoadedAssets();
    }

    [Fact]
    public void ChangingSheetOrSliceBumpsTheSceneLoadVersionAndReArms()
    {
        // N4 follow-up: the sheet key and the slice are load-gated setters
        // like TexturePath — a live edit must both bump the version (the
        // next load pass runs) and clear isSpriteLoaded (the pass actually
        // re-loads the sprite instead of trusting the old slice).
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());
        var sprite = entity.GetComponent<SpriteComponent>()!;
        sprite.isSpriteLoaded = true;

        int before = scene.Systems.ContentLoadVersion;
        sprite.SpriteSheetPath = "cells";
        Assert.Equal(before + 1, scene.Systems.ContentLoadVersion);
        Assert.False(sprite.isSpriteLoaded);

        before = scene.Systems.ContentLoadVersion;
        sprite.SliceIndex = 2;
        Assert.Equal(before + 1, scene.Systems.ContentLoadVersion);
        Assert.False(sprite.isSpriteLoaded);
    }
}
