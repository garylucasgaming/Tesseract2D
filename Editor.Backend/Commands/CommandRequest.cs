using System.Text.Json;
using Editor.Backend.Events;

namespace Editor.Backend.Commands;

public sealed record CommandRequest(
    string Id,
    JsonElement Input,
    string? RequestId = null,
    string? Source = null);
