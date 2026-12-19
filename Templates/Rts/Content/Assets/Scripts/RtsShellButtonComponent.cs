#nullable enable
using Engine.Core.ECS;

/// <summary>
/// Click target attached to each runtime professional-shell button (plan doc
/// 35 §8: pause/options/controls/quit). The button's UIElementComponent.Clicked
/// GameEvent invokes the parameterless <see cref="Click"/> method, which
/// forwards the button's shell action id to the scene's <see cref="RtsHud"/>.
/// </summary>
public class RtsShellButtonComponent : GameComponent
{
    /// <summary>Shell action id, e.g. "resume", "options", "master-up", "rebind-stop".</summary>
    public string Action { get; set; } = string.Empty;

    public void Click()
    {
        RtsRuntimeUtil.FindComponent<RtsHud>(gameObject?.ContextScene)?.ShellAction(Action);
    }
}
