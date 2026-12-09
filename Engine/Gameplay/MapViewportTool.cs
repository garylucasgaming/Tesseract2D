namespace Engine.Core.Gameplay;

/// <summary>
/// Phase 3b viewport paint tools. Every tool operates on logical grid cells
/// through the projected picker; the editor backend applies the effect on the
/// edit target. Square/DualGrid/Isometric all use the same logical cell
/// footprint. Lives engine-side next to <see cref="MapGridType"/> because both
/// the editor backend and the frontend viewport consume it.
/// </summary>
public enum MapViewportTool
{
    /// <summary>Paint the selected tile with the brush footprint (size 1–4).</summary>
    Brush = 0,

    /// <summary>Set footprint cells to 0 and clear their per-cell data.</summary>
    Eraser,

    /// <summary>Drag from an anchor cell; on release fill the rectangle with the selected tile.</summary>
    RectangleFill,

    /// <summary>Drag from an anchor cell; on release fill the Bresenham line with the selected tile.</summary>
    Line,

    /// <summary>Click a viewport cell to select the tile stored in it.</summary>
    Eyedropper,
}

/// <summary>Mouse stroke phase of one viewport tool intent.</summary>
public enum MapStrokePhase
{
    /// <summary>Left button pressed: opens a stroke (and the undo journal).</summary>
    Press = 0,

    /// <summary>Button held: continuous painting for footprint tools only.</summary>
    Drag,

    /// <summary>Button released: completes shape tools and commits the undo entry.</summary>
    Release,
}
