using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Xunit;

namespace Engine.Tests;

public sealed class Camera2DTests
{
    [Fact]
    public void ScreenToWorldRoundTripsThroughWorldToScreen()
    {
        var camera = new Camera2D { Position = new Vector2(320, 240), Zoom = 2f };
        var viewport = new Viewport(0, 0, 800, 600);
        var world = new Vector2(123.5f, -45.25f);

        var screen = camera.WorldToScreen(world, viewport);
        var roundTrip = camera.ScreenToWorld(screen, viewport);

        Assert.Equal(world.X, roundTrip.X, 2);
        Assert.Equal(world.Y, roundTrip.Y, 2);
    }

    [Fact]
    public void ScreenToWorldAccountsForTheViewportOrigin()
    {
        // Letterbox: game area starts 100 px right and 50 px down in device pixels.
        var camera = new Camera2D { Position = new Vector2(0, 0), Zoom = 1f };
        var viewport = new Viewport(100, 50, 600, 500);

        // The game-area center in device pixels must map to the camera position.
        var world = camera.ScreenToWorld(new Vector2(100 + 300, 50 + 250), viewport);

        Assert.Equal(0f, world.X, 2);
        Assert.Equal(0f, world.Y, 2);
    }

    [Fact]
    public void WorldToScreenIncludesTheViewportOrigin()
    {
        var camera = new Camera2D { Position = new Vector2(0, 0), Zoom = 1f };
        var viewport = new Viewport(100, 50, 600, 500);

        var screen = camera.WorldToScreen(new Vector2(0, 0), viewport);

        // World origin renders at the game-area center: device (400, 300).
        Assert.Equal(400f, screen.X, 2);
        Assert.Equal(300f, screen.Y, 2);
    }

    [Fact]
    public void OriginFreeViewportsKeepTheLegacyBehavior()
    {
        var camera = new Camera2D { Position = new Vector2(10, 20), Zoom = 1f };
        var viewport = new Viewport(0, 0, 800, 600);

        var world = camera.ScreenToWorld(new Vector2(410, 320), viewport);

        // screen - center + camera position = (410 - 400 + 10, 320 - 300 + 20).
        Assert.Equal(20f, world.X, 2);
        Assert.Equal(40f, world.Y, 2);
    }
}
