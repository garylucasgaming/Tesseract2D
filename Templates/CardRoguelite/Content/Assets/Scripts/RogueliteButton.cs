#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Attached to every authored button; its serialized <see cref="Action"/> is
/// routed to the scene's <see cref="CardRogueliteGame"/>. Clicked GameEvents in
/// the scene YAML target <see cref="OnClicked"/> on this component.
/// Visual hover/press/disabled presentation is the built-in
/// <see cref="ButtonComponent"/> state machine (doc 35 sec.3.1): the script only
/// seeds the hover tint once at start and routes clicks.
/// </summary>
public class RogueliteButton : ScriptComponent
{
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Hover brighten multiplier handed to the built-in button state machine.
    /// HoverColor is a 0-1 RGB multiplier over the sprite's live base tint (the
    /// controller-assigned map-node tint), so the button brightens around
    /// whatever tint the controller assigned, without the script touching
    /// SpriteComponent.Colour per frame anymore.
    /// </summary>
    private const float HoverBrighten = 1.18f;

    [HideInInspector]
    public CardRogueliteGame? Controller { get; set; }

    public override void Start()
    {
        IsActive = true;
        Controller ??= gameObject?.ContextScene?.Entities.FindByName("Game")?.GetComponent<CardRogueliteGame>();

        // Seed the built-in button's hover feedback once; the input system
        // applies (and un-applies) it per frame from here.
        var ui = gameObject?.GetComponent<ButtonComponent>();
        if (ui != null && ui.HoverColor == Vector3.Zero)
            ui.HoverColor = new Vector3(HoverBrighten);
    }

    public void OnClicked()
    {
        Controller ??= gameObject?.ContextScene?.Entities.FindByName("Game")?.GetComponent<CardRogueliteGame>();
        RogueliteUi.PlaySfx(gameObject?.ContextScene, "SfxClick");
        Controller?.OnUiAction(Action);
    }
}
