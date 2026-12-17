using Engine.Core.Runtime;
using Engine.Desktop.Host;

// Project-owned DesktopGL host. Gameplay code is compile-time linked and copied
// next to this executable; DesktopGame force-loads it before scene deserialization
// so the project's components, systems, and scripts resolve.
var options = DesktopLaunchOptions.Parse(args, AppContext.BaseDirectory);
options.GameplayAssemblyName = "CardRoguelite.Gameplay";

using var game = new DesktopGame(options);
game.Run();
