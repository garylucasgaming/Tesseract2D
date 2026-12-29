using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;
using Vector3 = Microsoft.Xna.Framework.Vector3;

namespace Engine.Tests;

/// <summary>
/// Shared selectable visual-state layer: per-state sprite/tint multipliers,
/// state priority, optional smooth tint transition, serialization, and its
/// consistent application to button/toggle/slider/dropdown plus list-box item
/// pointer and focus selection.
/// </summary>
public sealed class UISelectableTests
{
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

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session,
        Vector2 mouse, bool leftDown, Keys[]? keys = null)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = keys is { Length: > 0 } ? new KeyboardState(keys) : new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        source.ScrollWheelValue = 0;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static (GameObject Go, T Component) SpawnWidget<T>(GameScene scene, GameObject parentNode, string name,
        float x, float y, float sizeX, float sizeY) where T : UIElementComponent, new()
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parentNode);
        var component = go.AddComponent<T>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = sizeX;
        transform.SizeY = sizeY;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, component);
    }

    // --- shared layer --------------------------------------------------------

    [Fact]
    public void SelectableDefaultsAreInert()
    {
        var selectable = new UISelectableComponent();
        Assert.False(selectable.IsSelected);
        Assert.Equal(UISelectableTransitionMode.Instant, selectable.TransitionMode);
        Assert.Equal(0f, selectable.DisabledTintMultiplier);
        Assert.False(selectable.HasAuthoredStateSprites);

        var sprite = new SpriteComponent { Colour = new Vector3(200f, 200f, 200f) };

        selectable.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false);
        Assert.Equal(UISelectableVisualState.Hovered, selectable.CurrentVisualState);
        Assert.Equal(200f, sprite.Colour.X, 3f);
        Assert.Null(sprite.OverrideTexture);

        selectable.Apply(sprite, isHovered: true, isPressed: true, isDisabled: true, isSelected: true);
        Assert.Equal(UISelectableVisualState.Disabled, selectable.CurrentVisualState);
        Assert.Equal(200f, sprite.Colour.X, 3f);
        Assert.Null(sprite.OverrideTexture);
    }

    [Fact]
    public void SelectableStatePriorityAndTintMultipliers()
    {
        var selectable = new UISelectableComponent
        {
            HoverColor = new Vector3(0.5f),
            PressedColor = new Vector3(0.25f),
            DisabledColor = new Vector3(0.1f),
            SelectedColor = new Vector3(0.75f),
            IsSelected = true,
        };
        var sprite = new SpriteComponent { Colour = new Vector3(200f, 200f, 200f) };

        // Selected wins over hovered so selection stays visible under the pointer.
        selectable.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false);
        Assert.Equal(UISelectableVisualState.Selected, selectable.CurrentVisualState);
        Assert.Equal(150f, sprite.Colour.X, 3f);

        // Pressed beats selected; disabled beats everything.
        selectable.Apply(sprite, isHovered: true, isPressed: true, isDisabled: false, isSelected: false);
        Assert.Equal(UISelectableVisualState.Pressed, selectable.CurrentVisualState);
        Assert.Equal(50f, sprite.Colour.X, 3f);

        selectable.Apply(sprite, isHovered: true, isPressed: true, isDisabled: true, isSelected: true);
        Assert.Equal(UISelectableVisualState.Disabled, selectable.CurrentVisualState);
        Assert.Equal(20f, sprite.Colour.X, 3f);

        // Unselected + unhovered returns to the adopted base tint.
        selectable.IsSelected = false;
        selectable.Apply(sprite, isHovered: false, isPressed: false, isDisabled: false, isSelected: false);
        Assert.Equal(UISelectableVisualState.Base, selectable.CurrentVisualState);
        Assert.Equal(200f, sprite.Colour.X, 3f);

        // Hover applies its multiplier while idle.
        selectable.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false);
        Assert.Equal(UISelectableVisualState.Hovered, selectable.CurrentVisualState);
        Assert.Equal(100f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void SelectableDisabledTintMultiplierAppliesWhenNoDisabledColor()
    {
        var selectable = new UISelectableComponent { DisabledTintMultiplier = 0.4f };
        var sprite = new SpriteComponent { Colour = new Vector3(200f, 200f, 200f) };

        selectable.Apply(sprite, false, false, isDisabled: true, false);
        Assert.Equal(UISelectableVisualState.Disabled, selectable.CurrentVisualState);
        Assert.Equal(80f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void SelectableSmoothTransitionLerpsTintOverDeltaTime()
    {
        var selectable = new UISelectableComponent
        {
            HoverColor = new Vector3(0.5f),
            TransitionMode = UISelectableTransitionMode.Smooth,
            TransitionDuration = 0.1f,
        };
        var sprite = new SpriteComponent { Colour = new Vector3(200f, 200f, 200f) };

        selectable.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false, deltaTime: 0f);
        Assert.Equal(100f, sprite.Colour.X, 3f); // delta 0 snaps

        // Reset base and step halfway through the transition.
        sprite.Colour = new Vector3(200f, 200f, 200f);
        var fresh = new UISelectableComponent
        {
            HoverColor = new Vector3(0.5f),
            TransitionMode = UISelectableTransitionMode.Smooth,
            TransitionDuration = 0.1f,
        };
        fresh.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false, deltaTime: 0.05f);
        Assert.Equal(150f, sprite.Colour.X, 3f);

        // Continuing converges to the target.
        fresh.Apply(sprite, isHovered: true, isPressed: false, isDisabled: false, isSelected: false, deltaTime: 0.5f);
        Assert.Equal(100f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void SelectableComponentSerializesRoundTrip()
    {
        var source = new UISelectableComponent
        {
            HoverSprite = "ui/hover",
            PressedSprite = "ui/pressed",
            DisabledSprite = "ui/disabled",
            SelectedSprite = "ui/selected",
            HoverColor = new Vector3(0.5f, 0.6f, 0.7f),
            PressedColor = new Vector3(0.1f, 0.2f, 0.3f),
            DisabledColor = new Vector3(0.4f, 0.5f, 0.6f),
            SelectedColor = new Vector3(0.7f, 0.8f, 0.9f),
            DisabledTintMultiplier = 0.35f,
            IsSelected = true,
            TransitionMode = UISelectableTransitionMode.Smooth,
            TransitionDuration = 0.2f,
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new UISelectableComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal("ui/hover", restored.HoverSprite);
        Assert.Equal("ui/pressed", restored.PressedSprite);
        Assert.Equal("ui/disabled", restored.DisabledSprite);
        Assert.Equal("ui/selected", restored.SelectedSprite);
        Assert.Equal(source.HoverColor, restored.HoverColor);
        Assert.Equal(source.PressedColor, restored.PressedColor);
        Assert.Equal(source.DisabledColor, restored.DisabledColor);
        Assert.Equal(source.SelectedColor, restored.SelectedColor);
        Assert.Equal(0.35f, restored.DisabledTintMultiplier);
        Assert.True(restored.IsSelected);
        Assert.Equal(UISelectableTransitionMode.Smooth, restored.TransitionMode);
        Assert.Equal(0.2f, restored.TransitionDuration);
    }

    // --- widget integration --------------------------------------------------

    [Fact]
    public void ButtonUsesAttachedSelectableForHoverPressedAndDisabled()
    {
        var (scene, source, session, canvas) = CreateScene();
        var go = scene.Spawn("Button", 100f, 100f);
        go.SetParent(canvas.gameObject);
        var sprite = go.AddComponent<SpriteComponent>();
        var button = go.AddComponent<ButtonComponent>();
        var selectable = go.AddComponent<UISelectableComponent>();
        selectable.HoverColor = new Vector3(0.5f);
        selectable.PressedColor = new Vector3(0.25f);
        selectable.DisabledColor = new Vector3(0.1f);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        sprite.Colour = new Vector3(200f, 200f, 200f);
        button.UpdateVisualState();
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(UISelectableVisualState.Hovered, selectable.CurrentVisualState);
        Assert.Equal(100f, sprite.Colour.X, 3f);

        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(UISelectableVisualState.Pressed, selectable.CurrentVisualState);
        Assert.Equal(50f, sprite.Colour.X, 3f);

        Tick(scene, source, session, new Vector2(120f, 120f), false);
        button.isEnabled = false;
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(UISelectableVisualState.Disabled, selectable.CurrentVisualState);
        Assert.Equal(20f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ButtonLegacyStateBehaviorIsUnchangedWithoutSelectableComponent()
    {
        var (scene, _, _, canvas) = CreateScene();
        var go = scene.Spawn("Button", 100f, 100f);
        go.SetParent(canvas.gameObject);
        var sprite = go.AddComponent<SpriteComponent>();
        var button = go.AddComponent<ButtonComponent>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        sprite.Colour = new Vector3(200f, 200f, 200f);
        button.HoverColor = new Vector3(0.5f);

        button.isHovered = true;
        button.UpdateVisualState();
        Assert.Null(button.Selectable);
        Assert.Equal(ButtonVisualState.Hovered, button.CurrentVisualState);
        Assert.Equal(100f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ToggleCheckedMapsToSharedSelectedVisual()
    {
        var (scene, source, session, canvas) = CreateScene();
        var go = scene.Spawn("Toggle", 100f, 100f);
        go.SetParent(canvas.gameObject);
        var sprite = go.AddComponent<SpriteComponent>();
        var toggle = go.AddComponent<UIToggleComponent>();
        var selectable = go.AddComponent<UISelectableComponent>();
        selectable.SelectedColor = new Vector3(0.75f);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        sprite.Colour = new Vector3(200f, 200f, 200f);
        canvas.ReloadChildren();

        // Clicking checks the toggle; even while hovered, selected stays visible.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.True(toggle.Checked);
        Assert.True(selectable.IsSelected);
        Assert.Equal(UISelectableVisualState.Selected, selectable.CurrentVisualState);
        Assert.Equal(150f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void SliderAndDropdownUseSharedSelectableVisuals()
    {
        var (scene, source, session, canvas) = CreateScene();

        var sliderGo = scene.Spawn("Slider", 100f, 100f);
        sliderGo.SetParent(canvas.gameObject);
        var sliderSprite = sliderGo.AddComponent<SpriteComponent>();
        var slider = sliderGo.AddComponent<UISliderComponent>();
        var sliderSelectable = sliderGo.AddComponent<UISelectableComponent>();
        sliderSelectable.HoverColor = new Vector3(0.5f);
        var sliderTransform = sliderGo.GetComponent<TransformComponent>()!;
        sliderTransform.SizeX = 100f;
        sliderTransform.SizeY = 32f;
        sliderTransform.ScaleX = 1f;
        sliderTransform.ScaleY = 1f;
        sliderSprite.Colour = new Vector3(200f, 200f, 200f);

        var dropdownGo = scene.Spawn("Dropdown", 300f, 300f);
        dropdownGo.SetParent(canvas.gameObject);
        var dropdownSprite = dropdownGo.AddComponent<SpriteComponent>();
        var dropdown = dropdownGo.AddComponent<UIDropdownComponent>();
        var dropdownSelectable = dropdownGo.AddComponent<UISelectableComponent>();
        dropdownSelectable.SelectedColor = new Vector3(0.75f);
        var dropdownTransform = dropdownGo.GetComponent<TransformComponent>()!;
        dropdownTransform.SizeX = 120f;
        dropdownTransform.SizeY = 32f;
        dropdownTransform.ScaleX = 1f;
        dropdownTransform.ScaleY = 1f;
        dropdownSprite.Colour = new Vector3(200f, 200f, 200f);
        dropdown.Options = new System.Collections.Generic.List<string> { "A", "B" };

        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(150f, 115f), false);
        Assert.Equal(UISelectableVisualState.Hovered, sliderSelectable.CurrentVisualState);
        Assert.Equal(100f, sliderSprite.Colour.X, 3f);

        dropdown.Open();
        Assert.Equal(UISelectableVisualState.Selected, dropdownSelectable.CurrentVisualState);
        Assert.Equal(150f, dropdownSprite.Colour.X, 3f);
    }

    // --- list box selection --------------------------------------------------

    [Fact]
    public void ListBoxPointerClickSelectsItemAndAppliesSharedHighlight()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, listBox) = SpawnWidget<ListBoxComponent>(scene, canvas.gameObject, "List", 100f, 100f, 120f, 64f);
        listBox.ItemsPanel = null; // OnEnabled installed the vertical stack layout
        var first = listBox.AddItem("First");
        var second = listBox.AddItem("Second");

        foreach(var item in new[] { first, second })
        {
            var transform = item.gameObject!.GetComponent<TransformComponent>()!;
            transform.SizeX = 120f;
            transform.SizeY = 32f;
            transform.ScaleX = 1f;
            transform.ScaleY = 1f;
        }
        canvas.ReloadChildren();

        // Let the stack layout place the items, then click row 2.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(120f, 150f), true);

        Assert.Equal(1, listBox.SelectedIndex);
        Assert.True(second.IsSelected);
        Assert.False(first.IsSelected);
        Assert.Equal(new Vector3(51f, 102f, 204f), second.Sprite!.Colour);
        Assert.Equal(new Vector3(255f, 255f, 255f), first.Sprite!.Colour);

        // Click row 1: selection moves and the previous row returns to base.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(120f, 115f), true);
        Assert.Equal(0, listBox.SelectedIndex);
        Assert.True(first.IsSelected);
        Assert.False(second.IsSelected);
        Assert.Equal(new Vector3(255f, 255f, 255f), second.Sprite!.Colour);
        Assert.Equal(new Vector3(51f, 102f, 204f), first.Sprite!.Colour);
    }

    [Fact]
    public void ListBoxFocusSubmitSelectsFocusedItem()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, listBox) = SpawnWidget<ListBoxComponent>(scene, canvas.gameObject, "List", 100f, 100f, 120f, 64f);
        var first = listBox.AddItem("First");
        var second = listBox.AddItem("Second");

        foreach(var item in new[] { first, second })
        {
            var transform = item.gameObject!.GetComponent<TransformComponent>()!;
            transform.SizeX = 120f;
            transform.SizeY = 32f;
            transform.ScaleX = 1f;
            transform.ScaleY = 1f;
        }
        canvas.ReloadChildren();

        // Tab focuses the first list item; Down moves focus to the second; Enter selects it.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(first, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(second, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.Equal(1, listBox.SelectedIndex);
        Assert.True(second.IsSelected);
    }

    [Fact]
    public void ListBoxItemAttachedSelectableDrivesHoverAndSelection()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, listBox) = SpawnWidget<ListBoxComponent>(scene, canvas.gameObject, "List", 100f, 100f, 120f, 32f);
        var item = listBox.AddItem("Only");
        var selectable = item.gameObject!.AddComponent<UISelectableComponent>();
        selectable.HoverColor = new Vector3(0.5f);
        selectable.SelectedColor = new Vector3(0.75f);
        var transform = item.gameObject.GetComponent<TransformComponent>()!;
        transform.SizeX = 120f;
        transform.SizeY = 32f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        item.Sprite!.Colour = new Vector3(200f, 200f, 200f);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(120f, 115f), false);
        Assert.Equal(UISelectableVisualState.Hovered, selectable.CurrentVisualState);
        Assert.Equal(100f, item.Sprite.Colour.X, 3f);

        Tick(scene, source, session, new Vector2(120f, 115f), true);
        Assert.Equal(0, listBox.SelectedIndex);
        Assert.True(item.IsSelected);
        Assert.Equal(UISelectableVisualState.Selected, selectable.CurrentVisualState);
        Assert.Equal(150f, item.Sprite.Colour.X, 3f);
    }
}
