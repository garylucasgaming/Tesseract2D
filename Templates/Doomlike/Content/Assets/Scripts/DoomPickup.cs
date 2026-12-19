#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Health or ammo pickup billboard. Collected only when the player is alive,
/// has not won and can actually benefit from the pickup; plays a spatial
/// one-shot at the pickup position and keeps the template's pickup cache in
/// sync when it destroys itself.
///
/// Trigger adoption (plan doc 35 §4.4): collection is driven by an engine
/// <see cref="TriggerVolumeComponent"/> (filtered enter/stay events against
/// the player's transform point) instead of a per-frame distance poll. The
/// volume is intentionally NOT <c>OneShot</c>: this pickup is consumed only
/// when the player can benefit, so the volume keeps offering while the player
/// stands inside; the entity destroy on collection makes every pickup fire
/// exactly once (the trigger system's deferred pass keeps handler destroys
/// safe).
/// </summary>
public class DoomPickup : ScriptComponent
{
    public string Kind = "Health";
    public int Amount = 25;

    public string PickupKind => Kind;
    public bool IsCollected => _collected;

    /// <summary>Volume extents match the old pickup radius (28px circle → 56px point-vs-box test).</summary>
    private const float TriggerSize = 56f;

    private bool _collected;
    private TriggerVolumeComponent? _volume;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;

        EnsureVolume();
    }

    private void EnsureVolume()
    {
        if (gameObject == null || _volume != null)
            return;

        _volume = gameObject.GetComponent<TriggerVolumeComponent>();
        if (_volume == null)
        {
            _volume = new TriggerVolumeComponent
            {
                Width = TriggerSize,
                Height = TriggerSize,
                FilterComponentType = "DoomPlayer",
                OneShot = false,
            };
            gameObject.AddComponent(_volume);
            _volume.Entered += HandleEntered;
            _volume.Stay += HandleEntered;
        }
    }

    private void HandleEntered(GameObject entered)
    {
        if (_collected)
            return;

        TryCollect(entered.GetComponent<DoomPlayer>());
    }

    private void TryCollect(DoomPlayer? player)
    {
        if (_collected || player == null || player.IsDead || player.HasWon || gameObject == null)
            return;

        var scene = gameObject.ContextScene;
        var pickupTransform = gameObject.GetComponent<TransformComponent>();
        if (pickupTransform == null)
            return;

        string kind = (Kind ?? string.Empty).Trim();
        bool collected = false;
        int amount = Math.Max(0, Amount);

        if (string.Equals(kind, "Health", StringComparison.OrdinalIgnoreCase))
        {
            if (player.Health < player.MaxHealth)
            {
                player.AddHealth(amount);
                DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxPickup", pickupTransform.WorldPosition);
                player.ShowMessage(amount + " HEALTH");
                collected = true;
            }
        }
        else if (string.Equals(kind, "Ammo", StringComparison.OrdinalIgnoreCase))
        {
            if (player.Ammo < player.MaxAmmo)
            {
                player.AddAmmo(amount);
                DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxPickup", pickupTransform.WorldPosition);
                player.ShowMessage(amount + " AMMO");
                collected = true;
            }
        }

        if (!collected)
            return;

        _collected = true;
        DoomRuntimeUtil.MarkPickupsDirty(scene);
        gameObject.Destroy();
    }
}
