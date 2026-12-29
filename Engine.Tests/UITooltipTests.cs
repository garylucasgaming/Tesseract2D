using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// SpriteFont tooltip component: serialized defaults, hover-delay state
/// machine, target resolution, and end-to-end hover/pointer tracking through
/// UIInputSystem. Rendering rides the canvas overlay pass on the shared
/// SpriteBatch (not exercised headlessly).
/// </summary>
public sealed class UITooltipTests
{
    private sealed class TestElement : UIElementComponent { }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, UICanvasComponent Canvas) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        return (scene, source, session, canvas);
    }

    private static GameObject SpawnRect(GameScene scene, GameObject? parent, string name,
        float x, float y, float width, float height)
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parent);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return go;
    }

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 mouse)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = false;
        source.KeyboardState = new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void DefaultsAreInertAndSerializable()
    {
        var tooltip = new UITooltipComponent();
        Assert.Equal("", tooltip.Text);
        Assert.Null(tooltip.Target);
        Assert.Equal(0.5f, tooltip.ShowDelay);
        Assert.True(tooltip.FollowCursor);
        Assert.False(tooltip.RaycastTarget);
        Assert.False(tooltip.IsTooltipVisible);
        Assert.Equal(0f, tooltip.HoverTime);

        var source = new UITooltipComponent
        {
            Text = "Hint",
            FontAssetPath = "Fonts/Default",
            TextSize = 24f,
            TextColor = new Vector3(240f, 230f, 220f),
            ShowDelay = 0.25f,
            FollowCursor = false,
            CursorOffset = new Vector2(8f, 12f),
            BackgroundColor = new Vector3(10f, 20f, 30f),
            BackgroundOpacity = 0.75f,
            Padding = 5f
        };
        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new UITooltipComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal("Hint", restored.Text);
        Assert.Equal("Fonts/Default", restored.FontAssetPath);
        Assert.Equal(24f, restored.TextSize);
        Assert.Equal(new Vector3(240f, 230f, 220f), restored.TextColor);
        Assert.Equal(0.25f, restored.ShowDelay);
        Assert.False(restored.FollowCursor);
        Assert.Equal(new Vector2(8f, 12f), restored.CursorOffset);
        Assert.Equal(new Vector3(10f, 20f, 30f), restored.BackgroundColor);
        Assert.Equal(0.75f, restored.BackgroundOpacity);
        Assert.Equal(5f, restored.Padding);
        Assert.False(exported.ContainsKey(nameof(UITooltipComponent.IsTooltipVisible)));
        Assert.False(exported.ContainsKey(nameof(UITooltipComponent.HoverTime)));
    }

    [Fact]
    public void AdvanceHoverHonorsDelayAndResetsWhenNotHovered()
    {
        var tooltip = new UITooltipComponent { Text = "Hint", ShowDelay = 0.5f };
        tooltip.isEnabled = true;

        Assert.False(tooltip.AdvanceHover(0.2f, true));
        Assert.Equal(0.2f, tooltip.HoverTime, 4);
        Assert.False(tooltip.IsTooltipVisible);

        Assert.False(tooltip.AdvanceHover(0.2f, true));
        Assert.False(tooltip.IsTooltipVisible);

        Assert.True(tooltip.AdvanceHover(0.15f, true));
        Assert.True(tooltip.IsTooltipVisible);
        Assert.Equal(0.55f, tooltip.HoverTime, 4);

        Assert.False(tooltip.AdvanceHover(0.1f, false));
        Assert.False(tooltip.IsTooltipVisible);
        Assert.Equal(0f, tooltip.HoverTime);
    }

    [Fact]
    public void EmptyTextOrDisabledTooltipNeverShows()
    {
        var empty = new UITooltipComponent { ShowDelay = 0f };
        empty.isEnabled = true;
        Assert.False(empty.AdvanceHover(1f, true));
        Assert.False(empty.IsTooltipVisible);

        var disabled = new UITooltipComponent { Text = "Hint", ShowDelay = 0f };
        Assert.False(disabled.AdvanceHover(1f, true));
        Assert.False(disabled.IsTooltipVisible);

        var immediate = new UITooltipComponent { Text = "Hint", ShowDelay = 0f };
        immediate.isEnabled = true;
        Assert.True(immediate.AdvanceHover(0f, true));
    }

    [Fact]
    public void TargetFallsBackToParentThenSelf()
    {
        var (scene, _, _, canvas) = CreateScene();
        var target = SpawnRect(scene, canvas.gameObject, "Target", 0f, 0f, 50f, 50f)
            .AddComponent<TestElement>();
        var tooltip = SpawnRect(scene, target.gameObject, "Tooltip", 0f, 0f, 10f, 10f)
            .AddComponent<UITooltipComponent>();

        Assert.Same(target, tooltip.ResolveTargetElement());

        var other = SpawnRect(scene, canvas.gameObject, "Other", 100f, 0f, 50f, 50f)
            .AddComponent<TestElement>();
        tooltip.Target = other.gameObject;
        Assert.Same(other, tooltip.ResolveTargetElement());

        tooltip.Target = null;
        var standalone = SpawnRect(scene, canvas.gameObject, "Standalone", 0f, 100f, 10f, 10f);
        var standaloneTooltip = standalone.AddComponent<UITooltipComponent>();
        Assert.Same(standaloneTooltip, standaloneTooltip.ResolveTargetElement());
    }

    [Fact]
    public void InputSystemShowsTooltipAfterDelayAndTracksPointer()
    {
        var (scene, source, session, canvas) = CreateScene();
        var target = SpawnRect(scene, canvas.gameObject, "Target", 100f, 100f, 64f, 64f)
            .AddComponent<TestElement>();
        var tooltip = SpawnRect(scene, canvas.gameObject, "Tooltip", 300f, 300f, 10f, 10f)
            .AddComponent<UITooltipComponent>();
        tooltip.Target = target.gameObject;
        tooltip.Text = "Hint";
        tooltip.ShowDelay = 0.2f;
        tooltip.FollowCursor = true;
        canvas.ReloadChildren();

        var pointer = new Vector2(120f, 120f);
        Tick(scene, source, session, pointer);
        Assert.False(tooltip.IsTooltipVisible);
        Assert.Equal(pointer, tooltip.PointerPosition);

        // Still under the 0.2s delay (three frames ≈ 0.05s).
        Tick(scene, source, session, pointer);
        Tick(scene, source, session, pointer);
        Assert.False(tooltip.IsTooltipVisible);

        // Move pointer inside target and cross the delay threshold.
        for(int i = 0; i < 12; i++)
            Tick(scene, source, session, pointer);
        Assert.True(tooltip.IsTooltipVisible);
        Assert.Equal(pointer, tooltip.PointerPosition);

        // Leaving the target hides immediately and resets the timer.
        Tick(scene, source, session, new Vector2(400f, 400f));
        Assert.False(tooltip.IsTooltipVisible);
        Assert.Equal(0f, tooltip.HoverTime);
    }
}
