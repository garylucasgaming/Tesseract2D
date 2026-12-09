using Engine.Core.Gameplay;

namespace Editor.Backend.Maps;

public static class MapViewportTools
{
    /// <summary>Case-insensitive parse; accepts the enum names (webview sends "eraser" etc.).</summary>
    public static bool TryParse(string? text, out MapViewportTool tool)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && Enum.TryParse(text.Trim(), ignoreCase: true, out tool))
        {
            return true;
        }

        tool = MapViewportTool.Brush;
        return false;
    }
}
