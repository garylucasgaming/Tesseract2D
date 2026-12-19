#nullable enable
using System;

/// <summary>
/// Template-local runtime settings for the Doomlike template (plan doc 35
/// §6.3): mouse-look sensitivity, camera FOV, mixer-bus audio levels and the
/// per-frame pathfinding request budget. All values are applied through
/// EXISTING engine facilities — <c>RaycastViewComponent.FovDegrees</c> for
/// FOV, the project <c>AudioMixer</c> bus gains for audio, the engine
/// <c>KinematicPathfindingSystem.MaxPathRequestsPerFrame</c> FIFO budget for
/// pathfinding and a plain multiplier consumed by <see cref="DoomPlayer"/>
/// for mouse look. No options framework is introduced and nothing is
/// persisted: values reset to the authored defaults on restart until a host
/// wires them into <c>SessionGlobals.GlobalState</c>.
/// </summary>
public static class DoomSettings
{
    public const float MinMouseSensitivityMultiplier = 0.25f;
    public const float MaxMouseSensitivityMultiplier = 3f;
    public const float MinFovDegrees = 60f;
    public const float MaxFovDegrees = 100f;
    public const float MinVolume = 0f;
    public const float MaxVolume = 1f;
    public const int MinPathRequestsPerFrame = 1;
    public const int MaxPathRequestsPerFrame = 16;

    /// <summary>Multiplier over <see cref="DoomPlayer.MouseSensitivity"/>; 1 = authored default.</summary>
    public static float MouseSensitivityMultiplier { get; private set; } = 1f;

    /// <summary>Player raycast-view FOV in degrees; 66 = authored default.</summary>
    public static float FovDegrees { get; private set; } = 66f;

    /// <summary>SFX mixer-bus gain (0..1); 1 = unity gain.</summary>
    public static float SfxVolume { get; private set; } = 1f;

    /// <summary>Music mixer-bus gain (0..1); 1 = unity gain.</summary>
    public static float MusicVolume { get; private set; } = 1f;

    /// <summary>
    /// Maximum A* path builds the engine's kinematic pathfinding system
    /// processes per frame (FIFO remainder carries to the next frame —
    /// rest deferred). Default 4 keeps a full six-enemy aggro wave under
    /// the engine default of 8 while capping per-frame spikes.
    /// </summary>
    public static int PathRequestsPerFrame { get; private set; } = 4;

    /// <summary>Sets the mouse-look multiplier; clamped to [0.25, 3].</summary>
    public static void SetMouseSensitivityMultiplier(float value) =>
        MouseSensitivityMultiplier = Math.Clamp(value, MinMouseSensitivityMultiplier, MaxMouseSensitivityMultiplier);

    /// <summary>Nudges the mouse-look multiplier by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustMouseSensitivityMultiplier(float delta)
    {
        SetMouseSensitivityMultiplier(MouseSensitivityMultiplier + delta);
        return MouseSensitivityMultiplier;
    }

    /// <summary>Sets the player FOV in degrees; clamped to [60, 100].</summary>
    public static void SetFovDegrees(float value) =>
        FovDegrees = Math.Clamp(value, MinFovDegrees, MaxFovDegrees);

    /// <summary>Nudges the FOV by <paramref name="delta"/> degrees; returns the clamped value.</summary>
    public static float AdjustFovDegrees(float delta)
    {
        SetFovDegrees(FovDegrees + delta);
        return FovDegrees;
    }

    /// <summary>Sets the SFX bus gain; clamped to [0, 1].</summary>
    public static void SetSfxVolume(float value) =>
        SfxVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the SFX bus gain by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustSfxVolume(float delta)
    {
        SetSfxVolume(SfxVolume + delta);
        return SfxVolume;
    }

    /// <summary>Sets the Music bus gain; clamped to [0, 1].</summary>
    public static void SetMusicVolume(float value) =>
        MusicVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the Music bus gain by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustMusicVolume(float delta)
    {
        SetMusicVolume(MusicVolume + delta);
        return MusicVolume;
    }

    /// <summary>Sets the per-frame pathfinding request budget; clamped to [1, 16].</summary>
    public static void SetPathRequestsPerFrame(int value) =>
        PathRequestsPerFrame = Math.Clamp(value, MinPathRequestsPerFrame, MaxPathRequestsPerFrame);
}
