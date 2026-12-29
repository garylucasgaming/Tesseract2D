using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Tests;

public sealed class UITextFieldTests
{
    private sealed class TestSink : global::Engine.Core.ECS.GameComponent
    {
        public int ChangedCalls;
        public int SubmittedCalls;
        public int FieldCancelCalls;
        public int CanvasCancelCalls;
        public int ValidationFailedCalls;

        public void OnChanged() => ChangedCalls++;
        public void OnSubmitted() => SubmittedCalls++;
        public void OnFieldCancel() => FieldCancelCalls++;
        public void OnCanvasCancel() => CanvasCancelCalls++;
        public void OnValidationFailed() => ValidationFailedCalls++;
    }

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
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static (GameObject Go, UITextFieldComponent Field) SpawnField(GameScene scene, GameObject canvasGo)
    {
        var go = scene.Spawn("Field", 100f, 100f);
        go.SetParent(canvasGo);
        var field = go.AddComponent<UITextFieldComponent>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 200f;
        transform.SizeY = 40f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, field);
    }

    private static (GameObject Go, ButtonComponent Button) SpawnButton(GameScene scene, GameObject canvasGo, float x)
    {
        var go = scene.Spawn("Button", x, 100f);
        go.SetParent(canvasGo);
        var button = go.AddComponent<ButtonComponent>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, button);
    }

    // --- Component model -----------------------------------------------------

    [Fact]
    public void TypingRespectsMaxLengthAndReadOnly()
    {
        var field = new UITextFieldComponent();
        field.MaxLength = 5;

        field.InsertText("abc");
        field.InsertText("defg");
        Assert.Equal("abcde", field.Value);
        Assert.Equal("abcde", field.Text);
        Assert.Equal(5, field.CaretIndex);

        field.ReadOnly = true;
        field.InsertText("z");
        field.Backspace();
        field.DeleteForward();
        Assert.Equal("abcde", field.Value);

        // Read-only still permits caret movement/selection.
        field.MoveCaretToStart();
        Assert.Equal(0, field.CaretIndex);
    }

    [Fact]
    public void CaretMovementAndSelectionEditingWork()
    {
        var field = new UITextFieldComponent { Value = "hello world" };
        Assert.Equal(11, field.CaretIndex);

        field.MoveCaretLeft(byWord: true);
        Assert.Equal(6, field.CaretIndex);

        field.SelectRange(0, 5);
        Assert.True(field.HasSelection);
        Assert.Equal("hello", field.SelectedText);

        field.InsertText("hi");
        Assert.Equal("hi world", field.Value);
        Assert.Equal(2, field.CaretIndex);
        Assert.False(field.HasSelection);

        // Shift+arrow extension via the pure movement API.
        field.ClearSelection();
        field.MoveCaretToStart();
        field.MoveCaretRight(extendSelection: true);
        field.MoveCaretRight(extendSelection: true);
        Assert.Equal("hi", field.SelectedText);

        field.DeleteForward();
        Assert.Equal(" world", field.Value);
        Assert.Equal(0, field.CaretIndex);
    }

    [Fact]
    public void PasswordMaskingAndPlaceholderUseLabelDisplayText()
    {
        var field = new UITextFieldComponent
        {
            Placeholder = "Enter name",
            IsPassword = true,
            Value = "secret",
        };

        Assert.Equal("secret", field.Value);
        Assert.Equal("******", field.Text);

        field.PasswordMaskCharacter = '#';
        Assert.Equal("######", field.Text);

        field.Clear();
        Assert.Equal("", field.Value);
        Assert.Equal("Enter name", field.Text);

        // Plain display follows the value once a placeholder is no longer shown.
        field.IsPassword = false;
        field.Value = "visible";
        Assert.Equal("visible", field.Text);
    }

    [Fact]
    public void PlaceholderShowsOnlyWhenEmptyAndUnfocused()
    {
        var field = new UITextFieldComponent { Placeholder = "Enter name" };
        Assert.Equal("Enter name", field.Text);
        Assert.False(field.IsFocused);

        field.SyncFocusState(true);
        Assert.True(field.IsFocused);
        Assert.Equal("", field.Text);

        field.Value = "x";
        Assert.Equal("x", field.Text);
        field.Clear();
        Assert.Equal("", field.Text);

        field.SyncFocusState(false);
        Assert.False(field.IsFocused);
        Assert.Equal("Enter name", field.Text);

        field.Value = "x";
        Assert.Equal("x", field.Text);
    }

    // --- Focused input routing ----------------------------------------------

    [Fact]
    public void FocusedFieldReceivesTypedTextAndBackspaceDelete()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, field) = SpawnField(scene, canvas.gameObject);
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        field.ValueChanged = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnChanged",
        };

        // Hover the field to give it focus.
        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Assert.Same(field, canvas.FocusedElement);

        // Type 'a' then 'B' (shift held) across press edges.
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.A });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.LeftShift, Keys.B });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("aB", field.Value);
        Assert.Equal("aB", field.Text);
        Assert.Equal(2, field.CaretIndex);
        Assert.Equal(2, sink.ChangedCalls);

        // Backspace removes the last character; Delete at start no-ops.
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Back });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("a", field.Value);

        field.MoveCaretToStart();
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Delete });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("", field.Value);
    }

    [Fact]
    public void QueuedOsTextAndSpaceInsertWithoutTriggeringSubmit()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, field) = SpawnField(scene, canvas.gameObject);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Assert.Same(field, canvas.FocusedElement);

        // OS text path (e.g. Window.TextInput).
        session.InputManager.QueueTextInput("Hi");
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("Hi", field.Value);

        // Space is typed text, not the Submit fallback.
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Space });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("Hi ", field.Value);
    }

    [Fact]
    public void FocusedFieldConsumesArrowsEnterEscapeBeforeFocusNavigation()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, field) = SpawnField(scene, canvas.gameObject);
        var (_, button) = SpawnButton(scene, canvas.gameObject, 500f);
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        field.Submitted = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnSubmitted",
        };
        field.EditingCancelled = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnFieldCancel",
        };
        canvas.Cancelled = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnCanvasCancel",
        };

        field.Value = "ab";
        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Assert.Same(field, canvas.FocusedElement);

        // Left moves the caret inside the field instead of navigating to the button.
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Left });
        Assert.Equal(1, field.CaretIndex);
        Assert.Same(field, canvas.FocusedElement);
        Assert.NotSame(button, canvas.FocusedElement);

        // Right moves the caret back; focus stays on the field.
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Right });
        Assert.Equal(2, field.CaretIndex);
        Assert.Same(field, canvas.FocusedElement);

        // Enter raises Submitted and does not fall through to general Submit.
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Enter });
        Assert.Equal(1, sink.SubmittedCalls);
        Assert.Same(field, canvas.FocusedElement);

        // Escape raises EditingCancelled and suppresses the canvas Cancel event.
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Escape });
        Assert.Equal(1, sink.FieldCancelCalls);
        Assert.Equal(0, sink.CanvasCancelCalls);

        // Tab still cycles focus away from the field.
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.Tab });
        Assert.Same(button, canvas.FocusedElement);
    }

    [Fact]
    public void ContentKindFiltersTypedAndPastedText()
    {
        var field = new UITextFieldComponent { ContentKind = ContentKind.Integer };
        field.InsertText("12a-3");
        Assert.Equal("123", field.Value);

        field.Clear();
        field.InsertText("-42x");
        Assert.Equal("-42", field.Value);
        field.InsertText("-");
        Assert.Equal("-42", field.Value);

        field.ContentKind = ContentKind.Decimal;
        field.Clear();
        field.InsertText("1a2.3.4");
        Assert.Equal("12.34", field.Value);

        field.ContentKind = ContentKind.Alphanumeric;
        field.Value = "ab 12!";
        Assert.Equal("ab12", field.Value);

        field.ContentKind = ContentKind.Name;
        field.Value = "O'Brien-Smith 2!";
        Assert.Equal("O'Brien-Smith ", field.Value);

        field.ContentKind = ContentKind.Email;
        field.Value = "a@b.com@@!";
        Assert.Equal("a@b.com", field.Value);

        field.ContentKind = ContentKind.Pin;
        field.Value = "12ab34";
        Assert.Equal("1234", field.Value);

        var password = new UITextFieldComponent { ContentKind = ContentKind.Password };
        password.Value = "s3cret!";
        Assert.Equal("s3cret!", password.Value);
        Assert.Equal("*******", password.Text);
    }

    [Fact]
    public void StandardKindRetainsLegacyCharacterBehavior()
    {
        var field = new UITextFieldComponent();
        Assert.Equal(ContentKind.Standard, field.ContentKind);
        field.InsertText("Hello, World! 123");
        Assert.Equal("Hello, World! 123", field.Value);
    }

    [Fact]
    public void ValidationFailedFiresOnRejectedInputAndKindChange()
    {
        var field = new UITextFieldComponent { ContentKind = ContentKind.Pin };
        field.Value = "12ab";
        Assert.Equal("12", field.Value);

        // Changing the kind re-validates existing content.
        field.ContentKind = ContentKind.Standard;
        field.Value = "ab";
        field.ContentKind = ContentKind.Pin;
        Assert.Equal("", field.Value);

        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, routedField) = SpawnField(scene, canvas.gameObject);
        canvas.ReloadChildren();
        routedField.ContentKind = ContentKind.Pin;

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        routedField.ValidationFailed = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnValidationFailed",
        };

        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.A });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("", routedField.Value);
        Assert.Equal(1, sink.ValidationFailedCalls);

        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.D5 });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("5", routedField.Value);
        Assert.Equal(1, sink.ValidationFailedCalls);
    }

    [Fact]
    public void ShiftArrowSelectsAndTypingReplacesSelection()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, field) = SpawnField(scene, canvas.gameObject);
        canvas.ReloadChildren();

        field.Value = "abcd";
        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Assert.Same(field, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.LeftShift, Keys.Left });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("d", field.SelectedText);
        Assert.Equal(3, field.CaretIndex);

        Tick(scene, source, session, new Vector2(900f, 700f), false, new[] { Keys.X });
        Tick(scene, source, session, new Vector2(900f, 700f), false);
        Assert.Equal("abcx", field.Value);
        Assert.Equal(4, field.CaretIndex);
    }
}
