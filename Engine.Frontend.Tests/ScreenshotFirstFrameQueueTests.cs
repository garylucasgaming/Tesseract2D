using System.Collections.Concurrent;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Headless coverage for the screenshot waitForFirstFrame queue discipline
/// (<see cref="ShaderPreviewService.TryDrainScreenshotJobs"/>): the harness has
/// no GPU or pumping viewport, so the pure drain logic is asserted directly and
/// the GL readback itself is not exercised.
/// </summary>
public sealed class ScreenshotFirstFrameQueueTests
{
    private static ShaderPreviewService.ScreenshotJob Job(bool waitForFirstFrame = false)
        => new(new TaskCompletionSource<ViewportScreenshotDto>(
            TaskCreationOptions.RunContinuationsAsynchronously), waitForFirstFrame);

    private static ShaderPreviewService.ScreenshotJob ExpiredJob(
        TaskCompletionSource<ViewportScreenshotDto>? completion = null)
        => new(completion ?? new TaskCompletionSource<ViewportScreenshotDto>(
                   TaskCreationOptions.RunContinuationsAsynchronously),
            WaitForFirstFrame: true,
            FirstFrameTimeoutTick: Environment.TickCount64 - 1);

    [Fact]
    public void PlainJobIsReadyImmediatelyRegardlessOfPlayMode()
    {
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob>();
        queue.Enqueue(Job());

        Assert.True(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: false, out var ready));
        Assert.Single(ready!);
        Assert.Empty(held);
    }

    [Fact]
    public void FirstFrameJobWaitsUntilAPlayingFrameIsDrawn()
    {
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob>();
        queue.Enqueue(Job(waitForFirstFrame: true));

        // Editor frames hold the job; nothing is ready to capture.
        Assert.False(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: false, out var ready));
        Assert.Null(ready);
        Assert.Single(held);

        Assert.False(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: false, out ready));
        Assert.Null(ready);
        Assert.Single(held);

        // The first playing frame releases it.
        Assert.True(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: true, out ready));
        Assert.Single(ready!);
        Assert.Empty(held);
    }

    [Fact]
    public void FirstFrameJobWhileAlreadyPlayingCapturesTheNextFrame()
    {
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob>();
        queue.Enqueue(Job(waitForFirstFrame: true));

        Assert.True(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: true, out var ready));
        Assert.Single(ready!);
        Assert.Empty(held);
    }

    [Fact]
    public void ReleasedHeldJobsShareOnePlayingFrameWithLateQueueJobs()
    {
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob>
        {
            Job(waitForFirstFrame: true),
            Job(waitForFirstFrame: true),
        };

        // A job queued by the same playing frame joins the shared capture.
        queue.Enqueue(Job(waitForFirstFrame: true));
        queue.Enqueue(Job());

        Assert.True(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: true, out var ready));
        Assert.Equal(4, ready!.Count);
        Assert.Empty(held);
        Assert.Empty(queue);
    }

    [Fact]
    public void TimedOutHeldJobIsSweptAndDoesNotCompleteLater()
    {
        var completion = new TaskCompletionSource<ViewportScreenshotDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob> { ExpiredJob(completion) };

        // The sweep completes the timed-out caller with the timeout issue and
        // drops the job; nothing is ready to capture.
        Assert.False(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: false, out var ready));
        Assert.Null(ready);
        Assert.Empty(held);

        Assert.True(completion.Task.IsCompleted);
        var dto = completion.Task.Result;
        Assert.Equal(0, dto.Width);
        Assert.Equal(0, dto.Height);
        Assert.Equal("first-frame-timeout", dto.Issue);

        // A later playing frame neither re-captures nor re-completes it.
        Assert.False(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: true, out ready));
        Assert.Null(ready);
        Assert.Equal("first-frame-timeout", completion.Task.Result.Issue);
    }

    [Fact]
    public void UnexpiredHeldJobSurvivesTheSweep()
    {
        var completion = new TaskCompletionSource<ViewportScreenshotDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ConcurrentQueue<ShaderPreviewService.ScreenshotJob>();
        var held = new List<ShaderPreviewService.ScreenshotJob>
        {
            new(completion, true, Environment.TickCount64 + 60_000),
        };

        Assert.False(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: false, out var ready));
        Assert.Null(ready);
        Assert.Single(held);
        Assert.False(completion.Task.IsCompleted, "an unexpired parked job must keep waiting for a playing frame");

        // And it still releases on the first playing frame.
        Assert.True(ShaderPreviewService.TryDrainScreenshotJobs(queue, held, playingFrame: true, out ready));
        Assert.Single(ready!);
        Assert.Empty(held);
    }
}
