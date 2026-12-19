#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// Presenter for the tactical HUD. All widgets are authored UI entities under
/// the HUDCanvas root; this script looks them up by name, keeps the roster,
/// turn-order rail, target preview, action bar, toast, floating combat numbers
/// and end-of-battle overlay in sync with the live <see cref="TurnSystem"/>.
/// </summary>
public class TacticalHud : ScriptComponent
{
    private static readonly Color White = new(235, 242, 252);
    private static readonly Color Muted = new(152, 170, 196);
    private static readonly Color Gold = new(250, 204, 108);
    private static readonly Color Teal = new(92, 230, 212);
    private static readonly Color Coral = new(255, 122, 104);
    private static readonly Color Good = new(104, 216, 132);
    private static readonly Color Warn = new(244, 194, 84);
    private static readonly Color Bad = new(240, 96, 92);

    private sealed class FloatPopup
    {
        public bool Active;
        public int Serial;
        public float Age;
        public Vector2 World;
        public string Text = string.Empty;
        public bool Highlight;
    }

    private const int PortraitCount = 6;
    private const int RosterCount = 3;
    private const int TurnSlots = 6;
    private const int PopupSlots = 3;
    private static readonly string[] RosterKeys = { "Warden", "Ranger", "Pyromancer" };

    private readonly Dictionary<string, GameObject?> _entities = new();
    private readonly Dictionary<string, float> _baseScale = new();
    private readonly FloatPopup[] _popups = new FloatPopup[PopupSlots];
    private TurnSystem? _turn;
    private int _seededGeneration = -1;
    private int _lastPopupSerial = -1;
    private string _seededTurnKey = string.Empty;

    public override void Start()
    {
        for (var i = 0; i < PopupSlots; i++)
            _popups[i] = new FloatPopup();
        EnsureBaseline();
        HideAllEndOverlay();
        HideAllPopups();
    }

    private void EnsureBaseline()
    {
        foreach (var name in AllNames())
            Cache(name);
    }

    private IEnumerable<string> AllNames()
    {
        yield return "Hud_Title";
        yield return "Hud_RoundLabel";
        yield return "Hud_PhaseLabel";
        yield return "Hud_ObjectiveLabel";
        yield return "Hud_ObjectiveSub";
        yield return "Hud_EnemyCount";
        yield return "Hud_SquadHeader";
        yield return "Hud_SquadHint";
        yield return "Hud_DetailHeader";
        yield return "Hud_DetailName";
        yield return "Hud_DetailStats";
        yield return "Hud_DetailHint";
        yield return "Hud_HoverHeader";
        yield return "Hud_HoverInfo";
        for (var i = 0; i < 4; i++)
            yield return $"Hud_Help{i + 1}";
        yield return "Hud_TurnHeader";
        yield return "Hud_TurnRound";
        yield return "Hud_TurnMore";
        yield return "Hud_MissionHeader";
        yield return "Hud_MissionLine1";
        yield return "Hud_MissionLine2";
        yield return "Hud_MissionLine3";
        yield return "Hud_ToastBg";
        yield return "Hud_ToastLabel";
        yield return "Hud_PromptLabel";
        yield return "Hud_SubPromptLabel";
        yield return "Hud_BtnAttackBg";
        yield return "Hud_BtnAttackLabel";
        yield return "Hud_BtnWaitBg";
        yield return "Hud_BtnWaitLabel";
        yield return "Hud_EndDim";
        yield return "Hud_EndPanel";
        yield return "Hud_EndTitle";
        yield return "Hud_EndSub";
        yield return "Hud_EndStats";
        yield return "Hud_EndHint";
        for (var i = 0; i < RosterCount; i++)
        {
            yield return $"Hud_SquadCard{i}";
            yield return $"Hud_SquadHL{i}";
            yield return $"Hud_SquadDead{i}";
            yield return $"Hud_SquadMarker{i}";
            yield return $"Hud_SquadPortrait{i}";
            yield return $"Hud_SquadName{i}";
            yield return $"Hud_SquadClass{i}";
            yield return $"Hud_SquadHpBg{i}";
            yield return $"Hud_SquadHpFill{i}";
            yield return $"Hud_SquadHpFillWarn{i}";
            yield return $"Hud_SquadHpFillLow{i}";
            yield return $"Hud_SquadHpText{i}";
        }
        for (var i = 0; i < TurnSlots; i++)
        {
            yield return $"Hud_TurnBg{i}";
            yield return $"Hud_TurnHL{i}";
            yield return $"Hud_TurnMarker{i}";
            yield return $"Hud_TurnPortrait{i}";
            yield return $"Hud_TurnName{i}";
            yield return $"Hud_TurnMeta{i}";
            yield return $"Hud_TurnInit{i}";
        }
        for (var i = 0; i < PopupSlots; i++)
            yield return $"Hud_Float{i}";
    }

    private GameObject? Cache(string name)
    {
        if (_entities.TryGetValue(name, out var cached))
            return cached;
        var scene = gameObject?.ContextScene;
        var entity = IsoTacticsRuntime.FindEntity(scene, name);
        _entities[name] = entity;
        if (entity != null)
        {
            var transform = entity.GetComponent<TransformComponent>();
            if (transform != null)
                _baseScale[name] = transform.ScaleX <= 0.0001f ? 1f : transform.ScaleX;
        }
        return entity;
    }

    private TransformComponent? TransformOf(string name)
        => Cache(name)?.GetComponent<TransformComponent>();

    private LabelComponent? LabelOf(string name)
        => Cache(name)?.GetComponent<LabelComponent>();

    private SpriteComponent? SpriteOf(string name)
        => Cache(name)?.GetComponent<SpriteComponent>();

    private void Show(string name, bool visible)
    {
        var transform = TransformOf(name);
        if (transform == null)
            return;
        var scale = _baseScale.TryGetValue(name, out var b) ? b : 1f;
        transform.ScaleX = visible ? scale : 0f;
        transform.ScaleY = visible ? scale : 0f;
    }

    private void SetText(string name, string text, Color? color = null)
    {
        var label = LabelOf(name);
        if (label == null)
            return;
        if (label.Text != text)
            label.Text = text;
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

    private static Vector3 Tint(Color c) => new(c.R, c.G, c.B);

    private void SetLabelColor(string name, Color c)
    {
        var label = LabelOf(name);
        if (label != null)
            label.TextColor = new Vector3(c.R / 255f, c.G / 255f, c.B / 255f);
    }

    public override void Update()
    {
        TuneFonts();
        var turn = gameObject?.ContextScene?.Systems.GetSystem<TurnSystem>();
        if (turn == null || !turn.IsInitialized)
            return;

        if (!ReferenceEquals(turn, _turn) || _seededGeneration != turn.EncounterGeneration)
        {
            _turn = turn;
            _seededGeneration = turn.EncounterGeneration;
            _lastPopupSerial = turn.PopupSerial - 1;
            foreach (var p in _popups)
                p.Active = false;
            HideAllPopups();
            HideAllEndOverlay();
            SeedRoster(turn);
        }

        UpdateTopBar(turn);
        UpdateRoster(turn);
        UpdateDetails(turn);
        UpdateTurnRail(turn);
        UpdateToast(turn);
        UpdateActionBar(turn);
        UpdatePopups(turn);
        UpdateEndOverlay(turn);
    }

    public override void OnDisable()
    {
    }

    /// <summary>
    /// The content pipeline's TTF sprite fonts ship with collapsed glyph
    /// advances (the same quirk TopDownRpg works around); adding a small native
    /// Spacing keeps words legible once labels are scaled up by TextSize/48.
    ///
    /// doc 35 sec. 3.3: records the spacing on each label (FontSpacing); the
    /// engine applies it to the loaded SpriteFont once at font-load time
    /// (UICanvasComponent.LoadSprites), so this no longer runs per frame --
    /// label refs are stable scene lookups, and the setter is idempotent.
    /// </summary>
    private bool _fontTrackingApplied;

    private void TuneFonts()
    {
        // doc 35 sec. 3.3: run until every HUD label exists and carries its
        // tracking, then stop -- no per-frame walk afterwards.
        if (_fontTrackingApplied)
            return;

        var allApplied = true;
        foreach (var name in AllNames())
        {
            var label = LabelOf(name);
            if (label == null)
            {
                allApplied = false;
                continue;
            }
            if (Math.Abs(label.FontSpacing - 2f) > 0.0001f)
                label.FontSpacing = 2f;
        }
        if (allApplied)
            _fontTrackingApplied = true;
    }

    private void SeedRoster(TurnSystem turn)
    {
        SetText("Hud_Title", "EMBERWATCH", Gold);
        SetText("Hud_Subtitle", "THE SUNDERED BRIDGE  |  TACTICAL SQUAD", Muted);
        SetText("Hud_ObjectiveLabel", "OBJECTIVE", Gold);
        SetText("Hud_ObjectiveSub", "Defeat all raiders", White);
        SetText("Hud_SquadHeader", "SQUAD", Gold);
        SetText("Hud_SquadHint", "Initiative drives the turn order", Muted);
        SetText("Hud_DetailHeader", "ACTIVE UNIT", Gold);
        SetText("Hud_HoverHeader", "CURSOR", Teal);
        SetText("Hud_TurnHeader", "TURN ORDER", Gold);
        SetText("Hud_MissionHeader", "MISSION", Gold);
        SetText("Hud_MissionLine1", "Cross the Sundered Bridge and break", White);
        SetText("Hud_MissionLine2", "the raider warband holding the ford.", White);
        SetText("Hud_MissionLine3", "Keep every squadmate alive if you can.", Muted);
        SetText("Hud_Help1", "WASD / Arrows    Move cursor", Muted);
        SetText("Hud_Help2", "Enter / Click    Confirm move", Muted);
        SetText("Hud_Help3", "1 Attack   2 / Space Wait   Tab Target", Muted);
        SetText("Hud_Help4", "Esc / Right-click    Back", Muted);
        SetText("Hud_TurnMore", "", Muted);

        var roster = RosterUnits(turn);
        for (var i = 0; i < RosterCount; i++)
        {
            if (i >= roster.Count)
            {
                foreach (var suffix in new[] { "Card", "HL", "Dead", "Marker", "Portrait", "Name", "Class", "HpBg", "HpFill", "HpFillWarn", "HpFillLow", "HpText" })
                    Show($"Hud_Squad{suffix}{i}", false);
                continue;
            }
            var unit = roster[i];
            SetText($"Hud_SquadName{i}", unit.DisplayName, White);
            SetText($"Hud_SquadClass{i}", unit.ClassName, Muted);
            var portrait = SpriteOf($"Hud_SquadPortrait{i}");
            if (portrait != null && portrait.SliceIndex != unit.Stats.PortraitIndex)
                portrait.SliceIndex = unit.Stats.PortraitIndex;
        }
    }

    private static string RangeText(TacticalUnit unit)
        => unit.Stats.AttackRangeMin == unit.Stats.AttackRangeMax
            ? unit.Stats.AttackRangeMax.ToString()
            : $"{unit.Stats.AttackRangeMin}-{unit.Stats.AttackRangeMax}";

    private static List<TacticalUnit> RosterUnits(TurnSystem turn)
        => turn.Units
            .Where(u => u.IsPlayer)
            .OrderBy(u => u.Stats.PortraitIndex)
            .ThenBy(u => u.DisplayName, StringComparer.Ordinal)
            .Take(RosterCount)
            .ToList();

    private void UpdateTopBar(TurnSystem turn)
    {
        SetText("Hud_RoundLabel", $"ROUND {turn.Round}", White);
        switch (turn.Phase)
        {
            case TacticalPhase.PlayerPhase:
                SetText("Hud_PhaseLabel", "PLAYER PHASE", Teal);
                break;
            case TacticalPhase.EnemyPhase:
                SetText("Hud_PhaseLabel", "ENEMY PHASE", Coral);
                break;
            case TacticalPhase.Victory:
                SetText("Hud_PhaseLabel", "VICTORY", Gold);
                break;
            default:
                SetText("Hud_PhaseLabel", "DEFEAT", Bad);
                break;
        }

        var enemies = turn.Units.Count(u => !u.IsPlayer && u.IsAlive);
        SetText("Hud_EnemyCount", $"Raiders remaining: {enemies}", Gold);
        SetText("Hud_TurnRound", $"ROUND {turn.Round}", Muted);
    }

    private void UpdateRoster(TurnSystem turn)
    {
        var roster = RosterUnits(turn);
        for (var i = 0; i < roster.Count && i < RosterCount; i++)
        {
            var unit = roster[i];
            var active = ReferenceEquals(unit, turn.ActiveUnit) && turn.Phase == TacticalPhase.PlayerPhase;
            var alive = unit.IsAlive;
            Show($"Hud_SquadCard{i}", true);
            Show($"Hud_SquadHL{i}", active && alive);
            Show($"Hud_SquadDead{i}", !alive);
            Show($"Hud_SquadMarker{i}", active && alive);
            Show($"Hud_SquadPortrait{i}", true);
            SetText($"Hud_SquadName{i}", unit.DisplayName, !alive ? Muted : active ? Gold : White);
            SetText($"Hud_SquadClass{i}", !alive ? "Fallen" : unit.ClassName, Muted);
            SetText($"Hud_SquadHpText{i}", $"{unit.Hp}/{unit.Stats.MaxHp}", alive ? White : Muted);

            var ratio = unit.Stats.MaxHp <= 0 ? 0f : Math.Clamp(unit.Hp / (float)unit.Stats.MaxHp, 0f, 1f);
            var healthy = alive && ratio > 0.55f;
            var warning = alive && ratio > 0.28f && !healthy;
            var low = alive && !healthy && !warning;
            Show($"Hud_SquadHpBg{i}", true);
            Show($"Hud_SquadHpFill{i}", healthy);
            Show($"Hud_SquadHpFillWarn{i}", warning);
            Show($"Hud_SquadHpFillLow{i}", low);
            foreach (var fillName in new[] { $"Hud_SquadHpFill{i}", $"Hud_SquadHpFillWarn{i}", $"Hud_SquadHpFillLow{i}" })
                if (TransformOf(fillName) is { } fill && (fillName == $"Hud_SquadHpFill{i}" && healthy || fillName == $"Hud_SquadHpFillWarn{i}" && warning || fillName == $"Hud_SquadHpFillLow{i}" && low))
                {
                    fill.ScaleX = ratio;
                    fill.ScaleY = 1f;
                }
        }
    }

    private void UpdateDetails(TurnSystem turn)
    {
        var unit = turn.ActiveUnit;
        if (unit == null)
            unit = RosterUnits(turn).FirstOrDefault(u => u.IsAlive) ?? RosterUnits(turn).FirstOrDefault();

        if (unit == null)
        {
            SetText("Hud_DetailHeader", "NO UNIT", Gold);
            SetText("Hud_DetailName", "-", White);
            SetText("Hud_DetailStats", "", Muted);
            SetText("Hud_DetailHint", "", Muted);
        }
        else
        {
            SetText("Hud_DetailHeader", unit.IsPlayer ? "ACTIVE UNIT" : "ENEMY UNIT", unit.IsPlayer ? Gold : Coral);
            SetText("Hud_DetailName", $"{unit.DisplayName} - {unit.ClassName}", White);
            SetText("Hud_DetailStats",
                $"HP {unit.Hp}/{unit.Stats.MaxHp}   ATK {unit.Stats.Attack}   DEF {unit.Stats.Defense}   MOV {unit.Stats.MoveRange}   RNG {RangeText(unit)}",
                White);
            SetText("Hud_DetailHint", unit.Stats.Description, Muted);
        }

        var hovered = turn.GetUnitAt(turn.CursorX, turn.CursorY);
        if (hovered != null)
        {
            SetText("Hud_HoverInfo", $"{hovered.DisplayName} | {hovered.Stats.ClassName} | HP {hovered.Hp}/{hovered.Stats.MaxHp}",
                hovered.IsPlayer ? White : Coral);
        }
        else if (turn.ActiveMap != null &&
                 turn.CursorX >= 0 && turn.CursorY >= 0 &&
                 turn.CursorX < turn.ActiveMap.Width && turn.CursorY < turn.ActiveMap.Height)
        {
            var tile = turn.ActiveMap.TileDataGrid[turn.CursorX, turn.CursorY] as TileDataComponent;
            var tileName = string.IsNullOrWhiteSpace(tile?.DisplayName) ? "Ground" : tile!.DisplayName;
            var solid = turn.ActiveMap.IsCellColliderSolid(turn.CursorX, turn.CursorY);
            SetText("Hud_HoverInfo", $"{tileName} | {(solid ? "blocked" : "walkable")}", solid ? Muted : Teal);
        }
        else
        {
            SetText("Hud_HoverInfo", "-", Muted);
        }
    }

    private static string TargetSummary(TacticalUnit attacker, TacticalUnit target)
    {
        var damage = IsoGrid.PredictDamage(attacker, target);
        var lethal = damage >= target.Hp;
        return $"{target.DisplayName}   HP {target.Hp}/{target.Stats.MaxHp}   DMG {damage}{(lethal ? "   KILL" : string.Empty)}";
    }

    private static string TargetMeta(TacticalUnit target)
        => $"{target.Stats.ClassName}  |  ATK {target.Stats.Attack}  DEF {target.Stats.Defense}  MOV {target.Stats.MoveRange}  RNG {RangeText(target)}";

    private void UpdateTurnRail(TurnSystem turn)
    {
        var upcoming = turn.GetUpcomingUnits(TurnSlots + 1);
        var shown = Math.Min(TurnSlots, upcoming.Count);
        for (var i = 0; i < TurnSlots; i++)
        {
            if (i >= shown)
            {
                foreach (var suffix in new[] { "Bg", "HL", "Marker", "Portrait", "Name", "Meta", "Init" })
                    Show($"Hud_Turn{suffix}{i}", false);
                continue;
            }
            var unit = upcoming[i];
            var isActive = i == 0 && !turn.IsBattleOver;
            Show($"Hud_TurnBg{i}", true);
            Show($"Hud_TurnHL{i}", isActive);
            Show($"Hud_TurnPortrait{i}", true);
            Show($"Hud_TurnName{i}", true);
            Show($"Hud_TurnMeta{i}", true);
            Show($"Hud_TurnInit{i}", true);
            Show($"Hud_TurnMarker{i}", isActive);

            var portrait = SpriteOf($"Hud_TurnPortrait{i}");
            // SliceIndex's setter re-arms the content-load pass even for the
            // same value, so only assign when the portrait actually changes.
            if (portrait != null && portrait.SliceIndex != unit.Stats.PortraitIndex)
                portrait.SliceIndex = unit.Stats.PortraitIndex;
            SetText($"Hud_TurnName{i}", unit.DisplayName, isActive ? Gold : White);
            SetText($"Hud_TurnMeta{i}", $"{(unit.IsPlayer ? "Squad" : "Raider")}  |  INIT {unit.Stats.Initiative}",
                unit.IsPlayer ? Muted : new Color(226, 164, 154));
            SetText($"Hud_TurnInit{i}", unit.Stats.Initiative.ToString(), isActive ? Gold : White);
        }

        var more = upcoming.Count > TurnSlots ? upcoming.Count - TurnSlots : 0;
        SetText("Hud_TurnMore", more > 0 ? $"+{more} more this round" : string.Empty, Muted);
    }

    private void UpdateToast(TurnSystem turn)
    {
        var visible = !string.IsNullOrEmpty(turn.LastEventMessage) && turn.LastEventAge < 2.6f;
        Show("Hud_ToastBg", visible);
        Show("Hud_ToastLabel", visible);
        if (visible)
            SetText("Hud_ToastLabel", turn.LastEventMessage, turn.LastEventAge < 0.2f ? Gold : White);
    }

    private void UpdateActionBar(TurnSystem turn)
    {
        string prompt;
        string sub;
        var showButtons = false;

        if (turn.IsBattleOver)
        {
            prompt = turn.Phase == TacticalPhase.Victory ? "Victory - the ford is held!" : "Defeat - the squad has fallen";
            sub = "Press ENTER or R to play again";
        }
        else if (turn.Phase == TacticalPhase.EnemyPhase)
        {
            prompt = turn.Prompt;
            sub = turn.Step == TacticalStep.EnemyThinking ? "Enemy phase - red tiles show the enemy's move range" : string.Empty;
        }
        else
        {
            var active = turn.ActiveUnit;
            switch (turn.Step)
            {
                case TacticalStep.ChoosingAction:
                    prompt = $"{active?.DisplayName}: choose an action";
                    sub = string.Empty;
                    showButtons = true;
                    break;
                case TacticalStep.SelectingTarget:
                    if (turn.SelectedTarget != null && active != null)
                    {
                        prompt = "TARGET   " + TargetSummary(active, turn.SelectedTarget);
                        sub = "TAB / Q / E cycle  |  ENTER confirm  |  ESC cancel   |   " + TargetMeta(turn.SelectedTarget);
                    }
                    else
                    {
                        prompt = "Choose a target";
                        sub = "TAB / Q / E cycle  |  ENTER confirm  |  ESC cancel";
                    }
                    break;
                case TacticalStep.Moving:
                case TacticalStep.AttackLunge:
                    prompt = turn.Prompt;
                    sub = string.Empty;
                    break;
                default:
                    if (turn.TargetPreviewUnit != null && active != null)
                    {
                        prompt = "TARGET PREVIEW   " + TargetSummary(active, turn.TargetPreviewUnit);
                        sub = TargetMeta(turn.TargetPreviewUnit);
                    }
                    else if (turn.CursorX == active?.X && turn.CursorY == active?.Y)
                    {
                        prompt = $"{active?.DisplayName}: choose a destination";
                        sub = "Cyan = move range  |  Coral = attack range  |  ENTER here to act";
                    }
                    else
                    {
                        prompt = $"{active?.DisplayName}: choose a destination";
                        sub = "Cyan = move range  |  Coral = attack range  |  ENTER confirm  |  WASD move cursor";
                    }
                    break;
            }
        }

        SetText("Hud_PromptLabel", prompt, White);
        SetText("Hud_SubPromptLabel", sub, Muted);
        Show("Hud_PromptLabel", true);
        Show("Hud_SubPromptLabel", !showButtons);
        Show("Hud_BtnAttackBg", showButtons);
        Show("Hud_BtnAttackLabel", showButtons);
        Show("Hud_BtnWaitBg", showButtons);
        Show("Hud_BtnWaitLabel", showButtons);
    }

    private void UpdatePopups(TurnSystem turn)
    {
        if (turn.PopupSerial != _lastPopupSerial)
        {
            _lastPopupSerial = turn.PopupSerial;
            var slot = _popups.FirstOrDefault(p => !p.Active) ?? _popups[0];
            slot.Active = true;
            slot.Serial = turn.PopupSerial;
            slot.Age = 0f;
            slot.World = turn.LastPopupWorld;
            slot.Text = turn.LastPopupText;
            slot.Highlight = turn.LastPopupHighlight;
        }

        var camera = gameObject?.ContextScene?.ActiveCamera;
        var viewport = new Viewport(0, 0, 1280, 720);
        for (var i = 0; i < PopupSlots; i++)
        {
            var popup = _popups[i];
            var name = $"Hud_Float{i}";
            if (!popup.Active)
            {
                Show(name, false);
                continue;
            }
            popup.Age += DeltaTime;
            if (popup.Age >= 1.15f)
            {
                popup.Active = false;
                Show(name, false);
                continue;
            }

            var screen = camera != null ? camera.WorldToScreen(popup.World, viewport) : new Vector2(640, 360);
            var rise = 58f * (popup.Age / 1.15f);
            var transform = TransformOf(name);
            if (transform != null)
            {
                transform.X = screen.X - popup.Text.Length * 8.5f;
                transform.Y = screen.Y - 30f - rise;
                var scale = _baseScale.TryGetValue(name, out var b) ? b : 1f;
                transform.ScaleX = scale;
                transform.ScaleY = scale;
            }
            var label = LabelOf(name);
            if (label != null && label.Text != popup.Text)
                label.Text = popup.Text;
            SetLabelColor(name, popup.Highlight ? Gold : new Color(255, 104, 96));
        }
    }

    private void UpdateEndOverlay(TurnSystem turn)
    {
        if (turn.Phase != TacticalPhase.Victory && turn.Phase != TacticalPhase.Defeat)
        {
            HideAllEndOverlay();
            return;
        }

        Show("Hud_EndDim", true);
        Show("Hud_EndPanel", true);
        Show("Hud_EndTitle", true);
        Show("Hud_EndSub", true);
        Show("Hud_EndStats", true);
        Show("Hud_EndHint", true);

        var victory = turn.Phase == TacticalPhase.Victory;
        var title = victory ? "VICTORY" : "DEFEAT";
        SetText("Hud_EndTitle", title, victory ? Gold : Bad);
        var titleTransform = TransformOf("Hud_EndTitle");
        if (titleTransform != null)
            titleTransform.X = 640f - title.Length * 14.5f;

        SetText("Hud_EndSub", victory ? "The Sundered Bridge is held." : "The squad has fallen at the ford.", White);
        var slain = turn.Units.Count(u => !u.IsPlayer && !u.IsAlive);
        var survivors = turn.Units.Count(u => u.IsPlayer && u.IsAlive);
        SetText("Hud_EndStats", $"Round {turn.Round}   |   {slain} raiders slain   |   {survivors} survivors", Muted);
        SetText("Hud_EndHint", turn.RestartConfirmPending
            ? "Press R or ENTER again to confirm the restart"
            : "Press ENTER or R to restart (twice to confirm)", Gold);
    }

    private void HideAllEndOverlay()
    {
        foreach (var name in new[] { "Hud_EndDim", "Hud_EndPanel", "Hud_EndTitle", "Hud_EndSub", "Hud_EndStats", "Hud_EndHint" })
            Show(name, false);
    }

    private void HideAllPopups()
    {
        for (var i = 0; i < PopupSlots; i++)
            Show($"Hud_Float{i}", false);
    }
}
