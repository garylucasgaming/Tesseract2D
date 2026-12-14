namespace T2D.Cli;

/// <summary>
/// <c>t2d describe [domainFilter]</c>: prints the editor command surface
/// (id, title, mutability) filtered by an optional id prefix, from
/// <c>command.describe</c>.
/// </summary>
internal static class DescribeCommand
{
    public static async Task<int> RunAsync(string? domainFilter, CancellationToken cancellation)
    {
        using var client = new PipeClient();
        CommandCatalogSnapshot catalog;
        try
        {
            catalog = await BridgeConnect.DescribeAsync(client, cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[describe] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        var entries = catalog.Commands;
        if (!string.IsNullOrEmpty(domainFilter))
        {
            entries = entries.Where(command => command.Id.StartsWith(domainFilter, StringComparison.Ordinal)).ToArray();
        }

        foreach (var command in entries)
        {
            var flags = command.MutatesScene
                ? "mutates"
                : command.MutatesFiles ? "mutates-files" : "read";
            if (command.RequiresEditorMode)
            {
                flags += " editor-mode";
            }

            if (!command.IsUsable)
            {
                flags += " unavailable";
            }

            Console.WriteLine($"{command.Id}\t{command.Title}\t{flags}");
        }

        Console.Error.WriteLine($"[describe] {entries.Count} of {catalog.Commands.Count} commands"
            + (domainFilter is null ? string.Empty : $" (filter '{domainFilter}')"));
        return ExitCodes.Success;
    }
}
