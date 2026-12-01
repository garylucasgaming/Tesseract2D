using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Engine.Frontend.Shell;

public sealed record ViewportSlotMessage(int X, int Y, int Width, int Height)
{
    public static bool TryParse(string json, [NotNullWhen(true)] out ViewportSlotMessage? message)
    {
        message = null;

        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!TryGetString(root, "type", out var type) ||
                !string.Equals(type, "viewport-slot", StringComparison.OrdinalIgnoreCase) ||
                !TryGetInt32(root, "x", out var x) ||
                !TryGetInt32(root, "y", out var y) ||
                !TryGetInt32(root, "width", out var width) ||
                !TryGetInt32(root, "height", out var height) ||
                x < 0 || y < 0 || width <= 0 || height <= 0)
            {
                return false;
            }

            message = new ViewportSlotMessage(x, y, width, height);
            return true;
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
