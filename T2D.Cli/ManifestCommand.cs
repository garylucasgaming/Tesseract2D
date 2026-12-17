using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// <c>t2d manifest [--out path]</c>: writes a checked-in-style JSON manifest of
/// the full editor command surface (id, title, mutability, input schema per
/// command) for offline agent discovery. Default output is
/// <c>t2d-command-manifest.json</c> in the current directory.
/// </summary>
internal static class ManifestCommand
{
    public static async Task<int> RunAsync(string? outputPath, CancellationToken cancellation)
    {
        using var client = new PipeClient();
        CommandCatalogSnapshot catalog;
        try
        {
            catalog = await BridgeConnect.DescribeAsync(client, cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[manifest] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        var commands = new List<object>(catalog.Commands.Count);
        foreach (var command in catalog.Commands)
        {
            // The editor reports the input schema as a JSON string; re-parse it
            // so the manifest carries a real object (fall back to the string).
            object inputSchema;
            try
            {
                using var schemaDocument = JsonDocument.Parse(command.InputSchemaJson);
                inputSchema = schemaDocument.RootElement.Clone();
            }
            catch (JsonException)
            {
                inputSchema = command.InputSchemaJson;
            }

            commands.Add(new
            {
                id = command.Id,
                title = command.Title,
                mutatesScene = command.MutatesScene,
                mutatesFiles = command.MutatesFiles,
                undoable = command.Undoable,
                requiresEditorMode = command.RequiresEditorMode,
                available = command.Available,
                inputSchema,
            });
        }

        var manifest = new
        {
            schema = "t2d-command-manifest/1",
            generatedAt = DateTime.UtcNow.ToString("u"),
            pipeName = PipeClient.ResolvePipeName(),
            commandCount = commands.Count,
            commands,
        };

        var targetPath = string.IsNullOrWhiteSpace(outputPath) ? "t2d-command-manifest.json" : outputPath;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(
                targetPath,
                JsonSerializer.Serialize(manifest, Json.Indented),
                cancellation).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"[manifest] FAIL — could not write '{targetPath}': {exception.Message}");
            return ExitCodes.CommandFailed;
        }

        Console.WriteLine($"[manifest] wrote {commands.Count} commands to {Path.GetFullPath(targetPath)}");
        return ExitCodes.Success;
    }
}
