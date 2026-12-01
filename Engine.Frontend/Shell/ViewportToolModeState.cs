using Editor.Backend.Viewport;

namespace Engine.Frontend.Shell;

/// <summary>
/// Native mirror of the authoritative backend viewport tool mode. It is updated by
/// <see cref="ViewportToolModeBridge"/> from <c>ViewportModeChanged</c> events.
/// </summary>
public sealed class ViewportToolModeState
{
    private readonly object _gate = new();
    private string _mode = ViewportToolModes.Translate;

    public static ViewportToolModeState Shared { get; } = new();

    public string Mode
    {
        get
        {
            lock (_gate)
                return _mode;
        }
    }

    public void Update(ViewportModeDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (!ViewportToolModes.ValidModes.Contains(dto.Mode, StringComparer.Ordinal))
            return;

        lock (_gate)
            _mode = dto.Mode;
    }
}
