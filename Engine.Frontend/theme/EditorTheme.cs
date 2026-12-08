// Generated from theme/theme.json by tools/generate-theme.mjs. Do not edit by hand.
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Theme;

public static class EditorTheme
{
    public const string VoidHex = "#080416";
    public const string AmbientHex = "#1B0A38";
    public const string Panel0Hex = "#0C0922";
    public const string Panel1Hex = "#140C2E";
    public const string CyanHex = "#24E6FF";
    public const string VioletHex = "#D938FF";
    public const string PinkHex = "#FF2E9E";
    public const string GreenHex = "#00FF9D";
    public const string AmberHex = "#FFB800";
    public const string TextHex = "#F4F6FF";
    public const string MutedHex = "#9BA3C7";
    public const string MeterPurpleHex = "#9D4EDD";
    public const string MeterMagentaHex = "#F72585";
    public const string MeterRedHex = "#FF4D4D";
    public const string MeterHotHex = "#FF2A55";

    public static readonly Color Void = FromHex(VoidHex);
    public static readonly Color Ambient = FromHex(AmbientHex);
    public static readonly Color Panel0 = FromHex(Panel0Hex);
    public static readonly Color Panel1 = FromHex(Panel1Hex);
    public static readonly Color Cyan = FromHex(CyanHex);
    public static readonly Color Violet = FromHex(VioletHex);
    public static readonly Color Pink = FromHex(PinkHex);
    public static readonly Color Green = FromHex(GreenHex);
    public static readonly Color Amber = FromHex(AmberHex);
    public static readonly Color Text = FromHex(TextHex);
    public static readonly Color Muted = FromHex(MutedHex);
    public static readonly Color MeterPurple = FromHex(MeterPurpleHex);
    public static readonly Color MeterMagenta = FromHex(MeterMagentaHex);
    public static readonly Color MeterRed = FromHex(MeterRedHex);
    public static readonly Color MeterHot = FromHex(MeterHotHex);

    /* Semantic aliases */
    public static readonly Color Canvas = Void;
    public static readonly Color AmbientGlow = Ambient;
    public static readonly Color SurfaceStart = Panel0;
    public static readonly Color SurfaceEnd = Panel1;
    public static readonly Color BorderActive = Cyan;
    public static readonly Color BorderPanel = Violet;
    public static readonly Color Accent = Pink;
    public static readonly Color TextPrimary = Text;
    public static readonly Color TextMuted = Muted;
    public static readonly Color Waveform = Cyan;
    public static readonly Color[] MeterGradient =
    [
        MeterPurple,
        MeterMagenta,
        MeterRed,
        MeterHot,
    ];

    /* Component tokens */
    public const int PanelRadius = 10;
    public const int PanelStroke = 1;
    public const int PanelPadding = 18;
    public const int DialTrackWidth = 2;
    public const int MeterGap = 6;
    public const int MeterRadius = 8;
    public const int WaveformTickWidth = 1;
    public const int WaveformTickSpacing = 5;
    public const int HeaderHeight = 52;
    public const int LeftPanelWidth = 260;
    public const int RightPanelWidth = 300;
    public const int BottomPanelHeight = 176;

    public static Color WithAlpha(Color color, byte alpha) => new(color.R, color.G, color.B, alpha);

    private static Color FromHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#')
            throw new ArgumentException($"Expected #RRGGBB, got '{hex}'.", nameof(hex));

        return new Color(
            Convert.ToByte(hex[1..3], 16),
            Convert.ToByte(hex[3..5], 16),
            Convert.ToByte(hex[5..7], 16));
    }
}
