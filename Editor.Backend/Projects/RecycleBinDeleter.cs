using System.Runtime.InteropServices;

namespace Editor.Backend.Projects;

/// <summary>
/// Sends files and directories to the Windows recycle bin. This type never calls
/// <see cref="Directory.Delete(string)"/> or <see cref="File.Delete(string)"/> on
/// the target; non-Windows hosts get a clear <see cref="PlatformNotSupportedException"/>.
/// </summary>
public sealed class RecycleBinDeleter : IRecycleBinDeleter
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    public void DeleteFile(string path)
        => SendToRecycleBin(path, isDirectory: false);

    public void DeleteDirectory(string path)
        => SendToRecycleBin(path, isDirectory: true);

    private static void SendToRecycleBin(string path, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A path is required.", nameof(path));
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Recycle bin deletion is only supported on Windows.");
        }

        var fullPath = Path.GetFullPath(path);
        if (isDirectory && !Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: '{fullPath}'.");
        }

        if (!isDirectory && !File.Exists(fullPath))
        {
            throw new FileNotFoundException($"File not found: '{fullPath}'.", fullPath);
        }

        var operation = new ShFileOpStruct
        {
            wFunc = FoDelete,
            pFrom = fullPath + '\0' + '\0',
            fFlags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi),
        };

        var result = SHFileOperation(ref operation);
        if (result != 0)
        {
            throw new IOException(
                $"Failed to send '{fullPath}' to the recycle bin (SHFileOperation error {result}).");
        }

        if (operation.fAnyOperationsAborted)
        {
            throw new IOException($"Sending '{fullPath}' to the recycle bin was aborted.");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);
}
