using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Focused text-field clipboard shortcuts (Ctrl+C/X/V) through the real
/// UIInputSystem path, plus the platform-neutral Clipboard service's
/// false-on-failure contract. All tests stub Clipboard.Backend so they never
/// touch the host OS clipboard.
/// </summary>
public sealed class UIClipboardInputTests
{
    private sealed class TestSink : Engine.Core.ECS.GameComponent
    {
        public int ValidationFailedCalls;
        public void OnValidationFailed() => ValidationFailedCalls++;
    }

    private sealed class StubClipboard : IClipboardBackend
    {
        public string Text = "";
        public bool ReadResult = true;
        public bool WriteResult = true;
        public bool Throw;
        public int ReadCalls;
        public int WriteCalls;

        public bool TryGetText(out string text)
        {
            ReadCalls++;
            if(Throw)
                throw new InvalidOperationException("stub clipboard failure");
            text = Text;
            return ReadResult && !string.IsNullOrEmpty(Text);
        }

        public bool TrySetText(string text)
        {
            WriteCalls++;
            if(Throw)
                throw new InvalidOperationException("stub clipboard failure");
            if(!WriteResult)
                return false;
            Text = text;
            return true;
        }
    }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, UICanvasComponent Canvas, UITextFieldComponent Field) CreateFocusedFieldScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        canvas.FocusNavigationEnabled = true;

        var fieldGo = scene.Spawn("Field", 100f, 100f);
        fieldGo.SetParent(canvasGo);
        var field = fieldGo.AddComponent<UITextFieldComponent>();
        var transform = fieldGo.GetComponent<TransformComponent>()!;
        transform.SizeX = 200f;
        transform.SizeY = 40f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        canvas.ReloadChildren();

        // Hover the field to focus it.
        Tick(scene, source, session, new Vector2(150f, 120f), false);
        Assert.Same(field, canvas.FocusedElement);
        return (scene, source, session, canvas, field);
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

    private static void PressChord(GameScene scene, NullInputSource source, SessionGlobals session, params Keys[] keys)
    {
        Tick(scene, source, session, new Vector2(900f, 700f), false, keys);
        Tick(scene, source, session, new Vector2(900f, 700f), false);
    }

    private static void WithStub(StubClipboard stub, Action body)
    {
        var previous = Clipboard.Backend;
        Clipboard.Backend = stub;
        try
        {
            body();
        }
        finally
        {
            Clipboard.Backend = previous;
        }
    }

    [Fact]
    public void PasteInsertsAtCaretReplacesSelectionAndHonorsMaxLength()
    {
        var stub = new StubClipboard { Text = "XY" };
        WithStub(stub, () =>
        {
            var (scene, source, session, _, field) = CreateFocusedFieldScene();

            // Mid-text paste at the caret.
            field.Value = "abcd";
            field.CaretIndex = 2;
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("abXYcd", field.Value);
            Assert.Equal(4, field.CaretIndex);

            // Paste replaces the current selection.
            field.Value = "hello";
            field.SelectRange(1, 3); // "ell"
            stub.Text = "i";
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("hio", field.Value);
            Assert.False(field.HasSelection);

            // MaxLength truncates the pasted remainder.
            field.MaxLength = 5;
            field.Value = "abc";
            field.CaretIndex = 3;
            stub.Text = "defgh";
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("abcde", field.Value);
        });
    }

    [Fact]
    public void PasteRespectsContentKindFilterAndRaisesValidationFailed()
    {
        var stub = new StubClipboard { Text = "3a4" };
        WithStub(stub, () =>
        {
            var (scene, source, session, _, field) = CreateFocusedFieldScene();
            field.ContentKind = ContentKind.Pin;
            field.Value = "12";
            field.CaretIndex = 2;

            var sinkGo = scene.Spawn("Sink", 0f, 0f);
            var sink = sinkGo.AddComponent<TestSink>();
            field.ValidationFailed = new GameEvent
            {
                TargetGameObject = sinkGo,
                TargetComponentTypeName = nameof(TestSink),
                MethodName = nameof(TestSink.OnValidationFailed),
            };

            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("1234", field.Value);
            Assert.Equal(1, sink.ValidationFailedCalls);
        });
    }

    [Fact]
    public void CopyCutAndPasteRoundTripThroughClipboardService()
    {
        var stub = new StubClipboard();
        WithStub(stub, () =>
        {
            var (scene, source, session, _, field) = CreateFocusedFieldScene();
            field.Value = "hello world";

            // Ctrl+C with no selection is a no-op and does not touch the clipboard.
            PressChord(scene, source, session, Keys.LeftControl, Keys.C);
            Assert.Equal(0, stub.WriteCalls);
            Assert.Equal("hello world", field.Value);

            // Copy the selection.
            field.SelectRange(0, 5);
            PressChord(scene, source, session, Keys.LeftControl, Keys.C);
            Assert.Equal("hello", stub.Text);
            Assert.Equal("hello world", field.Value);
            Assert.True(field.HasSelection);

            // Cut copies and deletes the selection.
            field.SelectRange(6, 5);
            PressChord(scene, source, session, Keys.LeftControl, Keys.X);
            Assert.Equal("world", stub.Text);
            Assert.Equal("hello ", field.Value);

            // Paste the cut text back into an empty field.
            field.Clear();
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("world", field.Value);
        });
    }

    [Fact]
    public void ClipboardUnavailableIsSilentNoOpAndCutKeepsSelection()
    {
        var failingWrite = new StubClipboard { WriteResult = false };
        WithStub(failingWrite, () =>
        {
            var (scene, source, session, _, field) = CreateFocusedFieldScene();
            field.Value = "hello";
            field.SelectRange(0, 5);
            PressChord(scene, source, session, Keys.LeftControl, Keys.X);
            Assert.Equal("hello", field.Value);
            Assert.True(field.HasSelection);

            field.Clear();
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("", field.Value);
        });

        // Null backend: every service call and shortcut returns false/no-ops.
        var previous = Clipboard.Backend;
        Clipboard.Backend = null;
        try
        {
            Assert.False(Clipboard.TryGetText(out _));
            Assert.False(Clipboard.TrySetText("x"));
            var (scene, source, session, _, field) = CreateFocusedFieldScene();
            field.Value = "abc";
            PressChord(scene, source, session, Keys.LeftControl, Keys.V);
            Assert.Equal("abc", field.Value);
        }
        finally
        {
            Clipboard.Backend = previous;
        }
    }

    [Fact]
    public void ClipboardServiceReturnsFalseWhenBackendThrowsOrRejects()
    {
        var previous = Clipboard.Backend;
        try
        {
            var rejecting = new StubClipboard { ReadResult = false, WriteResult = false, Text = "ignored" };
            Clipboard.Backend = rejecting;
            Assert.False(Clipboard.TryGetText(out var read));
            Assert.Equal("", read);
            Assert.False(Clipboard.TrySetText("abc"));
            Assert.False(Clipboard.TrySetText(null));

            var throwing = new StubClipboard { Throw = true };
            Clipboard.Backend = throwing;
            Assert.False(Clipboard.TryGetText(out _));
            Assert.False(Clipboard.TrySetText("abc"));
        }
        finally
        {
            Clipboard.Backend = previous;
        }
    }
}
