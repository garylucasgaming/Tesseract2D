using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Engine.Frontend.Shell;

/// <summary>
/// In-app replacement for the native title bar. A chromeless Photino window has
/// no OS title bar, so the React header reports drag, minimize, maximize, close
/// and edge-resize gestures through these messages.
/// </summary>
public enum WindowControlAction
{
    Drag,
    Minimize,
    Maximize,
    Close,
    Raise,
    ResizeStart,
    ResizeMove,
    ResizeEnd,
    MoveStart,
    MoveMove,
    MoveEnd,
    QueryState,
}

/// <summary>
/// Parsed <c>window-control</c> web message. Resize messages carry absolute
/// screen-space pointer coordinates plus an edge mask; the native side computes
/// the new window rectangle from the captured start bounds.
/// </summary>
public readonly record struct WindowControlMessage(
    WindowControlAction Action,
    int Edges = 0,
    int ScreenX = 0,
    int ScreenY = 0)
{
    public const int EdgeLeft = 1;
    public const int EdgeRight = 2;
    public const int EdgeTop = 4;
    public const int EdgeBottom = 8;

    public static bool TryParse(string json, out WindowControlMessage message)
    {
        message = default;

        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetString(root, "type", out var type) ||
                !string.Equals(type, "window-control", StringComparison.OrdinalIgnoreCase) ||
                !TryGetString(root, "action", out var action))
            {
                return false;
            }

            switch (action.ToLowerInvariant())
            {
                case "drag":
                    message = new WindowControlMessage(WindowControlAction.Drag);
                    return true;

                case "minimize":
                    message = new WindowControlMessage(WindowControlAction.Minimize);
                    return true;

                case "maximize":
                    message = new WindowControlMessage(WindowControlAction.Maximize);
                    return true;

                case "close":
                    message = new WindowControlMessage(WindowControlAction.Close);
                    return true;

                case "raise":
                    message = new WindowControlMessage(WindowControlAction.Raise);
                    return true;

                case "state":
                    message = new WindowControlMessage(WindowControlAction.QueryState);
                    return true;

                case "resize":
                    return TryParseResize(root, out message);

                case "move-drag":
                    return TryParseMoveDrag(root, out message);

                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseResize(JsonElement root, out WindowControlMessage message)
    {
        message = default;

        if (!TryGetString(root, "phase", out var phase))
            return false;

        switch (phase.ToLowerInvariant())
        {
            case "start":
                if (!TryParseEdges(root, out var edges) ||
                    !TryGetInt32(root, "x", out var startX) ||
                    !TryGetInt32(root, "y", out var startY))
                {
                    return false;
                }

                message = new WindowControlMessage(WindowControlAction.ResizeStart, edges, startX, startY);
                return true;

            case "move":
                if (!TryGetInt32(root, "x", out var moveX) ||
                    !TryGetInt32(root, "y", out var moveY))
                {
                    return false;
                }

                message = new WindowControlMessage(WindowControlAction.ResizeMove, 0, moveX, moveY);
                return true;

            case "end":
                message = new WindowControlMessage(WindowControlAction.ResizeEnd);
                return true;

            default:
                return false;
        }
    }

    private static bool TryParseMoveDrag(JsonElement root, out WindowControlMessage message)
    {
        message = default;

        if (!TryGetString(root, "phase", out var phase))
            return false;

        switch (phase.ToLowerInvariant())
        {
            case "start":
                if (!TryGetInt32(root, "x", out var startX) ||
                    !TryGetInt32(root, "y", out var startY))
                {
                    return false;
                }

                message = new WindowControlMessage(WindowControlAction.MoveStart, 0, startX, startY);
                return true;

            case "move":
                if (!TryGetInt32(root, "x", out var moveX) ||
                    !TryGetInt32(root, "y", out var moveY))
                {
                    return false;
                }

                message = new WindowControlMessage(WindowControlAction.MoveMove, 0, moveX, moveY);
                return true;

            case "end":
                _ = TryGetInt32(root, "x", out var endX);
                _ = TryGetInt32(root, "y", out var endY);
                message = new WindowControlMessage(WindowControlAction.MoveEnd, 0, endX, endY);
                return true;

            default:
                return false;
        }
    }

    private static bool TryParseEdges(JsonElement root, out int edges)
    {
        edges = 0;
        if (!TryGetString(root, "edge", out var edge))
            return false;

        foreach (var character in edge.ToLowerInvariant())
        {
            switch (character)
            {
                case 'w':
                    edges |= EdgeLeft;
                    break;
                case 'e':
                    edges |= EdgeRight;
                    break;
                case 'n':
                    edges |= EdgeTop;
                    break;
                case 's':
                    edges |= EdgeBottom;
                    break;
                default:
                    return false;
            }
        }

        return edges != 0;
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;

        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetInt32(out value);
    }
}
