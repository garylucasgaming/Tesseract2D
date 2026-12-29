#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Utilities;

/// <summary>
/// Minimal HUD for the ArenaShooter template: current weapon + mag/ammo, HP,
/// wave number, score. Uses the engine UI-canvas pattern copied from
/// Survival's World.scene (a scene-authored HUDCanvas entity with a
/// UICanvasComponent and scene-authored LabelComponent children named
/// WeaponLabel / HpLabel / WaveLabel / ScoreLabel); this script only writes
/// label text. Scene-authored ScriptComponent, throttled to avoid per-frame
/// string churn.
/// <para>Content note: labels use the "Kenney Future" SpriteFont — the built
/// XNBs (and the source TTFs) were copied from Survival and must exist in
/// Content/Bin/Content/Fonts for text to render; without a content build the
/// canvas logs a load error and text is simply not drawn.</para>
/// </summary>
public class HudController : ScriptComponent
{
    public float RefreshInterval { get; set; } = 0.15f;

    private float _refreshTimer;
    private ArenaGameCoordinator? _coordinator;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || !ArenaRuntimeUtil.IsPlaying(scene))
            return;

        _refreshTimer -= DeltaTime;
        if(_refreshTimer > 0f)
            return;
        _refreshTimer = MathF.Max(0.05f, RefreshInterval);

        // Networked HUD: hub-driven state (clients, and the host's loopback
        // client which shares the server scene — identical values either way).
        // Offline play keeps the coordinator path below.
        if(ArenaNetClientHud.IsActive)
        {
            SetLabel(scene, "WeaponLabel", ArenaNetClientHud.WeaponText);
            SetLabel(scene, "HpLabel", ArenaNetClientHud.HpText);
            SetLabel(scene, "WaveLabel", ArenaNetClientHud.WaveText);
            SetLabel(scene, "ScoreLabel", ArenaNetClientHud.ScoreText);
            return;
        }

        _coordinator ??= ArenaRuntimeUtil.FindComponent<ArenaGameCoordinator>(scene);
        var coordinator = _coordinator;
        if(coordinator == null)
            return;

        var player = coordinator.PrimaryPlayer;
        if(player?.Weapon?.CurrentWeapon is { } weapon)
        {
            var weaponSystem = player.Weapon;
            SetLabel(scene, "WeaponLabel", ArenaNetClientHud.FormatWeaponLine(
                weapon.DisplayName,
                weaponSystem.MagazineCount,
                weapon.MagazineSize,
                weaponSystem.AmmoForCurrent,
                weaponSystem.IsReloading,
                weaponSystem.ActiveSlotIndex,
                weaponSystem.BuildOwnedNames(),
                weaponSystem.BuildOwnedMagazines(),
                weaponSystem.BuildOwnedMagazineSizes()));
        }
        else
        {
            SetLabel(scene, "WeaponLabel", "No weapon");
        }

        if(player?.Health is { } health)
            SetLabel(scene, "HpLabel", $"HP  {health.CurrentHp}/{health.MaxHp}");
        else
            SetLabel(scene, "HpLabel", "HP  —");

        var score = coordinator.Score;
        SetLabel(scene, "WaveLabel", score?.PlayerDown == true
            ? "RESPAWNING…"
            : $"Wave {score?.WaveNumber ?? 0}");
        SetLabel(scene, "ScoreLabel", $"Score {score?.Score ?? 0}");
    }

    private static void SetLabel(GameScene? scene, string entityName, string text)
    {
        var label = ArenaRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        if(label != null)
            label.Text = text ?? string.Empty;
    }
}
