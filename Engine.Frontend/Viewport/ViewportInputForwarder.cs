using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Thread-safe bridge for pointer/keyboard events forwarded from the WebView
/// when the viewport is rendered into the DOM compositor. The viewport thread
/// snapshots this state through <see cref="EditorInputSource"/>.
/// </summary>
public sealed class ViewportInputForwarder
{
    private readonly object _gate = new();
    private readonly HashSet<Keys> _keys = new();
    // Sticky press edges: bridge events land asynchronously relative to the
    // game thread's once-per-frame Capture, so a press+release completed
    // between captures would otherwise never appear as "down" at any capture
    // (short taps and clicks drop silently). Pending edges keep every press
    // observable for at least one capture.
    private readonly HashSet<Keys> _pendingKeyEdges = new();
    private bool _pendingLeft;
    private bool _pendingRight;
    private bool _pendingMiddle;
    private bool _active;
    // Real OS/WebView window focus, forwarded from the shell's window
    // focus/blur events. Distinct from _active (composited mode): the editor
    // session must report an unfocused window to InputManager so its focus-loss
    // guard arms and clears held actions, exactly like the native hosts.
    private bool _windowFocused = true;
    private float _mouseX;
    private float _mouseY;
    private bool _left;
    private bool _right;
    private bool _middle;
    private int _scroll;
    // Browser paste events forwarded from the shell as text-insert payloads.
    // Accumulated between captures and delivered once through InputSnapshot.TextInput.
    private readonly System.Text.StringBuilder _pendingText = new();

    public bool IsActive
    {
        get
        {
            lock (_gate)
                return _active;
        }
    }

    public void SetActive(bool active)
    {
        lock (_gate)
        {
            _active = active;
            if (!active)
            {
                ClearLocked();
            }
            else
            {
                // Re-entering composited mode is a user interaction with the
                // focused editor; drop any stale blur flag from native view.
                _windowFocused = true;
            }
        }
    }

    /// <summary>
    /// Updates whether the editor shell window has OS input focus. Losing focus
    /// clears every held key/button/pending edge (a keyup that lands in another
    /// window will never reach the WebView section) and makes snapshots report
    /// <see cref="InputSnapshot.HasFocus"/> false until focus returns.
    /// </summary>
    public void SetWindowFocused(bool focused)
    {
        lock (_gate)
        {
            _windowFocused = focused;
            if (!focused)
                ClearLocked();
        }
    }

    public void SetMouse(float x, float y, bool left, bool right, bool middle)
    {
        lock (_gate)
        {
            _mouseX = x;
            _mouseY = y;
            // Arm only on the up→down transition: re-arming while held would
            // leave a stale pending flag after the release (phantom re-press).
            if (left && !_left) _pendingLeft = true;
            if (right && !_right) _pendingRight = true;
            if (middle && !_middle) _pendingMiddle = true;
            _left = left;
            _right = right;
            _middle = middle;
        }
    }

    /// <summary>
    /// Pointer-lock movement: WebView2 delivers relative deltas while the cursor
    /// is locked, so they accumulate into the virtual absolute position the
    /// snapshot exposes (keeps InputSnapshot and engine input code unchanged).
    /// </summary>
    public void AddMouseDelta(float dx, float dy, bool left, bool right, bool middle)
    {
        lock (_gate)
        {
            _mouseX += dx;
            _mouseY += dy;
            if (left && !_left) _pendingLeft = true;
            if (right && !_right) _pendingRight = true;
            if (middle && !_middle) _pendingMiddle = true;
            _left = left;
            _right = right;
            _middle = middle;
        }
    }

    public void AddWheel(int delta)
    {
        lock (_gate)
            _scroll += delta;
    }

    /// <summary>
    /// Queues text from a browser paste event for the next capture. The
    /// focused text field consumes it through <see cref="InputManager.TypedText"/>
    /// exactly like typed OS text (ContentKind/MaxLength rules apply).
    /// </summary>
    public void QueueTextInput(string? text)
    {
        if(string.IsNullOrEmpty(text))
            return;

        lock (_gate)
            _pendingText.Append(text);
    }

    public void SetKey(string? name, bool down)
    {
        // Space arrives as " " (a single space character): IsNullOrWhiteSpace
        // would swallow every space press, so only guard null/empty here.
        if (string.IsNullOrEmpty(name))
            return;

        if (!TryParseKey(name, out var key))
            return;

        lock (_gate)
        {
            if (down)
            {
                // Arm only when the key was newly added: OS key-repeat
                // keydowns must not re-arm the pending edge, or a stale
                // pending flag smears one extra "down" frame past keyup.
                if (_keys.Add(key))
                    _pendingKeyEdges.Add(key);
            }
            else
            {
                _keys.Remove(key);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            ClearLocked();
            _scroll = 0;
        }
    }

    public InputSnapshot Capture()
    {
        lock (_gate)
        {
            // Report presses observed since the last capture (even ones already
            // released) so the engine's frame-pair edge detection sees every
            // press, then arm the edge sets for the next capture window.
            var keyCount = _keys.Count + _pendingKeyEdges.Count;
            var keyList = new List<Keys>(keyCount);
            keyList.AddRange(_keys);
            foreach (var key in _pendingKeyEdges)
            {
                if (!keyList.Contains(key))
                    keyList.Add(key);
            }

            var left = _left || _pendingLeft;
            var right = _right || _pendingRight;
            var middle = _middle || _pendingMiddle;
            var text = _pendingText.ToString();

            _pendingKeyEdges.Clear();
            _pendingLeft = false;
            _pendingRight = false;
            _pendingMiddle = false;
            _pendingText.Clear();

            return new InputSnapshot(
                new Vector2(_mouseX, _mouseY),
                left,
                new KeyboardState(keyList.ToArray()),
                right,
                middle,
                _scroll,
                default,
                _active && _windowFocused,
                text);
        }
    }

    private void ClearLocked()
    {
        _left = false;
        _right = false;
        _middle = false;
        _keys.Clear();
        _pendingKeyEdges.Clear();
        _pendingLeft = false;
        _pendingRight = false;
        _pendingMiddle = false;
        _pendingText.Clear();
    }

    private static bool TryParseKey(string name, out Keys key)
    {
        switch (name)
        {
            case " ":
            case "Spacebar":
            case "Space":
                key = Keys.Space;
                return true;
            case "ArrowLeft":
                key = Keys.Left;
                return true;
            case "ArrowRight":
                key = Keys.Right;
                return true;
            case "ArrowUp":
                key = Keys.Up;
                return true;
            case "ArrowDown":
                key = Keys.Down;
                return true;
            case "Control":
                key = Keys.LeftControl;
                return true;
            case "Shift":
                key = Keys.LeftShift;
                return true;
            case "Alt":
                key = Keys.LeftAlt;
                return true;
            case "Escape":
                key = Keys.Escape;
                return true;
            case "Enter":
                key = Keys.Enter;
                return true;
            case "Backspace":
                key = Keys.Back;
                return true;
            case "Tab":
                key = Keys.Tab;
                return true;
            case "Delete":
                key = Keys.Delete;
                return true;
            // Punctuation arrives as the raw `event.key` character, which
            // Enum.TryParse cannot resolve to the Oem* member names.
            case ",":
                key = Keys.OemComma;
                return true;
            case ".":
                key = Keys.OemPeriod;
                return true;
            case "-":
                key = Keys.OemMinus;
                return true;
            case "=":
                key = Keys.OemPlus;
                return true;
            case "[":
                key = Keys.OemOpenBrackets;
                return true;
            case "]":
                key = Keys.OemCloseBrackets;
                return true;
            case "/":
                key = Keys.OemQuestion;
                return true;
            case ";":
                key = Keys.OemSemicolon;
                return true;
            case "'":
                key = Keys.OemQuotes;
                return true;
            case "\\":
                key = Keys.OemBackslash;
                return true;
            case "`":
                key = Keys.OemTilde;
                return true;
            // Digits arrive as raw characters too; Enum.TryParse would numeric-
            // parse them into undefined enum values instead of Keys.D0-Keys.D9.
            case "0":
                key = Keys.D0;
                return true;
            case "1":
                key = Keys.D1;
                return true;
            case "2":
                key = Keys.D2;
                return true;
            case "3":
                key = Keys.D3;
                return true;
            case "4":
                key = Keys.D4;
                return true;
            case "5":
                key = Keys.D5;
                return true;
            case "6":
                key = Keys.D6;
                return true;
            case "7":
                key = Keys.D7;
                return true;
            case "8":
                key = Keys.D8;
                return true;
            case "9":
                key = Keys.D9;
                return true;
            default:
                return Enum.TryParse(name, ignoreCase: true, out key);
        }
    }
}

/// <summary>
/// Session input source: reads forwarded WebView events while the composited
/// viewport is active and falls back to MonoGame's native input source otherwise.
/// </summary>
public sealed class EditorInputSource : IInputSource
{
    private readonly ViewportInputForwarder _forwarded;
    private readonly MonoGameInputSource _native = new();

    public EditorInputSource(ViewportInputForwarder forwarded)
    {
        _forwarded = forwarded ?? throw new ArgumentNullException(nameof(forwarded));
    }

    public InputSnapshot Capture()
        => _forwarded.IsActive ? _forwarded.Capture() : _native.Capture();
}
