#nullable enable
using Engine.Core.ECS;

/// <summary>
/// Click target attached to each runtime HUD recipe button. The button's
/// UIElementComponent.Clicked GameEvent invokes the parameterless
/// <see cref="Click"/> method, which forwards the row's recipe name to the
/// scene's <see cref="SurvivalHud"/>.
/// </summary>
public class RecipeButtonComponent : GameComponent
{
    public string RecipeName { get; set; } = string.Empty;

    public void Click()
    {
        SurvivalRuntimeUtil.FindComponent<SurvivalHud>(gameObject?.ContextScene)?.CraftRecipeFromUi(RecipeName);
    }
}
