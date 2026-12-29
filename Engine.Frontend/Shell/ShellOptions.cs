using System.Drawing;
using Engine.Frontend.Theme;

namespace Engine.Frontend.Shell;

public sealed record ShellOptions(
    string Title,
    Point Location,
    Size Size,
    string ShellHtmlPath,
    int FrameServerPort = 0)
{
    public static ShellOptions CreateDefault(int frameServerPort = 0)
    {
        var shellHtmlPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        if (!File.Exists(shellHtmlPath))
            throw new FileNotFoundException("Frontend shell HTML is missing from the output directory.", shellHtmlPath);

        return new ShellOptions(
            "Tesseract2D — Editor Frontend",
            new Point(80, 60),
            new Size(1440, 900),
            shellHtmlPath,
            frameServerPort);
    }

    public static Size EditorMinSize => new(300, 220);

    public int HeaderHeight => EditorTheme.HeaderHeight;

    public Uri LauncherHtmlUri => WithQuery(("mode", "launcher"));

    /// <summary>
    /// Editor-mode shell URI. Carries the loopback frame-server port as
    /// <c>framePort</c> when known: the document reload that enters editor mode
    /// is a deterministic delivery channel for it (the one-shot Photino
    /// announce message can be dropped while the webview is still loading, and
    /// EditorShell remounts need the port again).
    /// </summary>
    public Uri EditorHtmlUri
    {
        get
        {
            var parameters = new List<(string Key, string Value)> { ("mode", "editor") };
            if (FrameServerPort > 0)
            {
                parameters.Add(("framePort", FrameServerPort.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)));
            }

            return WithQuery([.. parameters]);
        }
    }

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
