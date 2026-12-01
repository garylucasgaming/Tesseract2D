using System.Text.Json;

namespace Editor.Backend.Events;

public sealed record EditorEvent(string Type, JsonElement Payload, string? Source = null);
