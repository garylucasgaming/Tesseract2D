namespace Engine.Core.Gameplay;

/// <summary>
/// Pure Phase 5 frame math for tile animations: a global animation clock (one
/// total-time accumulator shared by every rendered map) drives which frame of
/// a <see cref="TileAnimation"/> is visible. No state, no map, no editor types
/// — all instances of an animated sheet tile read the same frame index from
/// the same total time, so every water tile animates in sync with zero
/// per-cell state and zero extra grid memory.
/// </summary>
public static class TileAnimationClock
{
    /// <summary>
    /// The index into <see cref="TileAnimation.Frames"/> visible at
    /// <paramref name="totalTime"/> seconds, or -1 when the animation has no
    /// frames. Looping animations wrap; non-looping ones clamp to the last
    /// frame (mirrors AnimationComponent). A non-positive fps freezes the
    /// animation on its first frame.
    /// </summary>
    public static int FrameForTime(TileAnimation animation, float totalTime)
    {
        if (animation == null || animation.Frames.Count == 0)
            return -1;

        if (animation.Fps <= 0f)
            return 0;

        var frame = (int)(totalTime * animation.Fps);
        if (animation.Loop)
        {
            return PositiveMod(frame, animation.Frames.Count);
        }

        return frame < 0 ? 0 : Math.Min(frame, animation.Frames.Count - 1);
    }

    /// <summary>
    /// The sheet tile index an animated base tile should DISPLAY at
    /// <paramref name="totalTime"/>: the animation's frame-th entry. Returns
    /// <paramref name="sheetTileIndex"/> unchanged when no animation covers
    /// it (or the animation lookup fails), so callers can remap every
    /// resolution path through this one function.
    /// </summary>
    public static int DisplayTileIndex(TileRuleset? ruleset, int sheetTileIndex, float totalTime)
    {
        var animation = ruleset?.FindAnimation(sheetTileIndex);
        if (animation == null)
            return sheetTileIndex;

        var frame = FrameForTime(animation, totalTime);
        return frame >= 0 ? animation.Frames[frame] : sheetTileIndex;
    }

    /// <summary>Modulus that keeps negative quotients on the positive ring.</summary>
    private static int PositiveMod(int value, int count)
    {
        var result = value % count;
        return result < 0 ? result + count : result;
    }
}
