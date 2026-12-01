namespace Editor.Backend.Commands;

/// <summary>
/// Raised by a command handler whose preconditions are not met in the current
/// editor mode. The dispatcher maps it to a typed command failure without
/// publishing the command's normal events.
/// </summary>
internal sealed class CommandBlockedException : Exception
{
    public CommandBlockedException(string message)
        : base(message)
    {
    }

    public string ErrorCode => CommandErrors.EditorCommandBlocked;
}
