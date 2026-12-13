using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// <c>t2d dispatch &lt;commandId&gt; [jsonInput]</c>: one-shot direct dispatch.
/// Prints the raw output JSON (or the failure envelope) to stdout; nonzero exit
/// when the command fails.
/// </summary>
internal static class DispatchCommand
{
    public static async Task<int> RunAsync(string? commandId, string? jsonInput, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            Console.Error.WriteLine("[dispatch] FAIL — a command id is required, e.g.: t2d dispatch scene.list");
            return ExitCodes.BadArgs;
        }

        JsonElement input;
        if (string.IsNullOrWhiteSpace(jsonInput))
        {
            input = JsonSerializer.SerializeToElement(new { });
        }
        else
        {
            try
            {
                using var document = JsonDocument.Parse(jsonInput);
                input = document.RootElement.Clone();
            }
            catch (JsonException exception)
            {
                Console.Error.WriteLine($"[dispatch] FAIL — input is not valid JSON: {exception.Message}");
                return ExitCodes.BadArgs;
            }
        }

        using var client = new PipeClient();
        PipeResponse response;
        try
        {
            response = await client.RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[dispatch] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        if (response.Ok)
        {
            Console.WriteLine(response.Output is { } output ? JsonSerializer.Serialize(output, Json.Indented) : "{}");
            return ExitCodes.Success;
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = false,
            error = response.Error ?? "CommandFailed",
            message = response.Message ?? "Command failed.",
        }, Json.Indented));
        Console.Error.WriteLine($"[dispatch] FAIL — {response.Error}: {response.Message}");
        return ExitCodes.CommandFailed;
    }
}
