#nullable enable
using Engine.Core.ECS;

/// <summary>
/// Click target attached to each runtime HUD building button. The button's
/// UIElementComponent.Clicked GameEvent invokes the parameterless
/// <see cref="Click"/> method, which forwards the building row name to the
/// scene's <see cref="SurvivalHud"/>.
/// </summary>
public class BuildButtonComponent : GameComponent
{
    public string BuildingName { get; set; } = string.Empty;

    public void Click()
    {
        SurvivalRuntimeUtil.FindComponent<SurvivalHud>(gameObject?.ContextScene)?.BuildFromUi(BuildingName);
    }
}
