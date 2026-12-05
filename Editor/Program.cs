using Engine.Editor;

namespace WinFormsApp1
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            // The WinForms launcher previously had no exception handlers at
            // all: an uncaught exception on a UI callback tore the process
            // down silently. Route everything to the same crash-log directory
            // the Photino frontend uses.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, args) =>
                WriteCrashLog("WinForms.ThreadException", args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception exception)
                    WriteCrashLog($"Unhandled{(args.IsTerminating ? " (terminating)" : string.Empty)}", exception);
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                WriteCrashLog("UnobservedTask", args.Exception);
                args.SetObserved();
            };

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            Application.EnableVisualStyles();
            // Application.Run(new Form1());
            Application.Run(new Tesseract2DLauncher());
        }

        /// <summary>
        /// Writes one timestamped crash record beside the frontend's crash logs
        /// (%LOCALAPPDATA%\Tesseract2D). Never throws.
        /// </summary>
        private static void WriteCrashLog(string kind, Exception exception)
        {
            try
            {
                var directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Tesseract2D");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                File.WriteAllText(
                    path,
                    $"[{kind}] {DateTimeOffset.Now:O}\r\n{exception}");
                Console.Error.WriteLine($"[CRASH] {kind}: {exception}");
            }
            catch
            {
                // Crash reporting must never become the crash.
            }
        }
    }
}
