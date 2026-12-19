#nullable enable
using System;

/// <summary>
/// Template-local runtime settings for the Platformer template's professional
/// shell (plan doc 35 §8): overall and music levels. All values are applied
/// through EXISTING engine facilities — the project <c>AudioMixer</c>'s Master
/// bus gain for the overall volume (the engine seeds a default Master bus even
/// when the project authors no mixer asset) and the live
/// <c>AudioComponent.Volume</c> of the authored "Music" ambience entity for the
/// music split. No options framework is introduced and nothing is persisted:
/// values reset to the authored defaults on restart until a host wires them
/// into <c>SessionGlobals.GlobalState</c>.
/// </summary>
public static class PlatformerShellSettings
{
    public const float MinVolume = 0f;
    public const float MaxVolume = 1f;

    /// <summary>Master mixer-bus gain (0..1); 1 = unity gain.</summary>
    public static float MasterVolume { get; private set; } = 1f;

    /// <summary>Authored "Music" ambience component volume (0..1); 1 = authored default.</summary>
    public static float MusicVolume { get; private set; } = 1f;

    /// <summary>Sets the Master bus gain; clamped to [0, 1].</summary>
    public static void SetMasterVolume(float value) =>
        MasterVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the Master bus gain by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustMasterVolume(float delta)
    {
        SetMasterVolume(MasterVolume + delta);
        return MasterVolume;
    }

    /// <summary>Sets the music component volume; clamped to [0, 1].</summary>
    public static void SetMusicVolume(float value) =>
        MusicVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the music component volume by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustMusicVolume(float delta)
    {
        SetMusicVolume(MusicVolume + delta);
        return MusicVolume;
    }
}
