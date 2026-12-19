#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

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

    // ------------------------------------------------------------------
    // Professional shell state (plan doc 35 §8)
    // ------------------------------------------------------------------

    private bool _shellBuilt;
    private bool _paused;
    private string _shellScreen = "pause";
    private GameObject? _pauseRoot;
    private GameObject? _optionsRoot;
    private GameObject? _controlsRoot;
    private readonly Dictionary<string, LabelComponent?> _shellLabels = new(StringComparer.OrdinalIgnoreCase);
    private string? _rebindAction;
    private DateTime _quitArmedAt = DateTime.MinValue;
    private const double QuitConfirmSeconds = 5;

    /// <summary>Test hook: true while the pause overlay owns gameplay.</summary>
    public bool IsPaused => _paused;

    /// <summary>Test hook: which shell screen is open ("pause" / "options" / "controls"), or "none".</summary>
    public string ShellScreen => _paused ? _shellScreen : "none";

    /// <summary>Test hook: the action currently waiting for a rebind key, or null.</summary>
    public string? PendingRebindAction => _rebindAction;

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
        RtsRuntime.Ensure(gameObject?.ContextScene);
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
            "1/2/3 Train | X Stop | F1 Flow/A*\n" +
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

        // doc 35 sec. 3.3: record each label's tracking once when its ref
        // resolves (idempotent; the engine applies FontSpacing at font-load time).
        TuneFonts();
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
        if (scene?.Context?.PlayState != true)
        {
            // Play ended / editor stopped: never leave the pause context pushed
            // across a scene change or editor stop (doc 35 §8).
            if (_paused)
                ResumeShell(scene);
            return;
        }
        RtsRuntime.Ensure(scene);
        Warm();
        // doc 35 sec. 3.3: label tracking is recorded by Warm() when refs
        // resolve and applied by the engine at font-load time; no per-frame
        // tune walk here anymore.

        // Shell/menu ownership (plan doc 35 §8): the Menu action pauses while
        // the skirmish is playing; while paused the shell overlay owns input
        // and the frozen HUD is not refreshed.
        if (_paused)
        {
            UpdateShellPaused(scene);
            return;
        }

        if (RtsRuntime.Find(scene)?.Phase == RtsPhase.Playing && Input.WasPressed("Menu"))
        {
            PauseShell(scene);
            return;
        }

        if (Runtime!.MessageRemaining > 0f)
            Runtime.MessageRemaining -= FrameDt;

        UpdateTopBar(scene);
        UpdateSelection(scene);
        UpdateCommandCard(scene);
        UpdatePlacement(scene);
        UpdateEndOverlay();
    }

    private float FrameDt => DeltaTime;

    private bool _fontTrackingApplied;

    /// <summary>
    /// The scene-owned match state for this HUD's scene.
    /// </summary>
    private RtsRuntime? Runtime => RtsRuntime.Ensure(gameObject?.ContextScene);

    /// <summary>
    /// doc 35 sec. 3.3: records readable tracking on each HUD label. Runs
    /// until every label exists and carries its tracking, then stops -- no
    /// per-frame walk afterwards (the engine applies FontSpacing to the
    /// loaded SpriteFont at font-load time).
    /// </summary>
    private void TuneFonts()
    {
        if (_fontTrackingApplied)
            return;

        var allApplied = true;
        foreach (var name in Names())
        {
            var label = LabelOf(name);
            if (label == null)
            {
                allApplied = false;
                continue;
            }
            var isBlocks = !string.IsNullOrEmpty(label.FontAssetPath) &&
                           label.FontAssetPath.IndexOf("Blocks", StringComparison.OrdinalIgnoreCase) >= 0;
            RtsRuntimeUtil.TuneReadableFont(label, isBlocks ? 1f : 1.5f);
        }
        if (allApplied)
            _fontTrackingApplied = true;
    }

    private void UpdateTopBar(GameScene scene)
    {
        SetText("Hud_CrystalCount", Runtime!.Crystals.ToString(), Gold);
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
        var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene);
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
        var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene);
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
            $"BUILD [B] {barracksCost}", Runtime!.Crystals >= barracksCost ? Gold : Bad);
        SetButton("Hud_CmdStop", "Hud_CmdStopLabel", hasAny, "STOP [X]", White);
        SetButton("Hud_CmdTrainWorker", "Hud_CmdTrainWorkerLabel", hasAny && canWorker,
            $"WORKER [1] {workerCost}", Runtime.Crystals >= workerCost ? White : Bad);
        SetButton("Hud_CmdTrainSoldier", "Hud_CmdTrainSoldierLabel", hasAny && canSoldier,
            $"SOLDIER [2] {soldierCost}", Runtime.Crystals >= soldierCost ? White : Bad);
        SetButton("Hud_CmdTrainArcher", "Hud_CmdTrainArcherLabel", hasAny && canArcher,
            $"ARCHER [3] {archerCost}", Runtime.Crystals >= archerCost ? White : Bad);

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

        var messageVisible = !string.IsNullOrEmpty(Runtime!.Message) && Runtime.MessageRemaining > 0f;
        Show("Hud_MessagePanel", messageVisible);
        Show("Hud_Message", messageVisible);
        if (messageVisible)
            SetText("Hud_Message", Runtime.Message, Gold);
    }

    private void UpdateEndOverlay()
    {
        var phase = Runtime!.Phase;
        if (phase == RtsPhase.Playing)
        {
            HideAllEndOverlay();
            return;
        }
        Show("Hud_EndDim", true);
        Show("Hud_EndPanel", true);
        Show("Hud_EndTitle", true);
        Show("Hud_EndSub", true);
        Show("Hud_EndHint", true);
        if (phase == RtsPhase.Victory)
        {
            SetText("Hud_EndTitle", "VICTORY", Gold);
            SetText("Hud_EndSub", "Enemy camp destroyed - the fords are yours.", White);
        }
        else
        {
            SetText("Hud_EndTitle", "DEFEAT", Bad);
            SetText("Hud_EndSub", "The Command Center has fallen.", White);
        }
        SetText("Hud_EndHint", "Press R twice to restart the skirmish (explicit confirm)", Gold);
    }

    private void HideAllEndOverlay()
    {
        foreach (var name in new[] { "Hud_EndDim", "Hud_EndPanel", "Hud_EndTitle", "Hud_EndSub", "Hud_EndHint" })
            Show(name, false);
    }

    // ------------------------------------------------------------------
    // Professional shell: pause / options / controls / quit (plan doc 35 §8)
    // ------------------------------------------------------------------

    private void UpdateShellPaused(GameScene scene)
    {
        // Rebind capture owns the keyboard while pending: Esc cancels the
        // capture instead of resuming (the Menu edge is skipped this frame).
        if (_rebindAction != null)
        {
            UpdateRebindCapture(scene, _rebindAction);
            return;
        }

        if (Input.WasPressed("Menu"))
            ResumeShell(scene);
    }

    /// <summary>Entry point for every shell button click (via RtsShellButtonComponent).</summary>
    public void ShellAction(string action)
    {
        if (!_paused || string.IsNullOrWhiteSpace(action))
            return;

        var scene = gameObject?.ContextScene;
        switch (action)
        {
            case "resume":
                ResumeShell(scene);
                return;
            case "options":
            case "controls":
            case "back":
                ShowShellScreen(action == "back" ? "pause" : action);
                return;
            case "master-down":
                RtsShellSettings.AdjustMasterVolume(-0.1f);
                RtsRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "master-up":
                RtsShellSettings.AdjustMasterVolume(0.1f);
                RtsRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "rebind-stop":
                StartRebind("Stop");
                return;
            case "rebind-restart":
                StartRebind("Restart");
                return;
            case "quit":
                TryQuit(scene);
                return;
        }
    }

    private void StartRebind(string actionName)
    {
        _rebindAction = actionName;
        RefreshShellLabels();
    }

    /// <summary>
    /// Capture mode for keyboard rebinding through the engine's persistent
    /// rebind facility (plan doc 35 §7: InputManager.RebindAction persists to
    /// the session's rebind profile).
    /// </summary>
    private void UpdateRebindCapture(GameScene scene, string actionName)
    {
        if (Input.WasPressed(Keys.Escape))
        {
            _rebindAction = null;
            RefreshShellLabels();
            return;
        }

        foreach (Keys key in Enum.GetValues<Keys>())
        {
            if (key == Keys.None || !Input.WasPressed(key))
                continue;

            RtsRuntimeUtil.RebindFirstKeyboardBinding(actionName, key);
            _rebindAction = null;
            RefreshShellLabels();
            return;
        }
    }

    private void TryQuit(GameScene? scene)
    {
        var now = DateTime.UtcNow;
        if ((now - _quitArmedAt).TotalSeconds > QuitConfirmSeconds)
        {
            // Explicit confirmation (doc 35 §8.5): the first press only arms.
            _quitArmedAt = now;
            RefreshShellLabels();
            SetShellLabel(scene, "PauseQuitLabel", "QUIT? press Quit again to confirm");
            return;
        }

        // Quit behavior appropriate to the host: the project's standalone
        // DesktopGL host exits the process; inside an editor play session the
        // shell only unpauses (the editor owns the play session's lifetime).
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        if (entry != null && string.Equals(entry.GetName().Name, "Rts.Desktop", StringComparison.OrdinalIgnoreCase))
        {
            Environment.Exit(0);
            return;
        }

        SetShellLabel(scene, "PauseQuitLabel", "Quit is available in the standalone desktop host");
        ResumeShell(scene);
    }

    /// <summary>Gameplay pause: freezes the simulation scripts and opens the shell overlay.</summary>
    private void PauseShell(GameScene? scene)
    {
        if (_paused)
            return;
        _paused = true;
        _rebindAction = null;
        RtsRuntimeUtil.SetPaused(scene, true);

        // Engine input context (plan doc 35 §7): only the menu action stays
        // enabled, so no gameplay press edge can fire while the overlay is up.
        Input.PushContext("RtsPause", "Menu");

        // The authored command-card buttons are hidden via zero scale (not the
        // §3.1 active flag), so they would still be focus candidates; exclude
        // them from focus navigation while the shell owns input, and restore
        // the authored default on resume.
        foreach (var name in CommandCardButtons)
        {
            var button = RtsRuntimeUtil.FindEntity(scene, name)?.GetComponent<ButtonComponent>();
            if (button != null)
                button.IsActive = false;
        }

        // Engine focus fallbacks (§3.4): arrows/Tab/d-pad move focus between
        // the shell buttons and Enter/Space/A activates the focused one. The
        // HUD canvas only enables it while the overlay is up.
        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = true;

        RtsRuntimeUtil.ApplyShellAudioSettings(scene);
        EnsureShellUi();
        ShowShellScreen("pause");
    }

    /// <summary>Resumes exactly: overlay hidden, focus navigation off, actions re-enabled.</summary>
    private void ResumeShell(GameScene? scene)
    {
        if (!_paused)
            return;
        _paused = false;
        _rebindAction = null;
        RtsRuntimeUtil.SetPaused(scene, false);
        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.

        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = false;
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);

        // Restore the authored command-card buttons' active default (their
        // visibility stays scale-driven exactly as before).
        foreach (var name in CommandCardButtons)
        {
            var button = RtsRuntimeUtil.FindEntity(scene, name)?.GetComponent<ButtonComponent>();
            if (button != null)
                button.IsActive = true;
        }
    }

    private static readonly string[] CommandCardButtons =
        { "Hud_CmdBuild", "Hud_CmdStop", "Hud_CmdTrainWorker", "Hud_CmdTrainSoldier", "Hud_CmdTrainArcher" };

    private UICanvasComponent? ShellCanvas(GameScene? scene)
        => RtsRuntimeUtil.FindEntity(scene, "HUDCanvas")?.GetComponent<UICanvasComponent>();

    private void EnsureShellUi()
    {
        if (_shellBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if (scene?.Entities == null)
            return;
        var canvasEntity = RtsRuntimeUtil.FindEntity(scene, "HUDCanvas");
        var canvas = ShellCanvas(scene);
        if (canvasEntity == null || canvas == null)
            return;
        _shellBuilt = true;

        const string font = "Kenney Future Narrow";
        var titleColor = new Color(250, 204, 108);
        var textColor = White;

        // -- Pause overlay (first in canvas draw order so focus navigation
        //    enters it before any other runtime HUD button). --
        _pauseRoot = SpawnShellPanel(scene, canvasEntity, "PausePanel", new Vector2(400, 160), new Vector2(480, 400));
        AddShellLabel(scene, _pauseRoot, "PauseTitle", "PAUSED", new Vector2(40, 24), new Vector2(400, 60), font, 48f, titleColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseResumeButton", "RESUME", "resume", new Vector2(40, 110), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseOptionsButton", "OPTIONS", "options", new Vector2(40, 170), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseControlsButton", "CONTROLS", "controls", new Vector2(40, 230), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseQuitButton", "QUIT", "quit", new Vector2(40, 290), new Vector2(400, 50), font, textColor);
        AddShellLabel(scene, _pauseRoot, "PauseQuitLabel", string.Empty, new Vector2(40, 352), new Vector2(400, 36), font, 26f, titleColor);

        // -- Options screen: volume rows + keyboard rebinding rows. --
        _optionsRoot = SpawnShellPanel(scene, canvasEntity, "PauseOptionsPanel", new Vector2(340, 140), new Vector2(600, 480));
        AddShellLabel(scene, _optionsRoot, "PauseOptionsTitle", "OPTIONS", new Vector2(30, 20), new Vector2(540, 56), font, 44f, titleColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseMasterDownButton", "-", "master-down", new Vector2(60, 100), new Vector2(64, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseMasterLabel", string.Empty, new Vector2(150, 108), new Vector2(300, 40), font, 38f, textColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseMasterUpButton", "+", "master-up", new Vector2(476, 100), new Vector2(64, 56), font, textColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseRebindStopButton", "REBIND STOP", "rebind-stop", new Vector2(60, 180), new Vector2(480, 56), font, textColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseRebindRestartButton", "REBIND RESTART", "rebind-restart", new Vector2(60, 250), new Vector2(480, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseRebindLabel", string.Empty, new Vector2(60, 318), new Vector2(480, 30), font, 26f, titleColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseOptionsBackButton", "BACK", "back", new Vector2(60, 360), new Vector2(480, 56), font, textColor);

        // -- Controls screen: text generated from the ACTIVE bindings. --
        _controlsRoot = SpawnShellPanel(scene, canvasEntity, "PauseControlsPanel", new Vector2(240, 100), new Vector2(800, 520));
        AddShellLabel(scene, _controlsRoot, "PauseControlsTitle", "CONTROLS", new Vector2(30, 16), new Vector2(740, 56), font, 44f, titleColor);
        AddShellLabel(scene, _controlsRoot, "PauseControlsText", string.Empty, new Vector2(30, 84), new Vector2(740, 346), font, 22f, textColor);
        AddShellButton(scene, canvas, _controlsRoot, "PauseControlsBackButton", "BACK", "back", new Vector2(160, 446), new Vector2(480, 56), font, textColor);

        // Everything starts hidden; PauseShell/ShowShellScreen opens it.
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
    }

    private GameObject SpawnShellPanel(GameScene scene, GameObject canvas, string name, Vector2 position, Vector2 size)
    {
        var entity = scene.Spawn(name, canvas, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position; // the HUD canvas sits at (0,0)
        transform.Size = size;
        transform.Scale = Vector2.One;

        // Sprite first: PanelComponent.OnEnabled reuses an existing sprite.
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";
        entity.AddComponent<PanelComponent>();
        return entity;
    }

    private void AddShellButton(
        GameScene scene,
        UICanvasComponent canvas,
        GameObject parent,
        string name,
        string text,
        string action,
        Vector2 position,
        Vector2 size,
        string font,
        Color color)
    {
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_button";

        var button = entity.AddComponent<ButtonComponent>();
        button.Clicked = new GameEvent
        {
            TargetGameObject = entity,
            TargetComponentTypeName = "RtsShellButtonComponent",
            MethodName = "Click",
        };
        // UICanvasComponent rebuilds ChildElements during Render; register
        // immediately too so headless input dispatch and first-frame clicks
        // see the runtime button.
        canvas.ChildElements.Add(button);

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = 40f;
        label.TextColor = new Vector3(color.R, color.G, color.B);
        label.Text = text;
        RtsRuntimeUtil.TuneReadableFont(label, 1.5f); // doc 35 sec. 3.3: tracking at config time

        var shellButton = entity.AddComponent<RtsShellButtonComponent>();
        shellButton.Action = action;
    }

    private void AddShellLabel(
        GameScene scene,
        GameObject parent,
        string name,
        string text,
        Vector2 position,
        Vector2 size,
        string font,
        float textSize,
        Color color)
    {
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = new Vector3(color.R, color.G, color.B);
        label.Text = text;
        RtsRuntimeUtil.TuneReadableFont(label, 1.5f); // doc 35 sec. 3.3: tracking at config time
    }

    /// <summary>Shows exactly one shell screen (or none while unpaused).</summary>
    private void ShowShellScreen(string screen)
    {
        _shellScreen = screen;
        SetShellRootVisible(_pauseRoot, _paused && screen == "pause");
        SetShellRootVisible(_optionsRoot, _paused && screen == "options");
        SetShellRootVisible(_controlsRoot, _paused && screen == "controls");
        RefreshShellLabels();
    }

    /// <summary>
    /// Shell visibility gate: the inactive root PanelComponent excludes the
    /// whole subtree from the render pass (IsVisible), the hit-test and the
    /// focus-candidate list (IsInteractive), so hidden shell buttons can never
    /// be clicked or reached by focus navigation.
    /// </summary>
    private static void SetShellRootVisible(GameObject? root, bool visible)
    {
        var panel = root?.GetComponent<PanelComponent>();
        if (panel != null)
            panel.IsActive = visible;
    }

    /// <summary>Rebuilds the shell label texts for the current screen.</summary>
    private void RefreshShellLabels()
    {
        var scene = gameObject?.ContextScene;
        SetShellLabel(scene, "PauseMasterLabel", VolumeLabelText("Master", RtsShellSettings.MasterVolume));
        SetShellLabel(scene, "PauseRebindLabel",
            _rebindAction != null ? $"Press a key to rebind {_rebindAction} (Esc cancels)" : string.Empty);
        SetShellLabel(scene, "PauseQuitLabel",
            _quitArmedAt > DateTime.MinValue && (DateTime.UtcNow - _quitArmedAt).TotalSeconds <= QuitConfirmSeconds
                ? "QUIT? press Quit again to confirm"
                : string.Empty);

        // Controls screen generated from the ACTIVE bindings (doc 35 §8.4).
        var controlsText = RtsRuntimeUtil.BuildShellControlsText();
        if (!string.IsNullOrWhiteSpace(controlsText))
            SetShellLabel(scene, "PauseControlsText", controlsText);
    }

    private static string VolumeLabelText(string name, float volume)
        => $"{name} {MathF.Round(volume * 100f)}%";

    private void SetShellLabel(GameScene? scene, string entityName, string text)
    {
        if (_shellLabels.TryGetValue(entityName, out var label) && label != null)
        {
            label.Text = text;
            return;
        }

        // Re-resolve once (shell UI is built lazily; after that labels are cached).
        var found = RtsRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        _shellLabels[entityName] = found;
        if (found != null)
            found.Text = text;
    }
}
