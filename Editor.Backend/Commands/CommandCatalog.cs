namespace Editor.Backend.Commands;

public sealed class CommandCatalog
{
    private readonly Dictionary<string, CommandRegistration> _commands = new(StringComparer.Ordinal);

    public void Register(CommandMetadata metadata, CommandHandler handler, bool allowOverride = false)
    {
        if (_commands.ContainsKey(metadata.Id) && !allowOverride)
        {
            throw new InvalidOperationException($"A command with id '{metadata.Id}' is already registered.");
        }

        _commands[metadata.Id] = new CommandRegistration(metadata, handler);
    }

    public Task<IReadOnlyList<CommandMetadata>> DescribeAsync()
    {
        var descriptions = _commands.Values.Select(registration => registration.Metadata).ToList();
        return Task.FromResult<IReadOnlyList<CommandMetadata>>(descriptions);
    }

    internal bool TryGet(string id, out CommandMetadata metadata, out CommandHandler handler)
    {
        if (_commands.TryGetValue(id, out var registration))
        {
            metadata = registration.Metadata;
            handler = registration.Handler;
            return true;
        }

        metadata = null!;
        handler = null!;
        return false;
    }

    private sealed record CommandRegistration(CommandMetadata Metadata, CommandHandler Handler);
}
