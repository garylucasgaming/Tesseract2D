#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Exit switch billboard. Activates only when every living DoomEnemy in the
/// scene has been destroyed; otherwise reports how many demons remain.
///
/// Trigger adoption (plan doc 35 §4.4): player presence is reported by an
/// engine <see cref="TriggerVolumeComponent"/> (filtered enter/exit events)
/// instead of the per-frame distance scan in DoomPlayer; the volume is not
/// OneShot because the player may leave and re-approach, and the exit itself
/// is consumed by the Interact press, not by entering. <see cref="IsPlayerInRange"/>
/// is what DoomPlayer reads to pick the nearest in-range exit for the prompt.
/// </summary>
public class DoomExit : ScriptComponent
{
    /// <summary>Prompt radius; mirrors the range the old distance scan used.</summary>
    private const float TriggerRange = 64f;

    public bool IsActivated => _isActivated;
    public string LastDeniedReason => _lastDeniedReason;

    /// <summary>True while the player's transform point is inside this exit's trigger volume.</summary>
    public bool IsPlayerInRange => _playerInRange;

    private bool _isActivated;
    private string _lastDeniedReason = string.Empty;
    private bool _playerInRange;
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
                Width = TriggerRange * 2f,
                Height = TriggerRange * 2f,
                FilterComponentType = "DoomPlayer",
                OneShot = false,
            };
            gameObject.AddComponent(_volume);
            _volume.Entered += _ => _playerInRange = true;
            _volume.Exited += _ => _playerInRange = false;
        }
    }

    public bool TryActivate(DoomPlayer player)
    {
        if (player == null || player.IsDead || player.HasWon)
            return false;

        var scene = player.gameObject?.ContextScene ?? gameObject?.ContextScene;
        int remaining = DoomRuntimeUtil.CountRemainingEnemies(scene);
        var exitTransform = gameObject?.GetComponent<TransformComponent>();
        Vector2 exitPos = exitTransform?.WorldPosition ?? Vector2.Zero;
        if (remaining > 0)
        {
            _lastDeniedReason = "EXIT LOCKED - " + remaining + " DEMONS REMAIN";
            DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxDenied", exitPos);
            player.ShowMessage(_lastDeniedReason);
            return false;
        }

        _isActivated = true;
        _lastDeniedReason = string.Empty;
        DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxExit", exitPos);
        player.Win();
        return true;
    }
}
