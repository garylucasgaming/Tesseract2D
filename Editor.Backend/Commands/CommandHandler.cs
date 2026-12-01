using System.Text.Json;

namespace Editor.Backend.Commands;

public delegate JsonElement CommandHandler(JsonElement input, CommandContext context);
