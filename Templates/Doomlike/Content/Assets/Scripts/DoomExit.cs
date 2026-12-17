#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Exit switch billboard. Activates only when every living DoomEnemy in the
/// scene has been destroyed; otherwise reports how many demons remain.
/// </summary>
public class DoomExit : ScriptComponent
{
    public bool IsActivated => _isActivated;
    public string LastDeniedReason => _lastDeniedReason;

    private bool _isActivated;
    private string _lastDeniedReason = string.Empty;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
    }

    public bool TryActivate(DoomPlayer player)
    {
        if (player == null || player.IsDead || player.HasWon)
            return false;

        var scene = player.gameObject?.ContextScene ?? gameObject?.ContextScene;
        int remaining = DoomRuntimeUtil.CountRemainingEnemies(scene);
        if (remaining > 0)
        {
            _lastDeniedReason = "EXIT LOCKED - " + remaining + " DEMONS REMAIN";
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxDenied");
            player.ShowMessage(_lastDeniedReason);
            return false;
        }

        _isActivated = true;
        _lastDeniedReason = string.Empty;
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxExit");
        player.Win();
        return true;
    }
}
