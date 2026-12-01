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
            "Tesseract2D — Editor Frontend",
            new Point(80, 60),
            new Size(1440, 900),
            shellHtmlPath);
    }

    public static Size EditorMinSize => new(300, 220);

    public int HeaderHeight => EditorTheme.HeaderHeight;

    public Uri LauncherHtmlUri => WithQuery(("mode", "launcher"));

    public Uri EditorHtmlUri => WithQuery(("mode", "editor"));

    public Uri ToolHtmlUri(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId))
            throw new ArgumentException("A tool id is required.", nameof(toolId));

        return WithQuery(("mode", "tool"), ("id", toolId));
    }

    private Uri WithQuery(params (string Key, string Value)[] parameters)
    {
        var builder = new UriBuilder(new Uri(Path.GetFullPath(ShellHtmlPath), UriKind.Absolute));
        builder.Query = string.Join('&', parameters.Select(parameter =>
            $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));
        return builder.Uri;
    }
}
