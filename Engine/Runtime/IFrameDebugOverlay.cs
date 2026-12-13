using Engine.Core.Diagnostics;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Optional <see cref="IFrameRenderer"/> capability: the renderer can draw
    /// the debug overlay (Tool 2). GameHost checks for this after its scene
    /// render pass while <see cref="DebugTool.DebugOverlay"/> is enabled;
    /// renderers without the capability (headless, editor viewport) simply
    /// never show an overlay. The caller passes the frame's snapshot — this
    /// interface only presents, it never collects data.
    /// </summary>
    public interface IFrameDebugOverlay
    {
        void DrawOverlay(DebugOverlaySnapshot snapshot);
    }
}
