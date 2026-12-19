#nullable enable
using Engine.Core.ECS;
using Engine.Core.Runtime;

/// <summary>
/// Click target attached to each runtime professional-shell button (plan doc
/// 35 §8: pause/options/controls/quit). The button's UIElementComponent.Clicked
/// GameEvent invokes the parameterless <see cref="Click"/> method, which
/// forwards the button's shell action id to the scene's <see cref="SurvivalHud"/>
/// — the same forwarding pattern as <see cref="RecipeButtonComponent"/>.
/// </summary>
public class ShellButtonComponent : GameComponent
{
    /// <summary>Shell action id, e.g. "resume", "options", "master-up", "rebind-interact".</summary>
    public string Action { get; set; } = string.Empty;

    public void Click()
    {
        SurvivalRuntimeUtil.FindComponent<SurvivalHud>(gameObject?.ContextScene)?.ShellMenuAction(Action);
    }
}
