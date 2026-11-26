using System.Drawing;
using Engine.Frontend.Theme;

namespace Engine.Frontend.Shell;

public sealed record ShellOptions(
    string Title,
    Point Location,
    Size Size,
    string ShellHtmlPath)
{
    public static ShellOptions CreateDefault()
    {
        var shellHtmlPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        if (!File.Exists(shellHtmlPath))
            throw new FileNotFoundException("Frontend shell HTML is missing from the output directory.", shellHtmlPath);

        return new ShellOptions(
            "Tesseract2D — Editor Frontend (Foundation)",
            new Point(80, 60),
            new Size(1440, 900),
            shellHtmlPath);
    }

    public int HeaderHeight => EditorTheme.HeaderHeight;
}
