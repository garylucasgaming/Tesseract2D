using Engine.Core.Runtime;
using Engine.Desktop.Host;

// Repository sample host: runs the engine with no project unless --project,
// TESSERACT2D_PROJECT_ROOT, or a discovered Content/ProjectManifest.db says otherwise.
var options = DesktopLaunchOptions.Parse(args, AppContext.BaseDirectory);
options.ExitOnEscape = true;

using var game = new DesktopGame(options);
game.Run();
