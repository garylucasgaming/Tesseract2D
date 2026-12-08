using System.Drawing;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class EditorShellControllerTests
{
    private static string Slot(int x = 100, int y = 200, int width = 300, int height = 400)
        => $$"""{"type":"viewport-slot","x":{{x}},"y":{{y}},"width":{{width}},"height":{{height}}}""";

    [Fact]
    public void MessagesBeforeActivationAreIgnored()
    {
        var starts = 0;
        var placements = new List<ViewportPlacement>();
        var controller = CreateController(() => starts++, placements.Add, () => { });

        Assert.False(controller.TryHandleViewportSlot(Slot()));
        Assert.Equal(0, starts);
        Assert.Empty(placements);
    }

    [Fact]
    public void ActivationAloneDoesNotStartViewport()
    {
        var starts = 0;
        var controller = CreateController(() => starts++, _ => { }, () => { });

        controller.Activate();

        Assert.True(controller.IsActive);
        Assert.Equal(0, starts);
    }

    [Fact]
    public void FirstSlotStartsViewportOnceAndEverySlotAppliesPlacement()
    {
        var starts = 0;
        var placements = new List<ViewportPlacement>();
        var controller = CreateController(() => starts++, placements.Add, () => { });
        controller.Activate();

        Assert.True(controller.TryHandleViewportSlot(Slot(5, 7, 300, 400)));
        Assert.True(controller.TryHandleViewportSlot(Slot(9, 11, 500, 600)));

        Assert.Equal(1, starts);
        Assert.Equal(
            new[]
            {
                new ViewportPlacement(15, 27, 300, 400),
                new ViewportPlacement(19, 31, 500, 600),
            },
            placements);
    }

    [Fact]
    public void InvalidSlotMessageIsNotHandled()
    {
        var starts = 0;
        var placements = new List<ViewportPlacement>();
        var controller = CreateController(() => starts++, placements.Add, () => { });
        controller.Activate();

        Assert.False(controller.TryHandleViewportSlot("""{"type":"viewport-slot","x":-1,"y":0,"width":10,"height":10}"""));
        Assert.False(controller.TryHandleViewportSlot("""{"type":"command","id":"tools.list"}"""));
        Assert.Equal(0, starts);
        Assert.Empty(placements);
    }

    [Fact]
    public void MinimizedSlotDoesNotApplyPlacementUntilRestored()
    {
        var placements = new List<ViewportPlacement>();
        var controller = CreateController(() => { }, placements.Add, () => { });
        controller.Activate();
        controller.SetMinimized(true);

        Assert.True(controller.TryHandleViewportSlot(Slot()));
        Assert.Empty(placements);

        controller.SetMinimized(false);

        Assert.Equal(new[] { new ViewportPlacement(110, 220, 300, 400) }, placements);
    }

    [Fact]
    public void RefreshPlacementReappliesTheLatestSlot()
    {
        var placements = new List<ViewportPlacement>();
        var controller = CreateController(() => { }, placements.Add, () => { });
        controller.Activate();
        controller.TryHandleViewportSlot(Slot(1, 2, 30, 40));

        controller.RefreshPlacement();

        Assert.Equal(2, placements.Count);
        Assert.All(placements, placement => Assert.Equal(new ViewportPlacement(11, 22, 30, 40), placement));
    }

    [Fact]
    public void ClosingBeforeActivationDoesNotInvokeCallback()
    {
        var closes = 0;
        var controller = CreateController(() => { }, _ => { }, () => closes++);

        controller.HandleClosing();

        Assert.Equal(0, closes);
    }

    [Fact]
    public void ClosingAfterActivationInvokesCallbackOnce()
    {
        var closes = 0;
        var controller = CreateController(() => { }, _ => { }, () => closes++);
        controller.Activate();

        controller.HandleClosing();
        controller.HandleClosing();

        Assert.Equal(1, closes);
    }

    private static EditorShellController CreateController(
        Action startViewport,
        Action<ViewportPlacement> applyPlacement,
        Action onClosing,
        Action<bool>? setViewportOccluded = null)
        => new(() => new Point(10, 20), startViewport, applyPlacement, onClosing, setViewportOccluded: setViewportOccluded);

    [Fact]
    public void OcclusionMessagesForwardToTheCoordinatorCallback()
    {
        var occludedStates = new List<bool>();
        var controller = CreateController(() => { }, _ => { }, () => { }, occludedStates.Add);

        Assert.True(controller.TryHandleViewportOcclusion("""{"type":"viewport-occlusion","occluded":true}"""));
        Assert.True(controller.TryHandleViewportOcclusion("""{"type":"viewport-occlusion","occluded":false}"""));

        Assert.Equal(new[] { true, false }, occludedStates);
    }

    [Fact]
    public void InvalidOcclusionMessagesAreNotHandled()
    {
        var occludedStates = new List<bool>();
        var controller = CreateController(() => { }, _ => { }, () => { }, occludedStates.Add);

        Assert.False(controller.TryHandleViewportOcclusion("""{"type":"viewport-slot","x":1,"y":1,"width":1,"height":1}"""));
        Assert.False(controller.TryHandleViewportOcclusion("""{"type":"viewport-occlusion","occluded":"yes"}"""));
        Assert.False(controller.TryHandleViewportOcclusion("""{"type":"viewport-occlusion"}"""));
        Assert.False(controller.TryHandleViewportOcclusion("not json"));

        Assert.Empty(occludedStates);
    }

    [Fact]
    public void OcclusionWithoutACallbackIsStillHandled()
    {
        var controller = CreateController(() => { }, _ => { }, () => { });

        Assert.True(controller.TryHandleViewportOcclusion("""{"type":"viewport-occlusion","occluded":true}"""));
    }
}
