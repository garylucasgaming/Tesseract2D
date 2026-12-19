#nullable enable
using Engine.Core.ECS;

/// <summary>
/// Click target attached to each runtime professional-shell button (plan doc
/// 35 §8: pause/options/controls/quit). The button's UIElementComponent.Clicked
/// GameEvent invokes the parameterless <see cref="Click"/> method, which
/// forwards the button's shell action id to the scene's <see cref="LevelFlow"/>
/// — the same forwarding pattern the other templates' shells use.
/// </summary>
public class PlatformerShellButtonComponent : GameComponent
{
    /// <summary>Shell action id, e.g. "resume", "options", "master-up", "rebind-jump".</summary>
    public string Action { get; set; } = string.Empty;

    public void Click()
    {
        var flow = PlatformerShellUi.FindComponent<LevelFlow>(gameObject?.ContextScene);
        flow?.ShellAction(Action);
    }
}
