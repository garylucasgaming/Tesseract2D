namespace Editor.Backend.Settings;

/// <summary>
/// Editor-only theme tokens that a user may override in per-user settings. These
/// names are not scene, entity, or project manifest data.
/// </summary>
public static class ThemeTokenCatalog
{
    public static IReadOnlySet<string> KnownColors { get; } = new HashSet<string>(
        new[]
        {
            "void",
            "ambient",
            "panel0",
            "panel1",
            "cyan",
            "violet",
            "pink",
            "text",
            "muted",
            "meterPurple",
            "meterMagenta",
            "meterRed",
            "meterHot",
            "canvas",
            "ambientGlow",
            "surfaceStart",
            "surfaceEnd",
            "borderActive",
            "borderPanel",
            "accent",
            "textPrimary",
            "textMuted",
            "waveform",
            "gridMinor",
            "gridMajor",
            "axisX",
            "axisY",
        },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Global effect toggle names accepted in the <c>themeFx</c> settings block.
    /// All toggles default to enabled; a missing key means "on".
    /// </summary>
    public static IReadOnlySet<string> KnownFx { get; } = new HashSet<string>(
        new[]
        {
            "glow",
            "bloom",
            "viewportAmbientGlow",
        },
        StringComparer.OrdinalIgnoreCase);

    public static string? NormalizeHex(string? value)
    {
        if (value is null || (value.Length != 7 && value.Length != 9) || value[0] != '#')
        {
            return null;
        }

        for (var index = 1; index < value.Length; index++)
        {
            if (!Uri.IsHexDigit(value[index]))
            {
                return null;
            }
        }

        return value.ToUpperInvariant();
    }
}
