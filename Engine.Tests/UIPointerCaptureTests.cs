using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// UI-click-versus-world pointer routing (doc 35 §2.5): <c>UIInputSystem</c>
/// hit-tests pointer press edges against enabled canvas elements and marks the
/// consumed ones on the session's <see cref="InputManager"/>; world/gameplay
/// consumers query <see cref="Input.WasPointerConsumedByUI"/> and skip the
/// consumed edge. A click over UI must not reach the world; a click over empty
/// space must. The world side here is a <see cref="ScriptComponent"/> standing
/// in for Survival's ClickMoveController click reader, exercised through the
/// real systems ordering (UI band before ScriptComponentSystem).
/// </summary>
public sealed class UIPointerCaptureTests
{
    private sealed class TestElement : UIElementComponent { }

    /// <summary>World-side stand-in for ClickMoveController's click reader: acts on every unconsumed left press.</summary>
    private sealed class WorldClickScript : ScriptComponent
    {
        public int WorldClicks;
        public bool LastPressWasConsumed;

        public override void Start()
        {
            if(!IsActive)
                IsActive = true;
        }

        public override void Update()
        {
            if(!Input.WasPressed(MouseButton.Left))
                return;

            LastPressWasConsumed = Input.WasPointerConsumedByUI(MouseButton.Left);
            if(!LastPressWasConsumed)
                WorldClicks++;
        }
    }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, UICanvasComponent Canvas, UIElementComponent Element, WorldClickScript World) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source); // registers the static Input façade
        var scene = new GameScene(context, session: session);

        // Screen-space canvas (PlayState is true), one element covering 100..164 × 100..164.
        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var panelGo = scene.Spawn("Panel", 100f, 100f);
        panelGo.SetParent(canvasGo);
        var element = panelGo.AddComponent<TestElement>();
        var panelTransform = panelGo.GetComponent<TransformComponent>()!;
        panelTransform.SizeX = 64f;
        panelTransform.SizeY = 64f;
        canvas.ReloadChildren();

        var worldGo = scene.Spawn("WorldListener", 0f, 0f);
        var world = worldGo.AddComponent<WorldClickScript>();

        return (scene, source, session, canvas, element, world);
    }

    /// <summary>Mirrors the host frame: InputManager capture first, then the system loop.</summary>
    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void ClickOverUiIsConsumedAndNeverReachesTheWorld()
    {
        var (scene, source, session, _, element, world) = CreateScene();

        // Press inside the panel rect (100..164 × 100..164).
        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.True(element.isClicked); // UI owned the click
        Assert.Equal(0, world.WorldClicks); // world never saw it
        Assert.True(world.LastPressWasConsumed);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void ClickOverEmptySpaceReachesTheWorld()
    {
        var (scene, source, session, _, element, world) = CreateScene();

        // Press outside every element rect.
        Tick(scene, source, session, new Vector2(400f, 300f), true);

        Assert.False(element.isClicked);
        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void ConsumptionIsFrameScopedAndDoesNotBlockTheNextUnconsumedPress()
    {
        var (scene, source, session, _, _, world) = CreateScene();

        // Frame N: press over UI — consumed, world silent.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(0, world.WorldClicks);
        Assert.True(world.LastPressWasConsumed);

        // Frame N+1: release (no new press edge; the consumed flag was cleared
        // by the frame's InputManager capture before any system ran).
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(0, world.WorldClicks);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        // Frame N+2: a fresh press over empty space still reaches the world.
        Tick(scene, source, session, new Vector2(400f, 300f), true);
        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
    }

    [Fact]
    public void PressOverADisabledElementIsNotConsumed()
    {
        var (scene, source, session, canvas, element, world) = CreateScene();

        element.isEnabled = false;

        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);

        // Inactive canvases are skipped entirely by the hit-test pass too.
        element.isEnabled = true;
        canvas.IsActive = false;
        world.WorldClicks = 0;

        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
        Tick(scene, source, session, new Vector2(120f, 120f), false); // release previous press
        Tick(scene, source, session, new Vector2(120f, 120f), true); // fresh press, canvas inactive

        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
    }
}
