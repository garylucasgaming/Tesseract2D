using System;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Small platform-neutral clipboard service for copy/paste in UI text
    /// fields and scripts. Desktop builds default to <see cref="SdlClipboardBackend"/>
    /// (SDL2 clipboard via the DesktopGL native dependency); hosts with a
    /// different clipboard model (for example the editor WebView shell) can
    /// replace <see cref="Backend"/>.
    /// <para>
    /// Failure/absence is always reported as false and never throws: a denied
    /// OS/browser clipboard, a missing native library, or a null backend all
    /// behave like an empty clipboard.
    /// </para>
    /// </summary>
    public static class Clipboard
    {
        private static IClipboardBackend? _backend = CreateDefaultBackend();

        /// <summary>
        /// Active clipboard backend. Null disables clipboard access (all calls
        /// return false). Read/written atomically so tests and hosts can swap it.
        /// </summary>
        public static IClipboardBackend? Backend
        {
            get => Volatile.Read(ref _backend);
            set => Volatile.Write(ref _backend, value);
        }

        /// <summary>
        /// Reads plain text from the clipboard. Returns false when no backend is
        /// registered, the clipboard is empty/unavailable, or the backend fails.
        /// </summary>
        public static bool TryGetText(out string text)
        {
            text = string.Empty;
            var backend = Backend;
            if(backend == null)
                return false;

            try
            {
                if(!backend.TryGetText(out var value) || string.IsNullOrEmpty(value))
                {
                    text = string.Empty;
                    return false;
                }

                text = value;
                return true;
            }
            catch(Exception exception)
            {
                Log.Warning($"[Clipboard] Read failed: {exception.Message}");
                text = string.Empty;
                return false;
            }
        }

        /// <summary>
        /// Writes plain text to the clipboard. Null input is rejected; any
        /// backend failure returns false without throwing.
        /// </summary>
        public static bool TrySetText(string? text)
        {
            if(text == null)
                return false;

            var backend = Backend;
            if(backend == null)
                return false;

            try
            {
                return backend.TrySetText(text);
            }
            catch(Exception exception)
            {
                Log.Warning($"[Clipboard] Write failed: {exception.Message}");
                return false;
            }
        }

        private static IClipboardBackend? CreateDefaultBackend()
        {
#if KNI
            // KNI Android/browser builds have no SDL2 desktop library in
            // Engine.Core; hosts can register their own backend.
            return null;
#else
            return new SdlClipboardBackend();
#endif
        }
    }
}
