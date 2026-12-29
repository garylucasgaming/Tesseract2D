namespace Engine.Core.Utilities
{
    /// <summary>
    /// Platform clipboard implementation plugged into <see cref="Clipboard"/>.
    /// Each host can register its own backend (SDL on desktop, a WebView bridge
    /// in the editor, or a test stub). Implementations should return false
    /// rather than throw when the OS/browser clipboard is unavailable or denied;
    /// <see cref="Clipboard"/> still guards every call with a try/catch.
    /// </summary>
    public interface IClipboardBackend
    {
        /// <summary>Reads plain text from the clipboard. False when nothing is available.</summary>
        bool TryGetText(out string text);

        /// <summary>Writes plain text to the clipboard. False when the write failed or was denied.</summary>
        bool TrySetText(string text);
    }
}
