using System.Text.Json;
using Engine.Core.Utilities;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Editor clipboard backend: the composited WebView viewport forwards copy
/// requests to the React shell (which writes via <c>navigator.clipboard.writeText</c>
/// with an <c>execCommand('copy')</c> fallback), while the native SDL clipboard
/// remains the synchronous read path/fallback in the same process. Paste text
/// from the browser arrives separately through the viewport input forwarder.
/// </summary>
public sealed class EditorClipboardBackend : IClipboardBackend
{
    private readonly Func<bool> _isComposited;
    private readonly Func<string, bool> _sendToShell;
    private readonly IClipboardBackend _native;

    public EditorClipboardBackend(
        Func<bool> isComposited,
        Func<string, bool> sendToShell,
        IClipboardBackend? native = null)
    {
        _isComposited = isComposited ?? throw new ArgumentNullException(nameof(isComposited));
        _sendToShell = sendToShell ?? throw new ArgumentNullException(nameof(sendToShell));
        _native = native ?? new SdlClipboardBackend();
    }

    public bool TryGetText(out string text)
    {
        // The browser paste path does not depend on this; this keeps Ctrl+V
        // working when the React shell cannot read the browser clipboard.
        return _native.TryGetText(out text);
    }

    public bool TrySetText(string text)
    {
        if(text == null)
            return false;

        // Native SDL and the WebView share the OS clipboard on desktop; write
        // natively first so the synchronous result is accurate even if the
        // browser rejects the async clipboard hook (permission/gesture).
        bool nativeOk = false;
        try
        {
            nativeOk = _native.TrySetText(text);
        }
        catch(Exception)
        {
            nativeOk = false;
        }

        if(!_isComposited())
            return nativeOk;

        bool sent = false;
        try
        {
            string message = JsonSerializer.Serialize(new
            {
                type = "viewport-clipboard-set",
                text,
            });
            sent = _sendToShell(message);
        }
        catch(Exception)
        {
            sent = false;
        }

        return nativeOk || sent;
    }
}
