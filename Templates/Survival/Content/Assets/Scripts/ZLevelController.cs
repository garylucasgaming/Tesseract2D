#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// View-stack coordinator for the Survival template. The world has 8 logical
/// z levels (z0 deepest magma .. z7 surface); the scene owns five stacked
/// display tilemaps (slot 0 = top/current viewed slice, slots 1..4 = the four
/// z levels below). Changing the viewed z with <c>,</c> / <c>.</c> only moves
/// the view/camera stack: it never moves or changes the player's real z. The
/// player and entities update their real z by walking through slope cells via
/// point-and-click pathfinding (<see cref="ClickMoveController"/>).
/// </summary>
public class ZLevelController : ScriptComponent
{
    public const int DefaultDisplaySlotCount = 5;
    public const float DefaultStackOffsetX = 5f;
    public const float DefaultStackOffsetY = 6f;

    public float StackOffsetX { get; set; } = DefaultStackOffsetX;
    public float StackOffsetY { get; set; } = DefaultStackOffsetY;

    public int DisplaySlotCount => DefaultDisplaySlotCount;

    /// <summary>The currently viewed z slice at the top of the stack.</summary>
    public int ViewZ { get; private set; } = SurvivalWorldSource.SurfaceZ;

    /// <summary>Legacy alias for the viewed z (never the player's real z).</summary>
    public int ActiveZ => ViewZ;

    public string ActiveMusicKey { get; private set; } = string.Empty;
    public string LastMessage { get; private set; } = string.Empty;

    private bool _started;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        if(_started)
        {
            SyncViewStack();
            return;
        }
        _started = true;
        ViewZ = Math.Clamp(ViewZ, 0, SurvivalWorldSource.LayerCount - 1);
        SyncViewStack();
        StartMusic();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        if(!_started)
            Start();

        // Professional shell (plan doc 35 §8): slice switching is gameplay
        // input, which the pause context disables.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        // Raw comma/period keys are the source of truth (with action fallback
        // for custom rebinds); never let both paths double-step one press.
        if(Input.WasPressed(Keys.OemComma))
            StepViewZ(-1);
        else if(Input.WasPressed("ViewZDown"))
            StepViewZ(-1);
        if(Input.WasPressed(Keys.OemPeriod))
            StepViewZ(1);
        else if(Input.WasPressed("ViewZUp"))
            StepViewZ(1);
    }

    /// <summary>
    /// Moves the viewed slice stack up (+1) or down (-1). Does not touch the
    /// player's logical layer or position; only the display stack follows the
    /// view (music stays continuous).
    /// </summary>
    public bool StepViewZ(int delta)
    {
        if(delta == 0)
            return false;
        var target = Math.Clamp(ViewZ + delta, 0, SurvivalWorldSource.LayerCount - 1);
        if(target == ViewZ)
        {
            LastMessage = $"View z{ViewZ} is at the boundary";
            return false;
        }
        ViewZ = target;
        SyncViewStack();
        LastMessage = $"Viewing z{ViewZ} ({SurvivalWorldSource.BandName(ViewZ)})";
        return true;
    }

    public bool SetViewZ(int z)
    {
        if(z < 0 || z >= SurvivalWorldSource.LayerCount)
        {
            LastMessage = $"Invalid view z{z}";
            return false;
        }
        if(z == ViewZ)
            return true;
        ViewZ = z;
        SyncViewStack();
        LastMessage = $"Viewing z{ViewZ} ({SurvivalWorldSource.BandName(ViewZ)})";
        return true;
    }

    /// <summary>Re-applies the display slice assignments/offsets after world (re)generation.</summary>
    public void RefreshView()
    {
        if(!_started)
        {
            Start();
            return;
        }
        SyncViewStack();
    }

    public IReadOnlyList<Point> GetSlopeColumns()
        => SurvivalRuntimeUtil.GetWorldSource(gameObject?.ContextScene)?.SlopeColumns ?? new List<Point>();

    public bool IsLevelVisible(int z)
    {
        var slot = ViewZ - z;
        return slot >= 0 && slot < DisplaySlotCount;
    }

    private void SyncViewStack()
    {
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        if(scene?.SceneMaps == null || source == null)
            return;

        var count = Math.Min(DisplaySlotCount, scene.SceneMaps.Count);
        for(var d = 0; d < count; d++)
        {
            var map = scene.SceneMaps[d];
            if(map == null)
                continue;
            var z = ViewZ - d;
            map.Origin = new Vector2(d * StackOffsetX, d * StackOffsetY);
            // Deepest slice draws first; top/current view slice draws last.
            map.LayerOrder = DisplaySlotCount - 1 - d;
            map.Tint = Color.White;
            map.Opacity = Math.Max(0.32f, 1f - d * 0.16f);
            map.SetTileSource(source, z);
            map.IsEnabled = z >= 0 && z < SurvivalWorldSource.LayerCount;
        }
        scene.ActiveMapIndex = 0;

        SurvivalRuntimeUtil.RefreshDisplayEntities(scene);
    }

    private void StartMusic()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        // One continuous world loop: the track never changes or restarts as
        // the viewed z slice moves, keeping z-stepping free of audio jarring.
        var audio = SurvivalRuntimeUtil.FindEntity(scene, "MusicWorld")?.GetComponent<AudioComponent>();
        if(audio == null)
            return;
        audio.IsLooping = true;
        ActiveMusicKey = audio.SoundPath;
        audio.Play();
    }
}
