namespace T2D.Cli;

/// <summary>
/// Small connect/discover helper shared by all verbs so the "editor not
/// running / bridge disabled" cases produce one consistent message and are
/// checked the same way everywhere (environment variable first — an explicit
/// opt-out — then the pipe itself).
/// </summary>
internal static class BridgeConnect
{
    /// <summary>Whether the editor's opt-out variable is set in this process's environment.</summary>
    public static bool IsDisabledByEnvironment
        => Environment.GetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE") == "1";

    /// <summary>Text used by every verb when the pipe cannot be reached.</summary>
    public static string UnreachableMessage
        => IsDisabledByEnvironment
            ? "The editor AI bridge is disabled: T2D_DISABLE_AI_BRIDGE=1 is set for the editor process. Remove the variable and restart the editor."
            : $"The editor AI bridge is not reachable: no pipe '{PipeClient.ResolvePipeName()}' was found within {PipeClient.DefaultConnectTimeoutMs} ms. Start the Tesseract2D editor and try again.";

    /// <summary>Fetches the editor command catalog via <c>command.describe</c>.</summary>
    public static async Task<CommandCatalogSnapshot> DescribeAsync(PipeClient client, CancellationToken cancellation = default)
    {
        var response = await client.RequestAsync("command.describe", "{}", cancellation).ConfigureAwait(false);
        if (!response.Ok || response.Output is null)
        {
            throw new BridgeProtocolException("command.describe returned no output.");
        }

        return CommandCatalogSnapshot.Parse(response.Output.Value);
    }
}
