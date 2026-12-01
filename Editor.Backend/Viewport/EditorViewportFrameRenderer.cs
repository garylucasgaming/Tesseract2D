using System.Threading;
using Engine.Core.ECS;
using Engine.Core.Runtime;

namespace Editor.Backend.Viewport;

/// <summary>
/// Long-lived renderer bridge owned by the backend. The frontend registers a
/// render handler once; host replacement calls <see cref="Shutdown"/> on the
/// old host but must not clear that handler.
/// </summary>
public sealed class EditorViewportFrameRenderer : IFrameRenderer
{
    private Action<GameScene, SessionGlobals>? _handler;

    public void SetHandler(Action<GameScene, SessionGlobals>? handler)
    {
        Volatile.Write(ref _handler, handler);
    }

    public void Initialize(SessionGlobals session)
    {
    }

    public void Render(GameScene scene, SessionGlobals session)
    {
        Volatile.Read(ref _handler)?.Invoke(scene, session);
    }

    public void Shutdown()
    {
    }
}
