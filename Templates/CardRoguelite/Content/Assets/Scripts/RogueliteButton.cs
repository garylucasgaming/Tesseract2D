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
/// </summary>
public class RogueliteButton : ScriptComponent
{
    public string Action { get; set; } = string.Empty;

    [HideInInspector]
    public CardRogueliteGame? Controller { get; set; }

    /// <summary>Per-button tint (0..1, matching the UI canvas colour space); hover brightens around it.</summary>
    [HideInInspector]
    public Vector3 BaseTint { get; set; } = Vector3.One;

    private float _t;

    public override void Start()
    {
        IsActive = true;
        Controller ??= gameObject?.ContextScene?.Entities.FindByName("Game")?.GetComponent<CardRogueliteGame>();
    }

    public void OnClicked()
    {
        Controller ??= gameObject?.ContextScene?.Entities.FindByName("Game")?.GetComponent<CardRogueliteGame>();
        RogueliteUi.PlaySfx(gameObject?.ContextScene, "SfxClick");
        Controller?.OnUiAction(Action);
    }

    public override void Update()
    {
        _t += 1f / 60f;
        var sprite = gameObject?.GetComponent<SpriteComponent>();
        var ui = gameObject?.GetComponent<ButtonComponent>();
        if (sprite == null || ui == null)
            return;

        // Hover feedback: brighten toward white around the controller-assigned
        // base tint (map nodes carry locked/visited/current state tints).
        // UI canvas reads SpriteComponent.Colour in 0..1 space.
        float pulse = ui.isHovered ? 1.18f + 0.03f * (float)System.Math.Sin(_t * 8f) : 1f;
        sprite.Colour = new Vector3(
            System.Math.Min(1f, BaseTint.X * pulse),
            System.Math.Min(1f, BaseTint.Y * pulse),
            System.Math.Min(1f, BaseTint.Z * pulse));
    }
}
