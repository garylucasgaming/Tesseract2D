#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;

/// <summary>
/// Presenter for the RTS HUD: resource counter (Kenney Blocks), wave timer,
/// selection panel (icons + HP), context-sensitive command card buttons,
/// placement hint, transient message, controls legend and win/lose overlay.
/// </summary>
public class RtsHud : ScriptComponent
{
    private readonly Dictionary<string, GameObject?> _entities = new();
    private readonly Dictionary<string, float> _baseScaleX = new();
    private readonly Dictionary<string, float> _baseScaleY = new();

    public string CrystalText => GetLabelText("Hud_CrystalCount");
    public string WaveTimerText => GetLabelText("Hud_WaveTimer");
    public string SelectionNameText => GetLabelText("Hud_SelectionName");
    public string EndTitleText => GetLabelText("Hud_EndTitle");
    public bool EndOverlayVisible => IsShown("Hud_EndDim");
    public string LastCommandVisibility { get; private set; } = string.Empty;

    private static readonly Color White = new(238, 244, 252);
    private static readonly Color Gold = new(250, 204, 108);
    private static readonly Color Muted = new(160, 174, 196);
    private static readonly Color Teal = new(110, 228, 214);
    private static readonly Color Good = new(104, 216, 132);
    private static readonly Color Warn = new(244, 194, 84);
    private static readonly Color Bad = new(240, 96, 92);

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        RtsRuntime.EnsureScene(gameObject?.ContextScene);
        Warm();
        HideAllEndOverlay();
        // Hide context buttons until a selection exists.
        foreach (var name in new[] { "Hud_CmdBuild", "Hud_CmdBuildLabel", "Hud_CmdStop", "Hud_CmdStopLabel",
                     "Hud_CmdTrainWorker", "Hud_CmdTrainWorkerLabel", "Hud_CmdTrainSoldier", "Hud_CmdTrainSoldierLabel",
                     "Hud_CmdTrainArcher", "Hud_CmdTrainArcherLabel" })
            Show(name, false);
        foreach (var name in new[] { "Hud_SelectionPanel", "Hud_SelectionHeader", "Hud_SelectionName", "Hud_SelectionHp",
                     "Hud_SelectionHpFill", "Hud_SelectionHpBg", "Hud_SelectionCount", "Hud_SelectionIcon0",
                     "Hud_SelectionIcon1", "Hud_SelectionIcon2", "Hud_SelectionIcon3" })
            Show(name, false);
        Show("Hud_MessagePanel", false);
        Show("Hud_PlacementPanel", false);
        // Keep command-card labels readable with the 3-column train row and
        // hotkey brackets (matches generator-authored TextSize 44).
        foreach (var name in new[] { "Hud_CmdBuildLabel", "Hud_CmdStopLabel", "Hud_CmdTrainWorkerLabel",
                     "Hud_CmdTrainSoldierLabel", "Hud_CmdTrainArcherLabel" })
        {
            var label = LabelOf(name);
            if (label != null) label.TextSize = 44f;
        }
        SetText("Hud_Controls",
            "LMB Select/Drag | Shift Add | R Restart\n" +
            "RMB Move/Harvest/Attack | B Build\n" +
            "1/2/3 Train | S Stop | F1 Flow/A*\n" +
            "F2 Debug Overlay | Q/E Zoom | WASD Pan");
        SetText("Hud_Title", "SKIRMISH");
        SetText("Hud_CrystalTitle", "CRYSTALS");
        SetText("Hud_WaveTitle", "NEXT WAVE");
    }

    private void Warm()
    {
        foreach (var name in Names())
        {
            var entity = RtsRuntimeUtil.FindEntity(gameObject?.ContextScene, name);
            _entities[name] = entity;
            var transform = entity?.GetComponent<TransformComponent>();
            if (transform != null)
            {
                _baseScaleX[name] = transform.ScaleX <= 0.0001f ? 1f : transform.ScaleX;
                _baseScaleY[name] = transform.ScaleY <= 0.0001f ? 1f : transform.ScaleY;
            }
        }
    }

    private static IEnumerable<string> Names()
    {
        yield return "Hud_CrystalCount";
        yield return "Hud_CrystalTitle";
        yield return "Hud_WaveTimer";
        yield return "Hud_WaveTitle";
        yield return "Hud_Title";
        yield return "Hud_MinimapHint";
        yield return "Hud_SelectionPanel";
        yield return "Hud_SelectionHeader";
        yield return "Hud_SelectionName";
        yield return "Hud_SelectionHp";
        yield return "Hud_SelectionHpFill";
        yield return "Hud_SelectionHpBg";
        yield return "Hud_SelectionCount";
        yield return "Hud_SelectionIcon0";
        yield return "Hud_SelectionIcon1";
        yield return "Hud_SelectionIcon2";
        yield return "Hud_SelectionIcon3";
        yield return "Hud_MessagePanel";
        yield return "Hud_Message";
        yield return "Hud_PlacementPanel";
        yield return "Hud_Controls";
        yield return "Hud_LegendTitle";
        yield return "Hud_CommandTitle";
        yield return "Hud_PlacementHint";
        yield return "Hud_EndDim";
        yield return "Hud_EndPanel";
        yield return "Hud_EndTitle";
        yield return "Hud_EndSub";
        yield return "Hud_EndHint";
        yield return "Hud_CmdBuild";
        yield return "Hud_CmdBuildLabel";
        yield return "Hud_CmdStop";
        yield return "Hud_CmdStopLabel";
        yield return "Hud_CmdTrainWorker";
        yield return "Hud_CmdTrainWorkerLabel";
        yield return "Hud_CmdTrainSoldier";
        yield return "Hud_CmdTrainSoldierLabel";
        yield return "Hud_CmdTrainArcher";
        yield return "Hud_CmdTrainArcherLabel";
    }

    private GameObject? Cache(string name)
    {
        if (_entities.TryGetValue(name, out var cached) && cached != null && !cached._isDestroyed)
            return cached;
        var entity = RtsRuntimeUtil.FindEntity(gameObject?.ContextScene, name);
        _entities[name] = entity;
        var transform = entity?.GetComponent<TransformComponent>();
        if (transform != null && !_baseScaleX.ContainsKey(name))
        {
            _baseScaleX[name] = transform.ScaleX <= 0.0001f ? 1f : transform.ScaleX;
            _baseScaleY[name] = transform.ScaleY <= 0.0001f ? 1f : transform.ScaleY;
        }
        return entity;
    }

    private LabelComponent? LabelOf(string name) => Cache(name)?.GetComponent<LabelComponent>();
    private SpriteComponent? SpriteOf(string name) => Cache(name)?.GetComponent<SpriteComponent>();
    private TransformComponent? TransformOf(string name) => Cache(name)?.GetComponent<TransformComponent>();

    private string GetLabelText(string name) => LabelOf(name)?.Text ?? string.Empty;

    private void Show(string name, bool visible)
    {
        var transform = TransformOf(name);
        if (transform == null) return;
        var sx = _baseScaleX.TryGetValue(name, out var x) ? x : 1f;
        var sy = _baseScaleY.TryGetValue(name, out var y) ? y : 1f;
        transform.ScaleX = visible ? sx : 0f;
        transform.ScaleY = visible ? sy : 0f;
        if (!visible)
            transform.X += 0f; // keep authored position; scale 0 is enough for draw
    }

    private bool IsShown(string name)
    {
        var transform = TransformOf(name);
        return transform != null && transform.ScaleX > 0.0001f && transform.ScaleY > 0.0001f;
    }

    private void SetText(string name, string text, Color? color = null)
    {
        var label = LabelOf(name);
        if (label == null) return;
        if (label.Text != text) label.Text = text;
        if (color.HasValue)
        {
            var c = color.Value;
            label.TextColor = new Vector3(c.R / 255f, c.G / 255f, c.B / 255f);
        }
    }

    private void SetSpriteTint(string name, Color color)
    {
        var sprite = SpriteOf(name);
        if (sprite != null)
            sprite.Colour = new Vector3(color.R, color.G, color.B);
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        RtsRuntime.EnsureScene(scene);
        Warm();
        TuneFonts();

        if (RtsRuntime.MessageRemaining > 0f)
            RtsRuntime.MessageRemaining -= FrameDt;

        UpdateTopBar(scene);
        UpdateSelection(scene);
        UpdateCommandCard(scene);
        UpdatePlacement(scene);
        UpdateEndOverlay();
    }

    private const float FrameDt = 1f / 60f;

    private void TuneFonts()
    {
        foreach (var name in Names())
        {
            var label = LabelOf(name);
            if (label == null) continue;
            var isBlocks = !string.IsNullOrEmpty(label.FontAssetPath) &&
                           label.FontAssetPath.IndexOf("Blocks", StringComparison.OrdinalIgnoreCase) >= 0;
            RtsRuntimeUtil.TuneReadableFont(label, isBlocks ? 1f : 1.5f);
        }
    }

    private void UpdateTopBar(GameScene scene)
    {
        SetText("Hud_CrystalCount", RtsRuntime.Crystals.ToString(), Gold);
        SetText("Hud_CrystalTitle", "CRYSTALS", Muted);

        var waves = RtsRuntimeUtil.FindComponent<WaveDirector>(scene);
        if (waves == null || waves.Waves.Count == 0)
        {
            SetText("Hud_WaveTimer", "--", White);
            SetText("Hud_WaveTitle", "NO WAVES", Muted);
        }
        else if (waves.AllWavesSpawned)
        {
            SetText("Hud_WaveTimer", waves.ActiveEnemyCount.ToString(), Bad);
            SetText("Hud_WaveTitle", "FINAL WAVE | ENEMIES", Bad);
        }
        else if (waves.IsSpawningWave || waves.ActiveEnemyCount > 0)
        {
            var waveNo = Math.Clamp(waves.CurrentWaveIndex + 1, 1, waves.Waves.Count);
            SetText("Hud_WaveTimer", waves.ActiveEnemyCount.ToString(), Bad);
            SetText("Hud_WaveTitle", $"WAVE {waveNo}/{waves.Waves.Count} | ENEMIES", Bad);
        }
        else
        {
            var nextNo = Math.Clamp(waves.CurrentWaveIndex + 2, 1, waves.Waves.Count);
            var seconds = Math.Max(0, (int)MathF.Ceiling(waves.NextWaveTimer));
            SetText("Hud_WaveTimer", seconds + "s", Teal);
            SetText("Hud_WaveTitle", $"WAVE {nextNo}/{waves.Waves.Count} INCOMING", Muted);
        }
    }

    private void UpdateSelection(GameScene scene)
    {
        var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene) ?? SelectionManager.Active;
        var selected = selection?.Selected;
        if (selected == null || selected.Count == 0)
        {
            foreach (var name in new[] { "Hud_SelectionPanel", "Hud_SelectionHeader", "Hud_SelectionName",
                         "Hud_SelectionHp", "Hud_SelectionHpFill", "Hud_SelectionHpBg", "Hud_SelectionCount",
                         "Hud_SelectionIcon0", "Hud_SelectionIcon1", "Hud_SelectionIcon2", "Hud_SelectionIcon3" })
                Show(name, false);
            return;
        }

        Show("Hud_SelectionPanel", true);
        Show("Hud_SelectionHeader", true);
        Show("Hud_SelectionName", true);
        Show("Hud_SelectionHp", true);
        Show("Hud_SelectionHpFill", true);
        Show("Hud_SelectionHpBg", true);
        Show("Hud_SelectionCount", true);

        var primary = selected[0];
        string selName; int hp; int maxHp; string sheet = "units"; int slice = 0; float r = 1f, g = 1f, b = 1f;
        var unit = primary?.GetComponent<UnitController>();
        var producer = primary?.GetComponent<Producer>();
        if (unit != null)
        {
            selName = unit.DisplayName; hp = unit.Hp; maxHp = unit.MaxHp;
            sheet = unit.IconSheet; slice = unit.IconsSlice; r = unit.TintR; g = unit.TintG; b = unit.TintB;
        }
        else if (producer != null)
        {
            selName = producer.DisplayName; hp = producer.Hp; maxHp = producer.MaxHp;
            sheet = producer.IconSheet; slice = producer.IconsSlice; r = producer.TintR; g = producer.TintG; b = producer.TintB;
        }
        else
        {
            selName = "Selection"; hp = 0; maxHp = 1;
        }

        SetText("Hud_SelectionName", selected.Count > 1 ? $"{selName}  (+{selected.Count - 1})" : selName, White);
        SetText("Hud_SelectionHp", $"HP {hp}/{maxHp}", hp * 3 < maxHp ? Bad : hp * 2 < maxHp ? Warn : Good);
        SetText("Hud_SelectionCount", $"{selected.Count} selected", Muted);

        var fill = TransformOf("Hud_SelectionHpFill");
        if (fill != null)
        {
            var ratio = maxHp <= 0 ? 0f : Math.Clamp(hp / (float)maxHp, 0f, 1f);
            fill.ScaleX = ratio;
            fill.ScaleY = 1f;
        }
        SetSpriteTint("Hud_SelectionHpFill", hp * 3 < maxHp ? Bad : hp * 2 < maxHp ? Warn : Good);

        for (var i = 0; i < 4; i++)
        {
            var iconName = $"Hud_SelectionIcon{i}";
            if (i >= selected.Count)
            {
                Show(iconName, false);
                continue;
            }
            Show(iconName, true);
            var entity = selected[i];
            var iconSheet = "units"; var iconSlice = 0; var tintR = 1f; var tintG = 1f; var tintB = 1f;
            var u = entity?.GetComponent<UnitController>();
            var p = entity?.GetComponent<Producer>();
            if (u != null)
            {
                iconSheet = u.IconSheet; iconSlice = u.IconsSlice; tintR = u.TintR; tintG = u.TintG; tintB = u.TintB;
            }
            else if (p != null)
            {
                iconSheet = p.IconSheet; iconSlice = p.IconsSlice; tintR = p.TintR; tintG = p.TintG; tintB = p.TintB;
            }
            var sprite = SpriteOf(iconName);
            if (sprite != null)
            {
                if (sprite.SpriteSheetPath != iconSheet) sprite.SpriteSheetPath = iconSheet;
                if (sprite.SliceIndex != iconSlice) sprite.SliceIndex = iconSlice;
                sprite.Colour = RtsRuntimeUtil.ToSpriteColour(tintR, tintG, tintB);
            }
        }
        _ = sheet; _ = slice; _ = r; _ = g; _ = b;
    }

    private void UpdateCommandCard(GameScene scene)
    {
        var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene) ?? SelectionManager.Active;
        var selected = selection?.Selected;
        var hasWorker = false;
        Producer? producer = null;
        var hasAny = selected != null && selected.Count > 0;
        if (selected != null)
        {
            foreach (var entity in selected)
            {
                var unit = entity?.GetComponent<UnitController>();
                if (unit != null && unit.IsPlayer &&
                    string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase))
                    hasWorker = true;
                if (producer == null && entity?.GetComponent<Producer>() is { IsPlayer: true, UnderConstruction: false, IsDestroyed: false } p)
                    producer = p;
            }
        }

        var canWorker = producer != null && producer.CanTrain("Worker");
        var canSoldier = producer != null && producer.CanTrain("Soldier");
        var canArcher = producer != null && producer.CanTrain("Archer");

        var barracksCost = (RtsRuntimeUtil.FindRow(scene, "Buildings", "Barracks") as RtsBuildingDataComponent)?.Cost ?? 120;
        var workerCost = (RtsRuntimeUtil.FindRow(scene, "Units", "Worker") as RtsUnitDataComponent)?.Cost ?? 50;
        var soldierCost = (RtsRuntimeUtil.FindRow(scene, "Units", "Soldier") as RtsUnitDataComponent)?.Cost ?? 60;
        var archerCost = (RtsRuntimeUtil.FindRow(scene, "Units", "Archer") as RtsUnitDataComponent)?.Cost ?? 70;

        SetButton("Hud_CmdBuild", "Hud_CmdBuildLabel", hasWorker,
            $"BUILD [B] {barracksCost}", RtsRuntime.Crystals >= barracksCost ? Gold : Bad);
        SetButton("Hud_CmdStop", "Hud_CmdStopLabel", hasAny, "STOP [S]", White);
        SetButton("Hud_CmdTrainWorker", "Hud_CmdTrainWorkerLabel", hasAny && canWorker,
            $"WORKER [1] {workerCost}", RtsRuntime.Crystals >= workerCost ? White : Bad);
        SetButton("Hud_CmdTrainSoldier", "Hud_CmdTrainSoldierLabel", hasAny && canSoldier,
            $"SOLDIER [2] {soldierCost}", RtsRuntime.Crystals >= soldierCost ? White : Bad);
        SetButton("Hud_CmdTrainArcher", "Hud_CmdTrainArcherLabel", hasAny && canArcher,
            $"ARCHER [3] {archerCost}", RtsRuntime.Crystals >= archerCost ? White : Bad);

        LastCommandVisibility = $"{(hasWorker ? 1 : 0)}{(hasAny ? 1 : 0)}{(canWorker ? 1 : 0)}{(canSoldier ? 1 : 0)}{(canArcher ? 1 : 0)}";
    }

    private void SetButton(string buttonName, string labelName, bool visible, string text, Color? color = null)
    {
        Show(buttonName, visible);
        Show(labelName, visible);
        if (visible)
            SetText(labelName, text, color ?? White);
    }

    private void UpdatePlacement(GameScene scene)
    {
        var placer = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene);
        var placing = placer != null && placer.IsPlacing;
        Show("Hud_PlacementPanel", placing);
        Show("Hud_PlacementHint", placing);
        if (placing)
        {
            SetText("Hud_PlacementHint",
                $"Placing {placer!.BuildingRowName}: LMB confirm | RMB / Esc cancel - {(placer.PlacementValid ? "valid" : "blocked")}",
                placer.PlacementValid ? Good : Bad);
        }

        var messageVisible = !string.IsNullOrEmpty(RtsRuntime.Message) && RtsRuntime.MessageRemaining > 0f;
        Show("Hud_MessagePanel", messageVisible);
        Show("Hud_Message", messageVisible);
        if (messageVisible)
            SetText("Hud_Message", RtsRuntime.Message, Gold);
    }

    private void UpdateEndOverlay()
    {
        if (RtsRuntime.Phase == RtsPhase.Playing)
        {
            HideAllEndOverlay();
            return;
        }
        Show("Hud_EndDim", true);
        Show("Hud_EndPanel", true);
        Show("Hud_EndTitle", true);
        Show("Hud_EndSub", true);
        Show("Hud_EndHint", true);
        if (RtsRuntime.Phase == RtsPhase.Victory)
        {
            SetText("Hud_EndTitle", "VICTORY", Gold);
            SetText("Hud_EndSub", "Enemy camp destroyed - the fords are yours.", White);
        }
        else
        {
            SetText("Hud_EndTitle", "DEFEAT", Bad);
            SetText("Hud_EndSub", "The Command Center has fallen.", White);
        }
        SetText("Hud_EndHint", "Press R to restart the skirmish", Gold);
    }

    private void HideAllEndOverlay()
    {
        foreach (var name in new[] { "Hud_EndDim", "Hud_EndPanel", "Hud_EndTitle", "Hud_EndSub", "Hud_EndHint" })
            Show(name, false);
    }
}
