using Engine.Core.Utilities;
using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportCameraControllerTests
{
    private sealed class FakeInput(ViewportCameraInputSnapshot snapshot) : IViewportCameraInput
    {
        public int ReadCount { get; private set; }

        public ViewportCameraInputSnapshot Read()
        {
            ReadCount++;
            return snapshot;
        }
    }

    [Fact]
    public void RightDragDividesScreenDeltaByZoom()
    {
        var camera = new Camera2D { Position = new Vector2(100, 100), Zoom = 2f };
        var input = new FakeInput(new(
            RightButtonDown: true,
            MousePosition: new Point(120, 140),
            PreviousMousePosition: new Point(100, 100),
            W: false, A: false, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 1f / 60f, playModeActive: false);

        Assert.Equal(new Vector2(90, 80), camera.Position);
    }

    [Fact]
    public void WasdPanIsNormalizedAndZoomScaled()
    {
        var camera = new Camera2D { Zoom = 2f };
        var input = new FakeInput(new(
            RightButtonDown: false,
            MousePosition: Point.Zero,
            PreviousMousePosition: Point.Zero,
            W: true, A: true, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 0.5f, playModeActive: false);

        var expected = Vector2.Normalize(new Vector2(-1, -1)) * (600f / 2f) * 0.5f;
        Assert.Equal(expected.X, camera.Position.X, 4);
        Assert.Equal(expected.Y, camera.Position.Y, 4);
    }

    [Fact]
    public void ArrowKeysPanWithoutRightButton()
    {
        var camera = new Camera2D { Zoom = 1f };
        var input = new FakeInput(new(
            RightButtonDown: false,
            MousePosition: Point.Zero,
            PreviousMousePosition: Point.Zero,
            W: false, A: false, S: false, D: false,
            Up: false, Down: false, Left: true, ArrowRight: false));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 0.1f, playModeActive: false);

        Assert.True(camera.Position.X < 0f);
    }

    [Fact]
    public void PlayModeSkipsPanningButKeepsPreviousMouse()
    {
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var input = new FakeInput(new(
            RightButtonDown: true,
            MousePosition: new Point(50, 60),
            PreviousMousePosition: new Point(10, 20),
            W: true, A: false, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 0.25f, playModeActive: true);

        Assert.Equal(Vector2.Zero, camera.Position);
        Assert.Equal(1, input.ReadCount);
    }

    [Fact]
    public void ScrollUpZoomsInByTenPercentPerNotch()
    {
        var camera = new Camera2D { Zoom = 1f };
        var input = new FakeInput(new(
            RightButtonDown: false,
            MousePosition: Point.Zero,
            PreviousMousePosition: Point.Zero,
            W: false, A: false, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false,
            ScrollWheelDelta: 120));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 1f / 60f, playModeActive: false);

        Assert.Equal(1.1f, camera.Zoom, 4);
    }

    [Fact]
    public void ScrollDownClampsZoomAtTheCameraMinimum()
    {
        var camera = new Camera2D { Zoom = 0.11f };
        var input = new FakeInput(new(
            RightButtonDown: false,
            MousePosition: Point.Zero,
            PreviousMousePosition: Point.Zero,
            W: false, A: false, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false,
            ScrollWheelDelta: -240));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 1f / 60f, playModeActive: false);

        Assert.Equal(camera.MinZoom, camera.Zoom);
    }

    [Fact]
    public void MiddleDragPansLikeRightDrag()
    {
        var camera = new Camera2D { Position = new Vector2(100, 100), Zoom = 2f };
        var input = new FakeInput(new(
            RightButtonDown: false,
            MousePosition: new Point(120, 140),
            PreviousMousePosition: new Point(100, 100),
            W: false, A: false, S: false, D: false,
            Up: false, Down: false, Left: false, ArrowRight: false,
            MiddleButtonDown: true));
        var controller = new ViewportCameraController(input);

        controller.Update(camera, 1f / 60f, playModeActive: false);

        Assert.Equal(new Vector2(90, 80), camera.Position);
    }
}
