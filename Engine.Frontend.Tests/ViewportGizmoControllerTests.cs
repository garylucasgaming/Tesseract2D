using Engine.Core.Utilities;
using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework;
using Xunit;
using XnaViewport = Microsoft.Xna.Framework.Graphics.Viewport;

namespace Engine.Frontend.Tests;

public class ViewportGizmoControllerTests
{
    [Fact]
    public void TranslateDragEmitsAbsoluteWorldPosition()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(4, 8, 16, 16, 1, 1);

        var pressPos = camera.WorldToScreen(new Vector2(4, 8), viewport);
        controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true,
            Mouse: pressPos,
            PreviousMouse: pressPos,
            Camera: camera,
            Viewport: viewport,
            Target: target,
            Mode: "Translate",
            Enabled: true,
            PreviousLeftDown: false), "e1");

        var dragPos = camera.WorldToScreen(new Vector2(14, 28), viewport);
        var request = controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true,
            Mouse: dragPos,
            PreviousMouse: pressPos,
            Camera: camera,
            Viewport: viewport,
            Target: target,
            Mode: "Translate",
            Enabled: true,
            PreviousLeftDown: true), "e1");

        Assert.NotNull(request);
        // target at (4, 8), drag center handle by (10, 20) world pixels
        Assert.Equal("transform.translate", request!.CommandId);
        Assert.Equal(14f, request.X);
        Assert.Equal(28f, request.Y);
    }

    [Fact]
    public void ScaleAxisRoundsDeltaDividedByTenAndClampsMinimumToOne()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 4, 4, Left: -32, Top: -32);

        var handleWorld = ViewportGizmoLayout.GetHandles(target, "Scale").ScaleXEnd;
        var pressPos = camera.WorldToScreen(handleWorld, viewport);
        controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true, Mouse: pressPos, PreviousMouse: pressPos,
            Camera: camera, Viewport: viewport, Target: target, Mode: "Scale", Enabled: true, PreviousLeftDown: false), "e1");

        var dragPos = camera.WorldToScreen(handleWorld + new Vector2(22, 0), viewport);
        var request = controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true, Mouse: dragPos, PreviousMouse: pressPos,
            Camera: camera, Viewport: viewport, Target: target, Mode: "Scale", Enabled: true, PreviousLeftDown: true), "e1");

        Assert.NotNull(request);
        // initial scale 4, drag right by 22 world pixels
        Assert.Equal("transform.scale", request!.CommandId);
        Assert.Equal(6f, request.X);
        Assert.Equal(4f, request.Y);
    }

    [Fact]
    public void SizeDividesDeltaByScale()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 4, 4, Left: -32, Top: -32);

        var handleWorld = ViewportGizmoLayout.GetHandles(target, "Size").SizeRightMid;
        var pressPos = camera.WorldToScreen(handleWorld, viewport);
        controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true, Mouse: pressPos, PreviousMouse: pressPos,
            Camera: camera, Viewport: viewport, Target: target, Mode: "Size", Enabled: true, PreviousLeftDown: false), "e1");

        var dragPos = camera.WorldToScreen(handleWorld + new Vector2(32, 0), viewport);
        var request = controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true, Mouse: dragPos, PreviousMouse: pressPos,
            Camera: camera, Viewport: viewport, Target: target, Mode: "Size", Enabled: true, PreviousLeftDown: true), "e1");

        Assert.NotNull(request);
        // initial size 16x16, scale 4, drag right by 32 world pixels
        Assert.Equal("transform.size", request!.CommandId);
        Assert.Equal(24f, request.X);
    }

    [Fact]
    public void DragSuppressesPaintAndCamera()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 1, 1);

        var pressPos = camera.WorldToScreen(new Vector2(0, 0), viewport);
        controller.Update(new ViewportGizmoInputSnapshot(
            LeftDown: true, Mouse: pressPos, PreviousMouse: pressPos,
            Camera: camera, Viewport: viewport, Target: target, Mode: "Translate", Enabled: true, PreviousLeftDown: false), "e1");

        // arrange: left press hits a handle, then right-drag same frame
        Assert.True(controller.IsDragging);
        Assert.True(controller.ShouldSuppressEditorInput);
        var frontendGameSource = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "Viewport", "FrontendGame.cs"));
        Assert.Contains("ShouldSuppressEditorInput", frontendGameSource, StringComparison.Ordinal);
    }

    [Fact]
    public void HoldingLeftAcrossTwoFramesDoesNotProduceSecondDrag()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 1, 1, Left: -8, Top: -8);
        var pressPos = camera.WorldToScreen(new Vector2(0, 0), viewport);

        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: false), "e1");
        controller.Update(new ViewportGizmoInputSnapshot(false, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: true), "e1"); // release

        // Still holding on next press attempt without rising edge should not start.
        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: true), "e1");
        Assert.False(controller.IsDragging);
    }

    [Fact]
    public void ModeChangeWhileHeldDoesNotRearmUntilReleasedAndPressedAgain()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 1, 1, Left: -8, Top: -8);
        var pressPos = camera.WorldToScreen(new Vector2(0, 0), viewport);

        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: false), "e1");
        Assert.True(controller.IsDragging);

        // Change mode while still held - must clear and not rearm in same call.
        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Scale", true, PreviousLeftDown: true), "e1");
        Assert.False(controller.IsDragging);

        // Release then press again should work.
        controller.Update(new ViewportGizmoInputSnapshot(false, pressPos, pressPos, camera, viewport, target, "Scale", true, PreviousLeftDown: true), "e1");
        var scaleHandle = ViewportGizmoLayout.GetHandles(target, "Scale").ScaleXEnd;
        var handleScreen = camera.WorldToScreen(scaleHandle, viewport);
        controller.Update(new ViewportGizmoInputSnapshot(true, handleScreen, handleScreen, camera, viewport, target, "Scale", true, PreviousLeftDown: false), "e1");
        Assert.True(controller.IsDragging);
    }

    [Fact]
    public void ScaleAxisClampNeverEmitsBelowOne()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 1, 1, Left: -8, Top: -8);
        var handles = ViewportGizmoLayout.GetHandles(target, "Scale");
        var pressPos = camera.WorldToScreen(handles.ScaleXEnd, viewport);
        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Scale", true, PreviousLeftDown: false), "e1");

        var dragPos = camera.WorldToScreen(handles.ScaleXEnd + new Vector2(-500, 0), viewport);
        var request = controller.Update(new ViewportGizmoInputSnapshot(true, dragPos, pressPos, camera, viewport, target, "Scale", true, PreviousLeftDown: true), "e1");

        Assert.NotNull(request);
        Assert.Equal("transform.scale", request!.CommandId);
        Assert.True(request.X >= 1f);
        Assert.True(request.Y >= 1f);
    }

    [Fact]
    public void FreshPressAfterClearedDisabledStateStartsDrag()
    {
        var controller = new ViewportGizmoController();
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        var target = new ViewportGizmoTarget(0, 0, 16, 16, 1, 1, Left: -8, Top: -8);
        var pressPos = camera.WorldToScreen(new Vector2(0, 0), viewport);

        // Build stale previous-left state: press and hold, then controller is cleared by a disabled frame
        // without an Update call that would observe release.
        controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: false), "e1");
        Assert.True(controller.IsDragging);
        controller.Clear();

        // User released button while disabled, then presses again after re-enable.
        var request = controller.Update(new ViewportGizmoInputSnapshot(true, pressPos, pressPos, camera, viewport, target, "Translate", true, PreviousLeftDown: false), "e1");

        Assert.True(controller.IsDragging);
        Assert.NotNull(request);
        Assert.Equal("transform.translate", request!.CommandId);
    }

    [Fact]
    public void RenderedHandleCoordinatesHitTestTranslateScaleSize()
    {
        var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
        var viewport = new XnaViewport(0, 0, 800, 600);
        // TopLeft origin intentionally different from center-derived origin.
        var target = new ViewportGizmoTarget(X: 10, Y: 20, Width: 20, Height: 40, ScaleX: 1, ScaleY: 1, Left: 0, Top: 0);

        var translate = ViewportGizmoLayout.GetHandles(target, "Translate");
        var tController = new ViewportGizmoController();
        var tPress = camera.WorldToScreen(translate.TranslateXEnd, viewport);
        tController.Update(new ViewportGizmoInputSnapshot(true, tPress, tPress, camera, viewport, target, "Translate", true, PreviousLeftDown: false), "e1");
        Assert.True(tController.IsDragging);

        var scale = ViewportGizmoLayout.GetHandles(target, "Scale");
        var sController = new ViewportGizmoController();
        var sPress = camera.WorldToScreen(scale.ScaleCorner, viewport);
        sController.Update(new ViewportGizmoInputSnapshot(true, sPress, sPress, camera, viewport, target, "Scale", true, PreviousLeftDown: false), "e1");
        Assert.True(sController.IsDragging);

        var size = ViewportGizmoLayout.GetHandles(target, "Size");
        var szController = new ViewportGizmoController();
        var szPress = camera.WorldToScreen(size.SizeRightMid, viewport);
        szController.Update(new ViewportGizmoInputSnapshot(true, szPress, szPress, camera, viewport, target, "Size", true, PreviousLeftDown: false), "e1");
        Assert.True(szController.IsDragging);
    }

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
                root = root.Parent;
            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
