using System.Runtime.InteropServices;

namespace Engine.Frontend.Interop;

internal static class SdlWindow
{
    private const int SdlSyswmWindows = 1;

    public static void SetSize(IntPtr sdlWindowHandle, int width, int height)
    {
        if (sdlWindowHandle == IntPtr.Zero)
            return;

        try
        {
            SDL_SetWindowSize(sdlWindowHandle, width, height);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    public static void SetBordered(IntPtr sdlWindowHandle, bool bordered)
    {
        if (sdlWindowHandle == IntPtr.Zero)
            return;

        try
        {
            SDL_SetWindowBordered(sdlWindowHandle, bordered ? 1 : 0);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    public static IntPtr GetWin32Handle(IntPtr sdlWindowHandle)
    {
        if (sdlWindowHandle == IntPtr.Zero)
            return IntPtr.Zero;

        if (Win32Window.IsWindow(sdlWindowHandle))
            return sdlWindowHandle;

        try
        {
            SdlVersion version = default;
            SDL_GetVersion(ref version);

            SdlSysWMInfo info = default;
            info.Version = version;
            info.Subsystem = SdlSyswmWindows;

            if (SDL_GetWindowWMInfo(sdlWindowHandle, ref info) == 0 ||
                info.Subsystem != SdlSyswmWindows ||
                info.Win.Window == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            return info.Win.Window;
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdlVersion
    {
        public byte Major;
        public byte Minor;
        public byte Patch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdlWin32Info
    {
        public IntPtr Window;
        public IntPtr DeviceContext;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct SdlSysWMInfo
    {
        [FieldOffset(0)] public SdlVersion Version;
        [FieldOffset(4)] public int Subsystem;
        [FieldOffset(8)] public SdlWin32Info Win;
    }

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_GetVersion(ref SdlVersion version);

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int SDL_GetWindowWMInfo(IntPtr window, ref SdlSysWMInfo info);

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_SetWindowBordered(IntPtr window, int bordered);

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_SetWindowSize(IntPtr window, int width, int height);
}
