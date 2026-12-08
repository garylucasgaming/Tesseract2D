using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Frontend.Shell;

namespace Engine.Frontend.Bridge;

/// <summary>
/// Defines the JSON envelopes exchanged with the React webviews. This class only
/// serializes and parses; dispatch and delivery live in <see cref="BackendBridge"/>.
/// </summary>
public static class BridgeMessages
{
    public static bool TryParseCommand(
        JsonElement message,
        out string requestId,
        out string commandId,
        out JsonElement input)
    {
        requestId = string.Empty;
        commandId = string.Empty;
        input = default;

        if (message.ValueKind != JsonValueKind.Object)
            return false;

        if (!TryGetString(message, "type", out var type) ||
            !string.Equals(type, "command", StringComparison.Ordinal) ||
            !TryGetString(message, "requestId", out requestId) ||
            !TryGetString(message, "id", out commandId) ||
            !message.TryGetProperty("input", out var inputElement) ||
            inputElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        input = inputElement.Clone();
        return true;
    }

    public static string SerializeResult(string requestId, CommandResult result)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["type"] = "command-result",
            ["requestId"] = requestId,
            ["success"] = result.Success,
            ["output"] = result.Success ? result.Output : null,
            ["error"] = result.Success
                ? null
                : new
                {
                    code = result.Error ?? CommandErrors.CommandFailed,
                    message = string.IsNullOrWhiteSpace(result.Message)
                        ? DescribeError(result.Error)
                        : result.Message,
                },
        };

        return JsonSerializer.Serialize(envelope);
    }

    public static string SerializeEvent(EditorEvent editorEvent)
        => JsonSerializer.Serialize(new
        {
            type = "event",
            name = editorEvent.Type,
            source = editorEvent.Source,
            payload = editorEvent.Payload,
        });

    public static bool IsViewportSlotMessage(string message)
        => ViewportSlotMessage.TryParse(message, out _);

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
            return false;

        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static string DescribeError(string? code)
        => code switch
        {
            CommandErrors.InvalidInput => "The command input was invalid.",
            CommandErrors.CommandNotFound => "The requested command is not registered.",
            CommandErrors.CommandFailed => "The command failed.",
            _ => "The command could not be completed.",
        };
}
