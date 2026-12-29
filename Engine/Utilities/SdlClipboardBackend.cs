#if !KNI
using System;
using System.Runtime.InteropServices;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Desktop clipboard backend backed by SDL2's clipboard functions
    /// (<c>SDL_GetClipboardText</c>/<c>SDL_SetClipboardText</c>). SDL2 ships as
    /// the DesktopGL native dependency of Engine.Core, so no extra package is
    /// needed. Missing natives or SDL errors report false; <see cref="Clipboard"/>
    /// also catches unexpected failures.
    /// </summary>
    public sealed class SdlClipboardBackend : IClipboardBackend
    {
        public bool TryGetText(out string text)
        {
            text = string.Empty;
            try
            {
                IntPtr pointer = SDL_GetClipboardText();
                if(pointer == IntPtr.Zero)
                    return false;

                try
                {
                    string? value = Marshal.PtrToStringUTF8(pointer);
                    if(string.IsNullOrEmpty(value))
                        return false;

                    text = value;
                    return true;
                }
                finally
                {
                    SDL_free(pointer);
                }
            }
            catch(Exception exception) when (exception is DllNotFoundException
                or EntryPointNotFoundException
                or BadImageFormatException)
            {
                return false;
            }
        }

        public bool TrySetText(string text)
        {
            if(text == null)
                return false;

            try
            {
                // SDL_SetClipboardText returns 0 on success, negative on error.
                return SDL_SetClipboardText(text) == 0;
            }
            catch(Exception exception) when (exception is DllNotFoundException
                or EntryPointNotFoundException
                or BadImageFormatException)
            {
                return false;
            }
        }

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SDL_GetClipboardText();

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SDL_SetClipboardText(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SDL_free(IntPtr memory);
    }
}
#endif
