namespace Editor.Backend.Viewport;

/// <summary>
/// Canonical viewport tool mode names. React and the native viewport mirror these
/// strings; the backend is the only writer.
/// </summary>
public static class ViewportToolModes
{
    public const string Translate = "Translate";
    public const string Scale = "Scale";
    public const string Size = "Size";
    public const string TilePaint = "TilePaint";

    public static readonly IReadOnlyList<string> ValidModes = Array.AsReadOnly(new[]
    {
        Translate,
        Scale,
        Size,
        TilePaint,
    });
}
