using System.Text.Json;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// The composited DOM viewport forwards raw <c>event.key</c> names to the
/// engine. Punctuation and digits are not Keys enum names, so TryParseKey must
/// map them explicitly; a name that resolves to nothing must be ignored so the
/// forwarded stream cannot inject phantom keys. Exercised through the public
/// SetKey/Capture surface because TryParseKey is private.
/// </summary>
public sealed class ViewportInputForwarderTests
{
    [Theory]
    [InlineData(",", Keys.OemComma)]
    [InlineData(".", Keys.OemPeriod)]
    [InlineData("-", Keys.OemMinus)]
    [InlineData("=", Keys.OemPlus)]
    [InlineData("[", Keys.OemOpenBrackets)]
    [InlineData("]", Keys.OemCloseBrackets)]
    [InlineData("/", Keys.OemQuestion)]
    [InlineData(";", Keys.OemSemicolon)]
    [InlineData("'", Keys.OemQuotes)]
    [InlineData("\\", Keys.OemBackslash)]
    [InlineData("`", Keys.OemTilde)]
    public void ParsesDomPunctuationKeyNames(string name, Keys expected)
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(name, down: true);

        var key = Assert.Single(forwarder.Capture().KeyboardState.GetPressedKeys());

        Assert.Equal(expected, key);
    }

    [Fact]
    public void ReleasesPunctuationKeyOnKeyUp()
    {
        // Sticky press edges: a press is observable until one capture has seen
        // it, so this exercises keyup after the press was captured.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(",", down: true);
        forwarder.SetKey(".", down: true);
        forwarder.Capture();
        forwarder.SetKey(",", down: false);

        var key = Assert.Single(forwarder.Capture().KeyboardState.GetPressedKeys());

        Assert.Equal(Keys.OemPeriod, key);
    }

    [Theory]
    [InlineData("w", Keys.W)]
    [InlineData("5", Keys.D5)]
    [InlineData("ArrowLeft", Keys.Left)]
    [InlineData("Space", Keys.Space)]
    [InlineData("LeftControl", Keys.LeftControl)]
    public void ParsesExistingDomKeyNames(string name, Keys expected)
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(name, down: true);

        var key = Assert.Single(forwarder.Capture().KeyboardState.GetPressedKeys());

        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData("Fancy")]
    [InlineData("OemUnknown")]
    [InlineData("Dead")]
    public void IgnoresUnknownKeyNames(string name)
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(name, down: true);

        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void IgnoresNullAndEmptyNames()
    {
        // Note: " " (single space) is Space's DOM key name and must NOT be
        // ignored as whitespace; TryParseKey maps it to Keys.Space.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(null, down: true);
        forwarder.SetKey("", down: true);
        forwarder.SetKey("   ", down: true);

        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void ParsesSpaceCharacterKeyName()
    {
        // event.key is " " for the spacebar; it must survive the guard and
        // map to Keys.Space.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetKey(" ", down: true);

        Assert.Contains(Keys.Space, forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void PressAndReleaseBetweenCapturesStillReportsOneDownFrame()
    {
        // A tap shorter than one capture window must not vanish: the engine's
        // edge detection needs at least one capture showing the key down.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetKey(" ", down: true);
        forwarder.SetKey(" ", down: false);
        // No capture happened yet: both events completed before the next frame.

        Assert.Contains(Keys.Space, forwarder.Capture().KeyboardState.GetPressedKeys());
        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void PressAndReleaseBetweenCapturesStillReportsOneDownFrameForMouse()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetMouse(10, 10, left: true, right: false, middle: false);
        forwarder.SetMouse(10, 10, left: false, right: false, middle: false);
        // Click completed before the next capture.

        var pressed = forwarder.Capture();
        Assert.True(pressed.LeftButtonDown);
        Assert.False(pressed.RightButtonDown);

        var after = forwarder.Capture();
        Assert.False(after.LeftButtonDown);
    }

    [Fact]
    public void ReleaseAfterHeldMovesDoesNotLeavePhantomPress()
    {
        // Press captured, then move events while held, then release: stale
        // pending flags would smear one extra "down" capture past the release.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetMouse(10, 10, left: true, right: false, middle: false);
        Assert.True(forwarder.Capture().LeftButtonDown);

        // Moves while held must not re-arm the pending edge.
        forwarder.SetMouse(11, 11, left: true, right: false, middle: false);
        forwarder.SetMouse(12, 12, left: true, right: false, middle: false);
        forwarder.SetMouse(12, 12, left: false, right: false, middle: false);

        Assert.False(forwarder.Capture().LeftButtonDown);
    }

    [Fact]
    public void ReleaseAfterKeyRepeatDoesNotLeavePhantomPress()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetKey("f", down: true);
        Assert.Contains(Keys.F, forwarder.Capture().KeyboardState.GetPressedKeys());

        // OS key-repeat keydowns must not re-arm the pending edge.
        forwarder.SetKey("f", down: true);
        forwarder.SetKey("f", down: true);
        forwarder.SetKey("f", down: false);

        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void HeldKeysSurviveMultipleCapturesWithoutPendingEdges()
    {
        // A held key must not flip-flop: after the first capture consumes the
        // pending edge, the held state alone keeps reporting down.
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetKey("f", down: true);
        Assert.Contains(Keys.F, forwarder.Capture().KeyboardState.GetPressedKeys());
        Assert.Contains(Keys.F, forwarder.Capture().KeyboardState.GetPressedKeys());

        forwarder.SetKey("f", down: false);
        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
    }

    [Fact]
    public void ClearDropsPendingEdges()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);

        forwarder.SetKey(" ", down: true);
        forwarder.Clear();

        Assert.Empty(forwarder.Capture().KeyboardState.GetPressedKeys());
        Assert.False(forwarder.Capture().LeftButtonDown);
    }

    [Fact]
    public void WindowFocusLossClearsHeldInputAndReportsUnfocused()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);
        forwarder.SetKey("w", down: true);
        forwarder.SetMouse(10, 10, left: true, right: false, middle: false);

        var held = forwarder.Capture();
        Assert.True(held.HasFocus);
        Assert.Contains(Keys.W, held.KeyboardState.GetPressedKeys());
        Assert.True(held.LeftButtonDown);

        // The keyup for a held W lands in another window and never reaches the
        // WebView: focus loss itself must drop the latched key/button state.
        forwarder.SetWindowFocused(false);
        var unfocused = forwarder.Capture();
        Assert.False(unfocused.HasFocus);
        Assert.Empty(unfocused.KeyboardState.GetPressedKeys());
        Assert.False(unfocused.LeftButtonDown);

        forwarder.SetWindowFocused(true);
        var refocused = forwarder.Capture();
        Assert.True(refocused.HasFocus);
        Assert.Empty(refocused.KeyboardState.GetPressedKeys());
        Assert.False(refocused.LeftButtonDown);
    }

    [Fact]
    public void QueuedPasteTextIsDeliveredOnceThroughSnapshot()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);
        forwarder.QueueTextInput("Room code: ARENA-");
        forwarder.QueueTextInput("23456");

        var captured = forwarder.Capture();
        Assert.Equal("Room code: ARENA-23456", captured.TextInput);
        Assert.Equal("", forwarder.Capture().TextInput);
    }

    [Fact]
    public void ClearDropsPendingPasteText()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);
        forwarder.QueueTextInput("pasted");
        forwarder.Clear();

        Assert.Equal("", forwarder.Capture().TextInput);
    }

    [Fact]
    public void EditorInputSourceDeliversPasteTextThroughInputManager()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);
        var manager = new InputManager(new EditorInputSource(forwarder));

        forwarder.QueueTextInput("ARENA-23456-23456-2345");
        manager.Update();
        Assert.Equal("ARENA-23456-23456-2345", manager.TypedText);

        manager.Update();
        Assert.Equal("", manager.TypedText);
    }

    private sealed class StubClipboard : IClipboardBackend
    {
        public string Stored = "";
        public bool Result = true;

        public bool TryGetText(out string text)
        {
            text = Stored;
            return Result && !string.IsNullOrEmpty(Stored);
        }

        public bool TrySetText(string text)
        {
            if(!Result)
                return false;
            Stored = text;
            return true;
        }
    }

    [Fact]
    public void EditorClipboardBackendForwardsCompositedCopyToShellAndNative()
    {
        var native = new StubClipboard();
        var sent = new List<string>();
        var backend = new EditorClipboardBackend(
            () => true,
            message =>
            {
                sent.Add(message);
                return true;
            },
            native);

        Assert.True(backend.TrySetText("ARENA-23456-23456-2345"));
        Assert.Equal("ARENA-23456-23456-2345", native.Stored);
        var message = Assert.Single(sent);
        using var document = JsonDocument.Parse(message);
        Assert.Equal("viewport-clipboard-set", document.RootElement.GetProperty("type").GetString());
        Assert.Equal("ARENA-23456-23456-2345", document.RootElement.GetProperty("text").GetString());

        // Read path keeps using the synchronous native clipboard.
        Assert.True(backend.TryGetText(out var read));
        Assert.Equal("ARENA-23456-23456-2345", read);
    }

    [Fact]
    public void EditorClipboardBackendSkipsShellMessageWhenNotComposited()
    {
        var native = new StubClipboard();
        var sent = 0;
        var backend = new EditorClipboardBackend(
            () => false,
            _ =>
            {
                sent++;
                return true;
            },
            native);

        Assert.True(backend.TrySetText("hello"));
        Assert.Equal(0, sent);
        Assert.Equal("hello", native.Stored);
    }

    [Fact]
    public void EditorInputSourceDrivesEngineFocusGuardOnWindowBlur()
    {
        var forwarder = new ViewportInputForwarder();
        forwarder.SetActive(true);
        var source = new EditorInputSource(forwarder);
        var manager = new InputManager(source);
        manager.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Axis("MoveY", InputBinding.SignedKey(Keys.W, -1f)),
        }));

        forwarder.SetKey("w", down: true);
        manager.Update();
        Assert.Equal(-1f, manager.GetActionAxis("MoveY"));

        // Window unfocused: snapshot reports HasFocus=false, engine axis drops to
        // zero and held keys are gone even though no keyup event ever arrived.
        forwarder.SetWindowFocused(false);
        manager.Update();
        Assert.False(manager.HasFocus);
        Assert.Equal(0f, manager.GetActionAxis("MoveY"));

        forwarder.SetWindowFocused(true);
        manager.Update();
        Assert.Equal(0f, manager.GetActionAxis("MoveY"));
        Assert.False(manager.WasActionPressed("MoveY"));
    }
}
