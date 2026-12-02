namespace Editor.Backend.Files;

/// <summary>
/// Holds the most recent cross-tool navigation target so a freshly opened
/// Assets webview can consume it on mount (the navigate event fires before the
/// window's React app subscribes). Host-owned instance state with a short
/// lifetime: the target is overwritten by every new navigate request, expires
/// after ~15 seconds so an unconsumed target cannot hijack an unrelated later
/// window open, and can be cleared when the project changes (a pending path
/// was validated against the OLD project root and must not navigate the new
/// one). Consumption clears it; expiry is not an error — it just means
/// nothing navigates.
/// </summary>
public sealed class AssetNavigationTarget
{
    /// <summary>
    /// How long a pending target stays fetchable: comfortably longer than a
    /// tool window's open+mount, short enough that an unconsumed target
    /// cannot hijack a much later, unrelated window open.
    /// </summary>
    public const long ExpiryMilliseconds = 15_000;

    private readonly object _gate = new();
    private string? _pendingPath;
    private long _setTickCount;

    public void Set(string relativePath)
    {
        lock (_gate)
        {
            _pendingPath = relativePath;
            _setTickCount = Environment.TickCount64;
        }
    }

    /// <summary>
    /// Consumes and clears the pending target; returns null when none exists
    /// or the stored target has expired.
    /// </summary>
    public string? TryConsume()
    {
        lock (_gate)
        {
            var pending = _pendingPath;
            _pendingPath = null;
            if (pending is null)
            {
                return null;
            }

            // TickCount64 wraps at ~292 million years — irrelevant in practice;
            // the signed subtraction keeps the age correct even across a wrap.
            var age = Environment.TickCount64 - _setTickCount;
            if (age is < 0 or > ExpiryMilliseconds)
            {
                return null;
            }

            return pending;
        }
    }

    /// <summary>
    /// Drops any pending target without consuming it — used on project
    /// open/switch, since the stored path was canonicalized against the old
    /// project root and must never navigate the new one.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _pendingPath = null;
        }
    }
}
