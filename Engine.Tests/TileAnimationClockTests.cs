using Engine.Core.Gameplay;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 5 animated tiles: the pure global-clock frame math that
/// TileMapRenderSystem uses to swap source rects (all instances of an animated
/// sheet tile read the same frame, so water animates in sync everywhere).
/// </summary>
public class TileAnimationClockTests
{
    private static TileAnimation Animation(float fps, bool loop, params int[] frames) => new()
    {
        SheetTileIndex = frames[0],
        Frames = new List<int>(frames),
        Fps = fps,
        Loop = loop,
    };

    [Fact]
    public void EmptyOrMissingAnimationYieldsNoFrame()
    {
        Assert.Equal(-1, TileAnimationClock.FrameForTime(null, 0f));
        Assert.Equal(-1, TileAnimationClock.FrameForTime(new TileAnimation(), 10f));
    }

    [Fact]
    public void NonPositiveFpsFreezesOnTheFirstFrame()
    {
        var frozen = Animation(0f, loop: true, 5, 6, 7);
        Assert.Equal(0, TileAnimationClock.FrameForTime(frozen, 0f));
        Assert.Equal(0, TileAnimationClock.FrameForTime(frozen, 60f));
        Assert.Equal(5, TileAnimationClock.DisplayTileIndex(null, 5, 3f));
    }

    [Fact]
    public void LoopingAnimationWrapsAtFpsBoundaries()
    {
        // 3 frames at 4 fps: each frame lasts 0.25 s.
        var looping = Animation(4f, loop: true, 10, 11, 12);
        Assert.Equal(0, TileAnimationClock.FrameForTime(looping, 0f));
        Assert.Equal(1, TileAnimationClock.FrameForTime(looping, 0.25f));
        Assert.Equal(2, TileAnimationClock.FrameForTime(looping, 0.5f));
        Assert.Equal(0, TileAnimationClock.FrameForTime(looping, 0.75f));
        Assert.Equal(2, TileAnimationClock.FrameForTime(looping, 10.25f));

        // Frames are sheet tile indices: the displayed tile follows the frame.
        var ruleset = new TileRuleset();
        ruleset.Animations.Add(looping);
        Assert.Equal(10, TileAnimationClock.DisplayTileIndex(ruleset, 10, 0f));
        Assert.Equal(11, TileAnimationClock.DisplayTileIndex(ruleset, 10, 0.25f));
        Assert.Equal(12, TileAnimationClock.DisplayTileIndex(ruleset, 10, 0.5f));
        Assert.Equal(10, TileAnimationClock.DisplayTileIndex(ruleset, 10, 0.75f));
    }

    [Fact]
    public void NonLoopingAnimationClampsToTheLastFrame()
    {
        var stopping = Animation(4f, loop: false, 10, 11, 12);
        Assert.Equal(2, TileAnimationClock.FrameForTime(stopping, 0.5f));
        Assert.Equal(2, TileAnimationClock.FrameForTime(stopping, 0.75f));
        Assert.Equal(2, TileAnimationClock.FrameForTime(stopping, 100f));
    }

    [Fact]
    public void NegativeTimeStaysOnTheRing()
    {
        var looping = Animation(4f, loop: true, 10, 11, 12);
        Assert.Equal(2, TileAnimationClock.FrameForTime(looping, -0.25f));
        Assert.Equal(0, TileAnimationClock.FrameForTime(Animation(4f, loop: false, 10, 11, 12), -5f));
    }

    [Fact]
    public void DisplayTileIndexPassesThroughUnanimatedTiles()
    {
        var ruleset = new TileRuleset();
        ruleset.Animations.Add(new TileAnimation
        {
            SheetTileIndex = 3,
            Frames = new List<int> { 3, 4 },
            Fps = 1f,
        });

        // Tile 3 animates; tile 8 (no animation) passes through unchanged.
        Assert.Equal(4, TileAnimationClock.DisplayTileIndex(ruleset, 3, 1f));
        Assert.Equal(3, TileAnimationClock.DisplayTileIndex(ruleset, 3, 0f));
        Assert.Equal(8, TileAnimationClock.DisplayTileIndex(ruleset, 8, 1f));
        Assert.Equal(8, TileAnimationClock.DisplayTileIndex(null, 8, 1f));
    }
}
