using Engine.Core.Gameplay;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Thread-safe holder for the tilemap overlay snapshot (written by the paint
/// router from editor events, read by the viewport render thread) plus the
/// painted-cell flash registry. No engine Map or scene object ever reaches the
/// overlay through this class — only picker-payload data.
/// </summary>
public sealed class TilemapOverlayState
{
    /// <summary>How long the last painted cell stays highlighted.</summary>
    public const float FlashDurationSeconds = 0.3f;

    private volatile TilemapOverlaySnapshot _snapshot = TilemapOverlaySnapshot.Empty;
    private readonly object _flashGate = new();
    private (MapCell Cell, double StartedSeconds)? _flash;

    public TilemapOverlaySnapshot Snapshot => _snapshot;

    /// <summary>Swaps in a new snapshot (atomic reference write, latest wins).</summary>
    public void Publish(TilemapOverlaySnapshot snapshot)
        => _snapshot = snapshot ?? TilemapOverlaySnapshot.Empty;

    /// <summary>Records the cell a paint just landed in, for the brief flash highlight.</summary>
    public void NotePaintedCell(int x, int y, double nowSeconds)
    {
        lock (_flashGate)
        {
            _flash = (new MapCell(x, y), nowSeconds);
        }
    }

    /// <summary>
    /// Returns the still-active flash (age &lt; <see cref="FlashDurationSeconds"/>)
    /// and clears it once expired, so the overlay never draws a stale highlight.
    /// </summary>
    public bool TryGetFlash(double nowSeconds, out MapCell cell, out float ageSeconds)
    {
        lock (_flashGate)
        {
            if (_flash is { } flash)
            {
                var age = nowSeconds - flash.StartedSeconds;
                if (age < FlashDurationSeconds)
                {
                    cell = flash.Cell;
                    ageSeconds = (float)age;
                    return true;
                }

                _flash = null;
            }
        }

        cell = default;
        ageSeconds = 0;
        return false;
    }
}
