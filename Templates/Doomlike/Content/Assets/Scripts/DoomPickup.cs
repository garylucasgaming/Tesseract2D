#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Health or ammo pickup billboard. Collected only when the player is alive,
/// has not won and can actually benefit from the pickup.
/// </summary>
public class DoomPickup : ScriptComponent
{
    public string Kind = "Health";
    public int Amount = 25;

    public string PickupKind => Kind;
    public bool IsCollected => _collected;

    private const float PickupRadius = 28f;

    private bool _collected;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;

        _collected = false;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        if (_collected || gameObject == null)
            return;

        var player = DoomRuntimeUtil.FindPlayer(scene);
        if (player == null || player.IsDead || player.HasWon)
            return;

        var pickupTransform = gameObject.GetComponent<TransformComponent>();
        var playerTransform = player.gameObject?.GetComponent<TransformComponent>();
        if (pickupTransform == null || playerTransform == null)
            return;

        float radiusSq = PickupRadius * PickupRadius;
        if (Vector2.DistanceSquared(pickupTransform.WorldPosition, playerTransform.WorldPosition) > radiusSq)
            return;

        string kind = (Kind ?? string.Empty).Trim();
        bool collected = false;

        if (string.Equals(kind, "Health", StringComparison.OrdinalIgnoreCase))
        {
            if (player.Health < player.MaxHealth)
            {
                int amount = Math.Max(0, Amount);
                player.AddHealth(amount);
                DoomRuntimeUtil.PlayNamedSfx(scene, "SfxPickup");
                player.ShowMessage(amount + " HEALTH");
                collected = true;
            }
        }
        else if (string.Equals(kind, "Ammo", StringComparison.OrdinalIgnoreCase))
        {
            if (player.Ammo < player.MaxAmmo)
            {
                int amount = Math.Max(0, Amount);
                player.AddAmmo(amount);
                DoomRuntimeUtil.PlayNamedSfx(scene, "SfxPickup");
                player.ShowMessage(amount + " AMMO");
                collected = true;
            }
        }

        if (!collected)
            return;

        _collected = true;
        gameObject.Destroy();
    }
}
