using System.Collections.ObjectModel;
using System.Text.Json;
using Editor.Backend.Settings;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Theme;

/// <summary>
/// Immutable snapshot of the colors used by both the React shell and the native
/// viewport. User overrides are validated against the generated theme catalog.
/// </summary>
public sealed class FrontendThemeSnapshot
{
    public FrontendThemeSnapshot(
        IReadOnlyDictionary<string, Color> colors,
        IReadOnlyDictionary<string, string> cssValues,
        IReadOnlyDictionary<string, bool> fx)
    {
        Colors = new ReadOnlyDictionary<string, Color>(
            new Dictionary<string, Color>(colors, StringComparer.OrdinalIgnoreCase));
        CssValues = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(cssValues, StringComparer.OrdinalIgnoreCase));
        Fx = new ReadOnlyDictionary<string, bool>(
            new Dictionary<string, bool>(fx, StringComparer.OrdinalIgnoreCase));
    }

    public IReadOnlyDictionary<string, Color> Colors { get; }

    public IReadOnlyDictionary<string, string> CssValues { get; }

    /// <summary>
    /// Global effect toggles (glow, bloom, viewportAmbientGlow). Keys absent from
    /// a preview payload stay at the normalized default (<c>true</c>).
    /// </summary>
    public IReadOnlyDictionary<string, bool> Fx { get; }
}

/// <summary>
/// Holds the current runtime theme. <see cref="Apply"/> atomically replaces the
/// snapshot so a repaint never observes a partially updated palette.
/// </summary>
public sealed class FrontendThemeState
{
    private static readonly JsonSerializerOptions PreviewOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private FrontendThemeSnapshot _current;

    public FrontendThemeState(UserSettingsDto? settings = null)
    {
        _current = BuildSnapshot(settings);
    }

    public FrontendThemeSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public Color GetColor(string token) => Current.Colors[token];

    public string GetCssValue(string token) => Current.CssValues[token];

    public void Apply(UserSettingsDto? settings)
    {
        var snapshot = BuildSnapshot(settings);
        lock (_gate)
        {
            _current = snapshot;
        }
    }

    /// <summary>
    /// Applies a command/event payload without loading or saving persisted settings.
    /// Payloads without a themeColors object are ignored so unrelated events cannot
    /// clear a live draft. The themeFx toggles ride along in the same payload;
    /// missing keys normalize to enabled.
    /// </summary>
    public void ApplyPreview(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("themeColors", out var themeColors) ||
            themeColors.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var settings = payload.Deserialize<UserSettingsDto>(PreviewOptions);
        if (settings is not null)
            Apply(settings);
    }

    private static FrontendThemeSnapshot BuildSnapshot(UserSettingsDto? settings)
    {
        var defaults = BuildDefaults();
        var colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        var cssValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in defaults)
        {
            colors[pair.Key] = pair.Value.Color;
            cssValues[pair.Key] = pair.Value.Css;
        }

        if (settings?.ThemeColors is not null)
        {
            foreach (var pair in settings.ThemeColors)
            {
                if (!ThemeTokenCatalog.KnownColors.Contains(pair.Key))
                {
                    continue;
                }

                var normalized = ThemeTokenCatalog.NormalizeHex(pair.Value);
                if (normalized is null)
                {
                    continue;
                }

                colors[pair.Key] = ParseHex(normalized);
                cssValues[pair.Key] = normalized;
            }
        }

        return new FrontendThemeSnapshot(colors, cssValues, NormalizeFx(settings));
    }

    /// <summary>
    /// Normalizes the global effect toggles for the native viewport: missing
    /// keys are enabled, unknown keys are dropped.
    /// </summary>
    private static Dictionary<string, bool> NormalizeFx(UserSettingsDto? settings)
    {
        var fx = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["glow"] = true,
            ["bloom"] = true,
            ["viewportAmbientGlow"] = true,
        };
        if (settings?.ThemeFx is null)
        {
            return fx;
        }

        foreach (var pair in settings.ThemeFx)
        {
            if (ThemeTokenCatalog.KnownFx.Contains(pair.Key))
            {
                fx[pair.Key] = pair.Value;
            }
        }

        return fx;
    }

    private static Dictionary<string, (Color Color, string Css)> BuildDefaults()
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["void"] = (EditorTheme.Void, EditorTheme.VoidHex),
            ["ambient"] = (EditorTheme.Ambient, EditorTheme.AmbientHex),
            ["panel0"] = (EditorTheme.Panel0, EditorTheme.Panel0Hex),
            ["panel1"] = (EditorTheme.Panel1, EditorTheme.Panel1Hex),
            ["cyan"] = (EditorTheme.Cyan, EditorTheme.CyanHex),
            ["violet"] = (EditorTheme.Violet, EditorTheme.VioletHex),
            ["pink"] = (EditorTheme.Pink, EditorTheme.PinkHex),
            ["text"] = (EditorTheme.Text, EditorTheme.TextHex),
            ["muted"] = (EditorTheme.Muted, EditorTheme.MutedHex),
            ["meterPurple"] = (EditorTheme.MeterPurple, EditorTheme.MeterPurpleHex),
            ["meterMagenta"] = (EditorTheme.MeterMagenta, EditorTheme.MeterMagentaHex),
            ["meterRed"] = (EditorTheme.MeterRed, EditorTheme.MeterRedHex),
            ["meterHot"] = (EditorTheme.MeterHot, EditorTheme.MeterHotHex),
            ["canvas"] = (EditorTheme.Canvas, EditorTheme.VoidHex),
            ["ambientGlow"] = (EditorTheme.AmbientGlow, EditorTheme.AmbientHex),
            ["surfaceStart"] = (EditorTheme.SurfaceStart, EditorTheme.Panel0Hex),
            ["surfaceEnd"] = (EditorTheme.SurfaceEnd, EditorTheme.Panel1Hex),
            ["borderActive"] = (EditorTheme.BorderActive, EditorTheme.CyanHex),
            ["borderPanel"] = (EditorTheme.BorderPanel, EditorTheme.VioletHex),
            ["accent"] = (EditorTheme.Accent, EditorTheme.PinkHex),
            ["textPrimary"] = (EditorTheme.TextPrimary, EditorTheme.TextHex),
            ["textMuted"] = (EditorTheme.TextMuted, EditorTheme.MutedHex),
            ["waveform"] = (EditorTheme.Waveform, EditorTheme.CyanHex),
            ["gridMinor"] = (
                EditorTheme.WithAlpha(EditorTheme.Cyan, 24),
                EditorTheme.CyanHex + "18"),
            ["gridMajor"] = (
                EditorTheme.WithAlpha(EditorTheme.Cyan, 24),
                EditorTheme.CyanHex + "18"),
            ["axisX"] = (
                EditorTheme.WithAlpha(EditorTheme.Violet, 72),
                EditorTheme.VioletHex + "48"),
            ["axisY"] = (
                EditorTheme.WithAlpha(EditorTheme.Pink, 56),
                EditorTheme.PinkHex + "38"),
        };

    private static Color ParseHex(string hex)
    {
        var red = Convert.ToByte(hex.Substring(1, 2), 16);
        var green = Convert.ToByte(hex.Substring(3, 2), 16);
        var blue = Convert.ToByte(hex.Substring(5, 2), 16);
        var alpha = hex.Length == 9 ? Convert.ToByte(hex.Substring(7, 2), 16) : (byte)255;
        return new Color(red, green, blue, alpha);
    }
}
