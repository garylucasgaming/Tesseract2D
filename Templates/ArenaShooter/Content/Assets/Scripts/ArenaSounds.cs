#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// The template's single gameplay sound map (asset keys for the .wav files
/// under <c>Content/Assets/Audio/</c>; database rows carry no audio fields, so
/// the mapping lives here and the networking phase shares it too).
/// <para>
/// Playback uses Survival's pattern: one scene entity per key with an
/// <see cref="AudioComponent"/> (<c>SoundPath</c> = key), created lazily at
/// runtime and re-triggered via <see cref="AudioComponent.Play"/>. Sources are
/// only created when the built XNB exists (<see cref="ArenaRuntimeUtil.BuiltAssetExists"/>)
/// so an unbuilt project stays silent instead of erroring per event — opening
/// the project in the editor once builds content and sounds come alive.
/// </para>
/// </summary>
internal static class ArenaSounds
{
    // --- Weapon fire (per weapon row) ---
    public const string ShootPistol = "sfx_shoot_pistol";
    public const string ShootShotgun = "sfx_shoot_shotgun";
    public const string ShootSmg = "sfx_shoot_smg";
    public const string Reload = "sfx_reload";

    // --- Damage ---
    public const string HurtPlayer = "sfx_hurt_player";
    public const string HurtEnemy = "sfx_hurt_enemy";

    // --- Explosions / deaths ---
    public const string ExplosionSmall = "sfx_explosion_small";
    public const string ExplosionLarge = "sfx_explosion_large";

    // --- Rewards / flow ---
    public const string Pickup = "sfx_pickup";
    public const string Score = "sfx_score";
    public const string GameOver = "sfx_game_over";

    // --- UI / feedback ---
    public const string UiSelect = "sfx_ui_select";
    public const string UiError = "sfx_ui_error";

    /// <summary>Fire sound for a weapon row name (unknown rows fall back to pistol).</summary>
    public static string ShootSoundFor(string? weaponRowName)
    {
        switch((weaponRowName ?? string.Empty).Trim())
        {
            case "Shotgun":
                return ShootShotgun;
            case "SMG":
                return ShootSmg;
            default:
                return ShootPistol;
        }
    }

    /// <summary>Death sound for an enemy row (Bombers and Bruisers blow up big).</summary>
    public static string DeathSoundFor(ArenaEnemyDataComponent? row)
    {
        if(row == null)
            return ExplosionSmall;
        if(string.Equals(row.ContactBehavior, "Explode", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(row.DisplayName, "Bruiser", StringComparison.OrdinalIgnoreCase))
            return ExplosionLarge;
        return ExplosionSmall;
    }

    /// <summary>Plays a mapped key once (no-op until content is built).</summary>
    public static void Play(GameScene? scene, string key)
    {
        if(scene == null || string.IsNullOrWhiteSpace(key))
            return;
        if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Audio", key))
            return; // content not built yet; stay quiet (documented gate)

        var entity = ArenaRuntimeUtil.FindEntity(scene, SourceEntityName(key));
        if(entity == null)
            entity = CreateSource(scene, key);
        entity?.GetComponent<AudioComponent>()?.Play();
    }

    private static string SourceEntityName(string key) => "Sfx_" + key;

    private static GameObject? CreateSource(GameScene scene, string key)
    {
        var entity = scene.Spawn(SourceEntityName(key), 0f, 0f, true);
        var audio = entity.AddComponent<AudioComponent>();
        audio.SoundPath = key;
        audio.Volume = 0.5f;
        audio.IsLooping = false;
        audio.PlayOnStart = false;
        audio.SpatialEnabled = false;
        return entity;
    }
}
