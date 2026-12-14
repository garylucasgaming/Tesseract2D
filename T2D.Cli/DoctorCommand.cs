namespace T2D.Cli;

/// <summary>
/// <c>t2d doctor</c>: verifies the local setup end to end — pipe connectable,
/// command catalog readable, project open — and prints a short summary.
/// </summary>
internal static class DoctorCommand
{
    public static async Task<int> RunAsync(CancellationToken cancellation)
    {
        if (BridgeConnect.IsDisabledByEnvironment)
        {
            Console.Error.WriteLine($"[doctor] FAIL — {BridgeConnect.UnreachableMessage}");
            return ExitCodes.BridgeUnavailable;
        }

        Console.WriteLine("[doctor] checking the Tesseract2D editor AI bridge…");
        Console.WriteLine("[doctor] cli      : dispatch --file <path> / --stdin supported (long and quote-heavy payloads)");
        using var client = new PipeClient();

        PipeResponse describeResponse;
        try
        {
            // Connecting succeeds even against a stale listener instance, so
            // the first real round-trip is the "bridge is serving" check.
            await client.RequestAsync("scene.list", "{}", cancellation).ConfigureAwait(false);
            Console.WriteLine($"[doctor] pipe     : CONNECTED ({PipeClient.DefaultPipeName})");
            describeResponse = await client.RequestAsync("command.describe", "{}", cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[doctor] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        if (!describeResponse.Ok || describeResponse.Output is null)
        {
            Console.Error.WriteLine($"[doctor] FAIL — command.describe failed: {describeResponse.Error} {describeResponse.Message}");
            return ExitCodes.CommandFailed;
        }

        var catalog = CommandCatalogSnapshot.Parse(describeResponse.Output.Value);
        Console.WriteLine($"[doctor] describe : OK ({catalog.Commands.Count} commands registered)");

        PipeResponse filesResponse;
        try
        {
            filesResponse = await client.RequestAsync("files.list", "{}", cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[doctor] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        if (filesResponse.Ok)
        {
            Console.WriteLine("[doctor] project  : OPEN (files.list succeeded)");
            Console.WriteLine("[doctor] PASS — editor bridge is healthy.");
            return ExitCodes.Success;
        }

        Console.WriteLine($"[doctor] project  : NOT OPEN ({filesResponse.Error}: {filesResponse.Message})");
        Console.WriteLine("[doctor] FAIL — the bridge answers, but no project is open in the editor.");
        return ExitCodes.CommandFailed;
    }
}
