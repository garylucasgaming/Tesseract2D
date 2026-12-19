#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Day/night clock for the Survival template. Advances TimeOfDay over a
/// session day, calls RaidDirector.OnNightfall when crossing NightStart,
/// notifies dawn when crossing DayStart, and lerps the scene's
/// AmbientLight2D tint/intensity (warm bright surface day -> cold dark surface
/// night; caves keep a stable cave ambient). HUD reads TimeOfDay/IsNight.
/// </summary>
public class DayNightCycle : ScriptComponent
{
    public float DayLengthSeconds { get; set; } = 120f;
    public float StartTimeOfDay { get; set; } = 0.25f;
    public bool AutoAdvance { get; set; } = true;
    public float NightStart { get; set; } = 0.75f;
    public float DayStart { get; set; } = 0.05f;

    public float TimeOfDay { get; private set; }
    public int DayNumber { get; private set; } = 1;
    public int NightfallCount { get; private set; }
    public bool IsNight => TimeOfDay >= NightStart || TimeOfDay < DayStart;
    public string LastMessage { get; private set; } = string.Empty;

    private float FrameDt => DeltaTime;
    private bool _started;
    private bool _wasNight;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        if(_started)
            return;
        _started = true;
        TimeOfDay = Math.Clamp(StartTimeOfDay, 0f, 0.9999f);
        _wasNight = IsNight;
        RefreshAmbient();
    }

    private void EnsureStarted()
    {
        if(!_started)
            Start();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureStarted();

        // Professional shell (plan doc 35 §8): the day/night clock freezes
        // while the pause overlay owns gameplay.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        if(AutoAdvance)
            AdvanceTime(FrameDt);
        else
            RefreshAmbient();
    }

    public void AdvanceTime(float seconds)
    {
        EnsureStarted();
        if(seconds <= 0f || DayLengthSeconds <= 0f)
            return;

        TimeOfDay += seconds / DayLengthSeconds;
        while(TimeOfDay >= 1f)
        {
            TimeOfDay -= 1f;
            DayNumber++;
        }
        EvaluateTransitions();
        RefreshAmbient();
    }

    /// <summary>Sets the normalized clock (0..1). Fires nightfall/dawn transitions by default.</summary>
    public void SetTimeOfDay(float normalized, bool fireTransitions = true)
    {
        EnsureStarted();
        normalized %= 1f;
        if(normalized < 0f)
            normalized += 1f;
        TimeOfDay = normalized;
        if(fireTransitions)
            EvaluateTransitions();
        else
            _wasNight = IsNight;
        RefreshAmbient();
    }

    private void EvaluateTransitions()
    {
        var night = IsNight;
        if(night == _wasNight)
            return;

        _wasNight = night;
        var scene = gameObject?.ContextScene;
        if(night)
        {
            NightfallCount++;
            LastMessage = "Nightfall";
            SurvivalRuntimeUtil.FindComponent<RaidDirector>(scene)?.OnNightfall();
        }
        else
        {
            LastMessage = "Dawn";
            SurvivalRuntimeUtil.FindComponent<RaidDirector>(scene)?.NotifyDawn();
        }
    }

    public void RefreshAmbient()
    {
        var scene = gameObject?.ContextScene;
        var ambient = SurvivalRuntimeUtil.FindComponent<AmbientLight2D>(scene);
        if(ambient == null)
            return;

        var viewZ = SurvivalRuntimeUtil.GetViewZ(scene);
        if(SurvivalWorldSource.IsMagmaLayer(viewZ))
        {
            ambient.Color = new Vector3(0.46f, 0.20f, 0.12f);
            ambient.Intensity = 0.65f;
            return;
        }
        if(SurvivalWorldSource.IsCavernLayer(viewZ))
        {
            ambient.Color = new Vector3(0.18f, 0.17f, 0.26f);
            ambient.Intensity = 0.55f;
            return;
        }

        var daylight = ComputeSurfaceDaylight(TimeOfDay);
        var night = new Vector3(0.12f, 0.16f, 0.34f);
        var day = new Vector3(0.94f, 0.90f, 0.80f);
        ambient.Color = Vector3.Lerp(night, day, daylight);
        ambient.Intensity = MathHelper.Lerp(0.35f, 1.0f, daylight);
    }

    private float ComputeSurfaceDaylight(float t)
    {
        // Smooth ramp over 0.06 of the day around dawn/dusk; full day in between.
        const float ramp = 0.06f;
        if(t >= DayStart + ramp && t <= NightStart - ramp)
            return 1f;
        if(t >= NightStart || t < DayStart)
            return 0f;
        if(t < DayStart + ramp)
            return MathHelper.SmoothStep(0f, 1f, (t - DayStart) / ramp);
        return 1f - MathHelper.SmoothStep(0f, 1f, (t - (NightStart - ramp)) / ramp);
    }

    public string GetClockText()
    {
        var totalMinutes = (int)MathF.Floor(TimeOfDay * 24f * 60f);
        var hours = (totalMinutes / 60) % 24;
        var minutes = totalMinutes % 60;
        var phase = IsNight ? "NIGHT" : "DAY";
        return $"Day {DayNumber} {hours:00}:{minutes:00} {phase}";
    }
}
