using System.Runtime.InteropServices;

namespace Engine.Frontend.Shell;

/// <summary>
/// Vista-style native folder picker over the shell COM <c>IFileOpenDialog</c>
/// with <c>FOS_PICKFOLDERS</c>. No WinForms or NuGet dependency — Alpha is
/// DesktopGL/Windows only. The dialog requires COM single-threaded apartment
/// state, so <see cref="Pick"/> pumps a dedicated STA thread and blocks until
/// the user confirms or cancels (cancel returns <c>null</c>).
/// </summary>
internal static class FolderPicker
{
    private const uint FosPickFolders = 0x00000020;
    private const uint FosForceFileSystem = 0x00000040;
    private const int HResultCancelled = unchecked((int)0x800704C7); // ERROR_CANCELLED

    /// <summary>
    /// Shows the picker and returns the chosen folder's full path, or
    /// <c>null</c> when the user cancels. Safe to call from any thread.
    /// </summary>
    public static string? Pick(string? title = null)
    {
        string? selected = null;
        Exception? failure = null;

        // The command dispatcher runs on thread-pool threads (MTA); the shell
        // dialog needs an STA host, so it gets a short-lived dedicated one.
        var sta = new Thread(() =>
        {
            try
            {
                selected = PickOnSta(title);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        return failure is null ? selected : throw failure;
    }

    private static string? PickOnSta(string? title)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialog();
        try
        {
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | FosPickFolders | FosForceFileSystem);
            if (!string.IsNullOrWhiteSpace(title))
            {
                dialog.SetTitle(title);
            }

            int hresult = dialog.Show(IntPtr.Zero);
            if (hresult == HResultCancelled)
            {
                return null;
            }

            Marshal.ThrowExceptionForHR(hresult);
            dialog.GetResult(out IShellItem item);
            item.GetDisplayName(SigdnFileSystemPath, out var path);
            return path == IntPtr.Zero ? null : Marshal.PtrToStringUni(path);
        }
        finally
        {
            _ = Marshal.ReleaseComObject(dialog);
        }
    }

    private const uint SigdnFileSystemPath = 0x80058000;

    [ComImport]
    [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    [ClassInterface(ClassInterfaceType.None)]
    // Non-sealed: ComImport coclass casts require an open inheritance
    // contract; a sealed coclass makes the cast a compile error.
    private class FileOpenDialog
    {
    }

    /// <summary>
    /// Minimal <c>IFileOpenDialog</c> declaration. Slots before the members we
    /// use are declared as stubs so the COM vtable order stays correct.
    /// </summary>
    [ComImport]
    [Guid("D57C7288-D4AD-4768-BE02-9D969532D960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(IntPtr owner);

        void SetFileTypes(uint count, IntPtr filterSpec);

        void SetFileTypeIndex(uint index);

        void GetFileTypeIndex(out uint index);

        void Advise(IntPtr events, out uint cookie);

        void Unadvise(uint cookie);

        void SetOptions(uint options);

        void GetOptions(out uint options);

        void SetDefaultFolder(IShellItem item);

        void SetFolder(IShellItem item);

        void GetFolder(out IShellItem item);

        void GetCurrentSelection(out IShellItem item);

        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);

        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);

        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);

        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int GetResult(out IShellItem item);

        void AddPlace(IShellItem item, int mode);

        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);

        void Close(int hresult);

        void SetClientGuid(in Guid guid);

        void ClearClientData();

        void SetFilter(IntPtr filter);

        void GetResults(out IntPtr results);

        void GetSelectedItems(out IntPtr items);
    }

    /// <summary>Minimal <c>IShellItem</c>; only <c>GetDisplayName</c> is used.</summary>
    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindingContext, in Guid handlerId, in Guid riid, out IntPtr handler);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint displayNameType, out IntPtr name);

        void GetAttributes(uint mask, out uint attributes);

        void Compare(IShellItem other, uint hint, out int order);
    }
}
