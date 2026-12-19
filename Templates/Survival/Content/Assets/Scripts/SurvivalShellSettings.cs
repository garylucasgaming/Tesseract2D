#nullable enable
using System;

/// <summary>
/// Template-local runtime settings for the Survival template's professional
/// shell (plan doc 35 §8): overall, music and SFX levels. All values are
/// applied through EXISTING engine facilities — the project
/// <c>AudioMixer</c>'s Master bus gain for the overall volume (when the
/// project authors a mixer asset) and the live <c>AudioComponent.Volume</c> of
/// the MusicWorld ambience and the Sfx* one-shot entities for the music/SFX
/// split, applied as a multiplier over each voice's authored volume. Survival
/// has no authored SFX/Music bus split (every voice routes to Master), so this
/// is the honest adoption of the mixing facility without authoring a new mixer
/// asset. No options framework is introduced and nothing is persisted: values
/// reset to the authored defaults on restart until a host wires them into
/// <c>SessionGlobals.GlobalState</c>.
/// </summary>
public static class SurvivalShellSettings
{
    public const float MinVolume = 0f;
    public const float MaxVolume = 1f;

    /// <summary>Master mixer-bus gain (0..1); 1 = unity gain.</summary>
    public static float MasterVolume { get; private set; } = 1f;

    /// <summary>MusicWorld ambience component volume (0..1); 1 = authored default.</summary>
    public static float MusicVolume { get; private set; } = 1f;

    /// <summary>Sfx* one-shot component volume (0..1); 1 = authored default.</summary>
    public static float SfxVolume { get; private set; } = 1f;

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

    /// <summary>Sets the SFX component volume; clamped to [0, 1].</summary>
    public static void SetSfxVolume(float value) =>
        SfxVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the SFX component volume by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustSfxVolume(float delta)
    {
        SetSfxVolume(SfxVolume + delta);
        return SfxVolume;
    }
}
