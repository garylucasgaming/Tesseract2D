#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Logical layer + position of an entity in the Survival multi-z world.
/// <see cref="Z"/> is the entity's real layer (independent of the viewed
/// slice stack); <see cref="LogicalPosition"/> is its position in the shared
/// base cell space (all slices align before display offsets). The transform's
/// WorldPosition is the displayed position (logical + the stack slot's origin),
/// reconciled by <see cref="ZLevelController"/> whenever the viewed z changes.
/// </summary>
public class ZLevelComponent : GameComponent
{
    public int Z;

    public Vector2 LogicalPosition;

    public bool IsVisible = true;
}
