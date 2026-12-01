using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.Runtime;

namespace Editor.Backend.Viewport;

/// <summary>
/// Resolves the active engine frame each time the frontend viewport asks for it.
/// No frame is pumped here; the frontend owns the MonoGame loop.
/// </summary>
public interface IEditorViewportFrameSource
{
    bool TryGetFrame(out EditorViewportFrame frame);

    void SetRenderer(Action<GameScene, SessionGlobals> handler);
}

public sealed class EditorViewportFrameSource : IEditorViewportFrameSource
{
    private readonly EditorSceneSession _session;

    public EditorViewportFrameSource(EditorSceneSession session)
        => _session = session ?? throw new ArgumentNullException(nameof(session));

    public bool TryGetFrame(out EditorViewportFrame frame)
        => _session.TryGetViewportFrame(out frame);

    public void SetRenderer(Action<GameScene, SessionGlobals> handler)
        => _session.SetViewportRenderer(handler);
}
