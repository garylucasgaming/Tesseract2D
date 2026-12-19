#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components.UI;

/// <summary>
/// Bridge between a runtime <see cref="UISliderComponent"/> on the Doomlike
/// options shell panel and <see cref="DoomSettings"/> (plan doc 35 §8:
/// sliders for sensitivity/FOV/volume using the landed focus-aware slider
/// widget). The slider's <c>ValueChanged</c> GameEvent invokes the
/// parameterless <see cref="ApplyValue"/>, which reads the slider's current
/// value and pushes the matching setting through its existing setters (FOV
/// applies live via <see cref="DoomPlayer.ApplyLiveSettings"/>, sensitivity
/// via the look math, volumes via the project mixer bus gains).
/// </summary>
public class DoomShellSliderComponent : GameComponent
{
    /// <summary>Setting id: "fov", "sensitivity", "sfx" or "music".</summary>
    public string Setting { get; set; } = string.Empty;

    public void ApplyValue()
    {
        var slider = gameObject?.GetComponent<UISliderComponent>();
        if (slider == null || string.IsNullOrWhiteSpace(Setting))
            return;

        switch (Setting)
        {
            case "fov":
                DoomSettings.SetFovDegrees(slider.Value);
                break;
            case "sensitivity":
                DoomSettings.SetMouseSensitivityMultiplier(slider.Value / 100f);
                break;
            case "sfx":
                DoomSettings.SetSfxVolume(slider.Value / 100f);
                break;
            case "music":
                DoomSettings.SetMusicVolume(slider.Value / 100f);
                break;
        }

        var scene = gameObject?.ContextScene;
        DoomRuntimeUtil.ApplyAudioBusSettings(scene);
        DoomRuntimeUtil.FindComponent<DoomHud>(scene)?.RefreshShellLabels();
    }
}
