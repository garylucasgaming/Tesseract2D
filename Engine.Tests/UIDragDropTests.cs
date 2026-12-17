using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// UI drag-and-drop end to end through <c>UIInputSystem</c>: press inside a
/// draggable canvas child starts the drag and moves the element with the
/// mouse; releasing over a <see cref="UIDropTargetComponent"/> sibling fires
/// the Dropped/ReceivedDrop pair with the target resolved; releasing over
/// nothing still fires Dropped with a null target.
/// </summary>
public sealed class UIDragDropTests
{
    private sealed class TestElement : UIElementComponent { }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, GameObject Card, UIDragDropComponent Drag, GameObject Slot, UIDropTargetComponent Drop) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var card = scene.Spawn("Card", 100f, 100f);
        card.SetParent(canvasGo);
        card.AddComponent<TestElement>();
        var cardTransform = card.GetComponent<TransformComponent>()!;
        cardTransform.SizeX = 64f;
        cardTransform.SizeY = 64f;
        var drag = card.AddComponent<UIDragDropComponent>();

        var slot = scene.Spawn("Slot", 300f, 300f);
        slot.SetParent(canvasGo);
        slot.AddComponent<TestElement>();
        var slotTransform = slot.GetComponent<TransformComponent>()!;
        slotTransform.SizeX = 64f;
        slotTransform.SizeY = 64f;
        var drop = slot.AddComponent<UIDropTargetComponent>();

        canvas.ReloadChildren();
        return (scene, source, session, card, drag, slot, drop);
    }

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        session.InputManager.Update(); // refresh InputManager state from the source
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void PressInsideDraggableStartsTheDragAndFollowsTheMouse()
    {
        var (scene, source, session, card, drag, slot, drop) = CreateScene();

        // Press inside the card rect (100..164 × 100..164).
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.True(drag.IsDragging);

        // Move while held: the element's transform follows (grab offset preserved).
        Tick(scene, source, session, new Vector2(220f, 250f), true);
        var transform = card.GetComponent<TransformComponent>()!;
        // Grab offset was (20,20): draw position = mouse - offset = (200,230).
        Assert.Equal(200f, transform.WorldPosition.X, 3f);
        Assert.Equal(230f, transform.WorldPosition.Y, 3f);

        // Release away from the slot: drag ends, no drop target.
        Tick(scene, source, session, new Vector2(220f, 250f), false);
        Assert.False(drag.IsDragging);
        Assert.Null(drag.LastDropTarget);
        Assert.Null(drop.LastDraggedElement);
    }

    [Fact]
    public void ReleaseOverADropTargetFiresBothEvents()
    {
        var (scene, source, session, card, drag, slot, drop) = CreateScene();

        var slotTransform = slot.GetComponent<TransformComponent>()!;

        // Drag the card so its rect lands over the slot's rect (300..364), then release.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Tick(scene, source, session, new Vector2(320f, 320f), true);
        // The card's rect now covers (300..364 × 300..364); the release point sits in both.
        Tick(scene, source, session, new Vector2(320f, 320f), false);

        Assert.False(drag.IsDragging);
        Assert.Equal(slot, drag.LastDropTarget);
        Assert.Equal(card, drop.LastDraggedElement);
        Assert.Equal(300f, slotTransform.WorldPosition.X, 3f); // target did not move
    }

    [Fact]
    public void PressOutsideTheDraggableDoesNotStartADrag()
    {
        var (scene, source, session, card, drag, slot, drop) = CreateScene();

        Tick(scene, source, session, new Vector2(500f, 500f), true);
        Tick(scene, source, session, new Vector2(500f, 500f), false);

        Assert.False(drag.IsDragging);
        Assert.Null(drag.LastDropTarget);
    }

    [Fact]
    public void ReleaseBetweenTwoOverlappingTargetsResolvesTheTopmostDrawn()
    {
        // ChildElements order is draw order (later = drawn on top), so the
        // target added LAST wins when both rects contain the release point.
        var (scene, source, session, card, drag, slot, drop) = CreateScene();

        // Add a second drop target overlapping the slot's rect, parented
        // after it in canvas order → drawn on top.
        var topZone = scene.Spawn("TopZone", 290f, 290f);
        topZone.SetParent(slot.Parent!);
        topZone.AddComponent<TestElement>();
        var topTransform = topZone.GetComponent<TransformComponent>()!;
        topTransform.SizeX = 64f;
        topTransform.SizeY = 64f;
        var topDrop = topZone.AddComponent<UIDropTargetComponent>();

        var canvas = slot.Parent!.GetComponent<UICanvasComponent>()!;
        canvas.ReloadChildren(); // ChildElements now [card, slot, topZone]

        // Drag the card over the overlap zone (290..354 vs 300..364 overlap
        // at 300..354) and release there: the topmost-drawn (topZone) wins.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Tick(scene, source, session, new Vector2(320f, 320f), true);
        Tick(scene, source, session, new Vector2(320f, 320f), false);

        Assert.Equal(topZone, drag.LastDropTarget);
        Assert.Equal(card, topDrop.LastDraggedElement);
        Assert.Null(drop.LastDraggedElement); // the slot under it was not chosen
    }

    [Fact]
    public void EditorPreviewTicksNeverStartADrag()
    {
        // PlayState = false (editor preview): the press inside the draggable
        // starts nothing — authored UI transforms never drift.
        var context = new EngineContext { PlayState = false };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var card = scene.Spawn("Card", 100f, 100f);
        card.SetParent(canvasGo);
        card.AddComponent<TestElement>();
        card.GetComponent<TransformComponent>()!.SizeX = 64f;
        var drag = card.AddComponent<UIDragDropComponent>();
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Tick(scene, source, session, new Vector2(220f, 250f), true);

        Assert.False(drag.IsDragging);
        Assert.Equal(100f, card.GetComponent<TransformComponent>()!.WorldPosition.X, 3);
        Assert.Equal(100f, card.GetComponent<TransformComponent>()!.WorldPosition.Y, 3);
    }

    [Fact]
    public void DisabledDragComponentIsNotDraggable()
    {
        var (scene, source, session, card, drag, slot, drop) = CreateScene();
        drag.isEnabled = false;

        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.False(drag.IsDragging);

        var transform = card.GetComponent<TransformComponent>()!;
        Assert.Equal(100f, transform.WorldPosition.X, 3f);
    }
}

