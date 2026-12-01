using Engine.Core.Runtime;
using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Frontend.Tests;

public sealed class SessionViewportCameraInputTests
{
    [Fact]
    public void MapsSessionSnapshotToCameraInput()
    {
        var source = new NullInputSource
        {
            MousePosition = new Vector2(12, 34),
            IsRightButtonDown = true,
            KeyboardState = new KeyboardState(Keys.W, Keys.Left),
        };
        var manager = new InputManager(source);
        manager.Update();
        var adapter = new SessionViewportCameraInput(manager);

        var snapshot = adapter.Read();

        Assert.True(snapshot.RightButtonDown);
        Assert.Equal(new Point(12, 34), snapshot.MousePosition);
        Assert.Equal(Point.Zero, snapshot.PreviousMousePosition);
        Assert.True(snapshot.W);
        Assert.True(snapshot.Left);
        Assert.False(snapshot.A);
        Assert.False(snapshot.ArrowRight);
    }

    [Fact]
    public void PreviousMouseComesFromTheEngineSnapshot()
    {
        var source = new NullInputSource { MousePosition = new Vector2(1, 2) };
        var manager = new InputManager(source);
        var adapter = new SessionViewportCameraInput(manager);

        manager.Update();
        source.MousePosition = new Vector2(7, 8);
        manager.Update();

        var snapshot = adapter.Read();
        Assert.Equal(new Point(7, 8), snapshot.MousePosition);
        Assert.Equal(new Point(1, 2), snapshot.PreviousMousePosition);
    }

    [Fact]
    public void MissingSessionReturnsEmptySnapshot()
    {
        var adapter = new SessionViewportCameraInput(() => null);

        var snapshot = adapter.Read();

        Assert.False(snapshot.RightButtonDown);
        Assert.False(snapshot.W);
        Assert.Equal(Point.Zero, snapshot.MousePosition);
    }
}
