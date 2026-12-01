using System.Text.Json;

namespace Editor.Backend.Commands;

public static class CommandValidator
{
    public static bool IsValid(JsonElement input, JsonElement schema)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var requiredProperty in required.EnumerateArray())
        {
            if (requiredProperty.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!input.TryGetProperty(requiredProperty.GetString()!, out _))
            {
                return false;
            }
        }

        return true;
    }
}
