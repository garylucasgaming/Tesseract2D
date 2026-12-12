using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Xunit;

namespace Engine.Tests;

// BF29 — UI hierarchy version counter: LoadSprites/RenderUI canvas rebuilds
// are gated behind a per-canvas version instead of running every frame.
public class UIBuildCounterTests
{
    // Bare UI element: no sprite/label loads, so CheckAndSyncHierarchy needs
    // no ContentManager at all.
    public sealed class BareElementComponent : UIElementComponent
    {
    }

    private static UICanvasComponent CreateCanvas(out GameObject canvasGo)
    {
        canvasGo = new GameObject();
        return canvasGo.AddComponent<UICanvasComponent>();
    }

    private static GameObject AddChild(GameObject parent)
    {
        var child = new GameObject();
        child.AddComponent(new BareElementComponent());
        parent.AddChild(child);
        return child;
    }

    [Fact]
    public void FirstSyncBuildsOnceAndRecordsVersion()
    {
        var canvas = CreateCanvas(out var canvasGo);
        AddChild(canvasGo);

        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(1, canvas.RebuildCount);
        Assert.True(canvas.isInitialized);
        Assert.Equal(canvas.HierarchyVersion, canvas.LastBuiltVersion);
        Assert.Single(canvas.ChildElements);
    }

    [Fact]
    public void UnchangedHierarchyIsNotRebuilt()
    {
        var canvas = CreateCanvas(out var canvasGo);
        AddChild(canvasGo);

        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        canvas.CheckAndSyncHierarchy(null);
        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(1, canvas.RebuildCount);
        Assert.Equal(versionAfterBuild, canvas.HierarchyVersion);
        Assert.Equal(versionAfterBuild, canvas.LastBuiltVersion);
    }

    [Fact]
    public void AddedChildTriggersRebuild()
    {
        var canvas = CreateCanvas(out var canvasGo);
        AddChild(canvasGo);
        canvas.CheckAndSyncHierarchy(null);

        AddChild(canvasGo);
        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(2, canvas.RebuildCount);
        Assert.Equal(2, canvas.ChildElements.Count);
    }

    [Fact]
    public void RemovedChildTriggersRebuild()
    {
        var canvas = CreateCanvas(out var canvasGo);
        var child = AddChild(canvasGo);
        canvas.CheckAndSyncHierarchy(null);

        canvasGo.RemoveChild(child);
        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(2, canvas.RebuildCount);
        Assert.Empty(canvas.ChildElements);
    }

    [Fact]
    public void ReparentedGrandchildTriggersRebuild()
    {
        var canvas = CreateCanvas(out var canvasGo);
        var branch = AddChild(canvasGo);
        var grandchild = AddChild(branch);
        canvas.CheckAndSyncHierarchy(null);
        Assert.Equal(2, canvas.ChildElements.Count);

        branch.RemoveChild(grandchild);
        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(2, canvas.RebuildCount);
        Assert.Single(canvas.ChildElements);
    }

    [Fact]
    public void DrawLayerChangeBumpsVersionAndRebuilds()
    {
        var canvas = CreateCanvas(out var canvasGo);
        AddChild(canvasGo);
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        canvas.CanvasDrawLayer = DrawLayer.Default;

        Assert.Equal(versionAfterBuild + 1, canvas.HierarchyVersion);

        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(2, canvas.RebuildCount);
        Assert.Equal(canvas.HierarchyVersion, canvas.LastBuiltVersion);
    }

    [Fact]
    public void SettingDrawLayerToSameValueDoesNotBump()
    {
        var canvas = CreateCanvas(out var canvasGo);
        AddChild(canvasGo);
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        canvas.CanvasDrawLayer = canvas.CanvasDrawLayer;

        Assert.Equal(versionAfterBuild, canvas.HierarchyVersion);
    }

    [Fact]
    public void LabelFontAssetChangeBumpsOwningCanvas()
    {
        var canvas = CreateCanvas(out var canvasGo);
        var child = AddChild(canvasGo);
        child.AddComponent(new LabelComponent());
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        child.GetComponent<LabelComponent>()!.FontAssetPath = "fonts/other";

        Assert.Equal(versionAfterBuild + 1, canvas.HierarchyVersion);

        // The font load itself fails without a ContentManager (logged, caught
        // inside LoadSprites) — the assertion here is the rebuild, not the font.
        canvas.CheckAndSyncHierarchy(null);

        Assert.Equal(2, canvas.RebuildCount);
    }

    [Fact]
    public void SettingLabelFontAssetToSameValueDoesNotBump()
    {
        var canvas = CreateCanvas(out var canvasGo);
        var child = AddChild(canvasGo);
        var label = new LabelComponent { FontAssetPath = "fonts/one" };
        child.AddComponent(label);
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        label.FontAssetPath = "fonts/one";

        Assert.Equal(versionAfterBuild, canvas.HierarchyVersion);
    }

    [Fact]
    public void LabelTextChangeDoesNotBumpBuildVersion()
    {
        // Pure draw-time state is read live by the render loop; bumping on it
        // would put per-frame label updates back onto the rebuild path.
        var canvas = CreateCanvas(out var canvasGo);
        var child = AddChild(canvasGo);
        child.AddComponent(new LabelComponent());
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        child.GetComponent<LabelComponent>()!.Text = "updated";

        Assert.Equal(versionAfterBuild, canvas.HierarchyVersion);
    }

    [Fact]
    public void EntityChangedBumpsAncestorCanvasVersion()
    {
        var scene = new GameScene();
        var canvasGo = new GameObject();
        canvasGo.AddComponent<UICanvasComponent>();
        var child = AddChild(canvasGo);
        scene.AddGameObject(canvasGo);
        scene.AddGameObject(child);

        var canvas = canvasGo.GetComponent<UICanvasComponent>()!;
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        scene.Systems.OnEntityChanged(child);

        Assert.Equal(versionAfterBuild + 1, canvas.HierarchyVersion);
    }

    [Fact]
    public void EntityChangedOnNonUiEntityDoesNotBumpCanvas()
    {
        var scene = new GameScene();
        var canvasGo = new GameObject();
        canvasGo.AddComponent<UICanvasComponent>();
        scene.AddGameObject(canvasGo);

        var canvas = canvasGo.GetComponent<UICanvasComponent>()!;
        canvas.CheckAndSyncHierarchy(null);
        var versionAfterBuild = canvas.HierarchyVersion;

        var plainEntity = new GameObject();
        plainEntity.AddComponent(new PrimitiveFixtureComponent());
        scene.AddGameObject(plainEntity);

        Assert.Equal(versionAfterBuild, canvas.HierarchyVersion);
    }
}
