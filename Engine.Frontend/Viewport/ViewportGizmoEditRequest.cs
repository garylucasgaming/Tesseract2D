namespace Engine.Frontend.Viewport;

/// <summary>
/// One gizmo drag edit expressed as final absolute boundary values for the backend
/// transform commands.
/// </summary>
public sealed record ViewportGizmoEditRequest(string CommandId, string EntityId, float X, float Y);
