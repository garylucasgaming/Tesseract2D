#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

public enum TacticalPhase
{
    PlayerPhase,
    EnemyPhase,
    Victory,
    Defeat,
}

public enum TacticalStep
{
    Boot,
    SelectingMove,
    Moving,
    ChoosingAction,
    SelectingTarget,
    EnemyThinking,
    AttackLunge,
    BattleOver,
}

public enum AfterMoveAction
{
    None,
    PlayerChooseAction,
    EnemyAttack,
    EnemyEndTurn,
}

/// <summary>
/// Template-local turn engine registered from the scene's <c>Systems</c> list
/// (the doc 27 <c>lifecycle_add_system</c> extensibility demo). It owns:
/// initiative rounds, player input (mouse + keyboard), BFS move ranges,
/// A* movement (engine <c>AStarPathfinder</c> over an iso <c>NavigationGrid</c>),
/// enemy planning, damage resolution, win/lose, and the world-space range /
/// cursor highlights drawn in <see cref="Render"/>.
/// </summary>
public class TurnSystem : GameSystem
{
    public float MoveSecondsPerCell = 0.11f;
    public float EnemyThinkSeconds = 0.55f;
    public float AttackDuration = 0.42f;
    public float AttackHitTime = 0.14f;

    // ---- doc 35 §8 professional shell ------------------------------------
    /// <summary>Freezes the whole encounter while the shell pause menu owns the scene.</summary>
    public bool Paused { get; set; }

    /// <summary>True after one restart press on the battle-over screen; the second press confirms (no auto-restart loops).</summary>
    public bool RestartConfirmPending { get; private set; }

    public override IComponentQuery RequiredComponents { get; set; }

    // ---- public state (HUD + tests) -------------------------------------
    public TacticalPhase Phase { get; private set; } = TacticalPhase.PlayerPhase;
    public TacticalStep Step { get; private set; } = TacticalStep.Boot;
    public int Round { get; private set; } = 1;
    public bool IsInitialized { get; private set; }
    public TacticalUnit? ActiveUnit { get; private set; }
    public TacticalUnit? TargetPreviewUnit { get; private set; }
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public int QueueIndex => _queueIndex;
    public IReadOnlyList<TacticalUnit> Units => _units;
    public Map? ActiveMap => _map;
    public IReadOnlyList<TacticalUnit> RoundQueue => _roundQueue;
    public IReadOnlyList<Point> MoveCells => _moveCells;
    public IReadOnlyList<Point> AttackCells => _attackCells;
    public IReadOnlyList<Point> PathPreview => _pathPreview;
    public IReadOnlyList<TacticalUnit> AvailableTargets => _availableTargets;
    public TacticalUnit? SelectedTarget => _availableTargets.Count == 0
        ? null
        : _availableTargets[Math.Clamp(_selectedTargetIndex, 0, _availableTargets.Count - 1)];

    public string Prompt { get; private set; } = string.Empty;
    public string SubPrompt { get; private set; } = string.Empty;
    public string LastEventMessage { get; private set; } = string.Empty;
    public float LastEventAge { get; private set; } = 999f;
    public int EventSerial { get; private set; }
    public int PopupSerial { get; private set; }
    public string LastPopupText { get; private set; } = string.Empty;
    public Vector2 LastPopupWorld { get; private set; }
    public bool LastPopupHighlight { get; private set; }
    public int EncounterGeneration { get; private set; }
    public int AttacksResolved { get; private set; }
    public int EnemyActionsTaken { get; private set; }
    public int PlayerActionsTaken { get; private set; }
    public bool IsBattleOver => Phase == TacticalPhase.Victory || Phase == TacticalPhase.Defeat;
    public bool ShowActionButtons => Phase == TacticalPhase.PlayerPhase && Step == TacticalStep.ChoosingAction;

    // ---- runtime ---------------------------------------------------------
    private Map? _map;
    private NavigationGrid? _navigation;
    private readonly List<TacticalUnit> _units = new();
    private readonly List<TacticalUnit> _roundQueue = new();
    private int _queueIndex;

    private readonly List<Point> _moveCells = new();
    private readonly List<Point> _attackCells = new();
    private readonly List<Point> _pathPreview = new();
    private readonly List<TacticalUnit> _availableTargets = new();
    private int _selectedTargetIndex;
    private Dictionary<Point, Point> _reachParents = new();

    private TacticalUnit? _movingUnit;
    private List<Point> _movingPath = new();
    private int _movingIndex;
    private Vector2 _movingFrom;
    private Vector2 _movingTo;
    private float _movingLegTimer;
    private AfterMoveAction _afterMove;
    private TacticalUnit? _enemyAttackTarget;

    private TacticalUnit? _enemyPlanTarget;
    private List<Point> _enemyPlanPath = new();
    private bool _enemyPlanAttack;
    private float _enemyThinkTimer;

    private TacticalUnit? _attacker;
    private TacticalUnit? _attackTarget;
    private float _attackElapsed;
    private bool _attackDamageApplied;
    private Vector2 _attackFrom;
    private Vector2 _attackTargetWorld;
    private int _attackDamage;

    private bool _mouseCellValid;
    private Point _mouseCell;
    private Point _lastMouseScreen = new(-999, -999);
    private float _prevMoveX;
    private float _prevMoveY;
    private bool _noValidUnitsLogged;
    private float _animTime;
    private Viewport _viewport;
    private readonly Dictionary<string, AudioComponent> _audioCache = new();

    private Texture2D? _pixelLine;

    // ---- authored action maps (doc 35 §6.7) ------------------------------
    // All gameplay verbs resolve through the session's GameplayInput map so
    // keyboard, mouse and gamepad stay in one rebinding path. Every helper
    // keeps a raw fallback so the template stays playable in map-less hosts
    // (sessions without a GameplayInput.inputactions file).
    private static bool HasActionMap => Input.Current?.ActionMap != null;

    private static bool ActionPressed(string action, params Keys[] fallbackKeys)
    {
        if (HasActionMap)
            return Input.WasPressed(action);
        foreach (var key in fallbackKeys)
            if (Input.WasPressed(key))
                return true;
        return false;
    }

    private static bool PrimaryPressed()
        => HasActionMap ? Input.WasPressed("Primary") : Input.WasPressed(MouseButton.Left);

    private static bool SecondaryPressed()
        => HasActionMap ? Input.WasPressed("Secondary") : Input.WasPressed(MouseButton.Right);

    public TurnSystem()
    {
        RequiredComponents = Query.Has<TransformComponent>();
        UsedInEditor = false;
        UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
    }

    public static Map? GetActiveMap(GameScene? scene)
    {
        if (scene?.SceneMaps == null || scene.SceneMaps.Count == 0)
            return null;
        return scene.SceneMaps.FirstOrDefault(m => m != null && m.IsEnabled) ?? scene.SceneMaps.FirstOrDefault();
    }

    public TacticalUnit? GetUnitAt(int x, int y)
    {
        foreach (var unit in _units)
            if (unit.IsAlive && unit.X == x && unit.Y == y)
                return unit;
        return null;
    }

    public IReadOnlyList<TacticalUnit> GetUpcomingUnits(int maxCount)
    {
        var result = new List<TacticalUnit>();
        if (maxCount <= 0)
            return result;
        for (var i = _queueIndex; i < _roundQueue.Count && result.Count < maxCount; i++)
            if (_roundQueue[i].IsAlive)
                result.Add(_roundQueue[i]);
        return result;
    }

    public bool IsCellInMoveRange(int x, int y) => _moveCells.Contains(new Point(x, y));

    public bool IsCellInAttackRange(int x, int y) => _attackCells.Contains(new Point(x, y));

    // ---- update ----------------------------------------------------------
    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
        if (ContextScene == null || ContextScene.Context?.PlayState != true)
            return;

        // Doc 35 §8: frozen while the shell pause menu owns the scene.
        if (Paused)
            return;

        _animTime += deltaTime;
        if (LastEventAge < 900f)
            LastEventAge += deltaTime;

        if (!IsInitialized)
        {
            TryInitialize(gameObjects);
            if (!IsInitialized)
                return;
        }

        foreach (var unit in _units)
            unit.TickVisual(deltaTime);

        switch (Step)
        {
            case TacticalStep.Moving:
                TickMove(deltaTime);
                break;
            case TacticalStep.AttackLunge:
                TickAttack(deltaTime);
                break;
            default:
                if (IsBattleOver)
                    HandleBattleOverInput();
                else if (Phase == TacticalPhase.PlayerPhase)
                    HandlePlayerInput();
                else if (Phase == TacticalPhase.EnemyPhase)
                    TickEnemyTurn(deltaTime);
                break;
        }

        UpdateTargetPreview();
    }

    private void TryInitialize(HashSet<GameObject> gameObjects)
    {
        _map = GetActiveMap(ContextScene);
        if (_map == null)
            return;

        var found = new List<TacticalUnit>();
        if (gameObjects != null)
        {
            foreach (var go in gameObjects)
            {
                var unit = go?.GetComponent<TacticalUnit>();
                if (unit != null && !found.Contains(unit))
                    found.Add(unit);
            }
        }
        if (found.Count == 0 && ContextScene != null)
        {
            foreach (var entity in ContextScene.Entities.GetSerializableEntities())
            {
                var unit = entity?.GetComponent<TacticalUnit>();
                if (unit != null && !found.Contains(unit))
                    found.Add(unit);
            }
        }
        if (found.Count == 0)
            return;

        _units.Clear();
        var ordered = found.OrderBy(u => u.gameObject?.Name ?? string.Empty, StringComparer.Ordinal).ToList();
        foreach (var unit in ordered)
            unit.Initialize(ContextScene!);

        // Doc 35 §6.7: units whose database row is missing or mistyped were
        // already logged by TacticalUnit.Initialize; exclude them here so the
        // encounter, initiative queue and HUD never see a fabricated unit.
        var valid = ordered.Where(u => u.HasValidRow).ToList();
        if (valid.Count == 0)
        {
            if (!_noValidUnitsLogged)
            {
                _noValidUnitsLogged = true;
                Engine.Core.Utilities.Log.Error(
                    "[IsoTactics] No unit has a valid Units.database row; the tactical encounter cannot start.");
            }
            return;
        }
        var skipped = ordered.Count - valid.Count;
        if (skipped > 0)
        {
            Engine.Core.Utilities.Log.Warning(
                $"[IsoTactics] Skipped {skipped} unit(s) with missing or mistyped database rows: " +
                string.Join(", ", ordered.Where(u => !u.HasValidRow).Select(u => u.gameObject?.Name ?? "<unnamed>")));
        }
        _units.AddRange(valid);
        _navigation = new NavigationGrid(_map);

        foreach (var unit in _units)
        {
            var sprite = unit.gameObject.GetComponent<SpriteComponent>();
            if (sprite != null && sprite.SliceIndex != unit.Stats.PortraitIndex)
                sprite.SliceIndex = unit.Stats.PortraitIndex;
        }


        IsInitialized = true;
        ResetEncounter();
    }

    // ---- encounter / round flow -----------------------------------------
    public void ResetEncounter()
    {
        if (!IsInitialized || ContextScene == null)
            return;

        EncounterGeneration++;
        Round = 1;
        RestartConfirmPending = false;
        _queueIndex = 0;
        ActiveUnit = null;
        TargetPreviewUnit = null;
        _movingUnit = null;
        _movingPath = new List<Point>();
        _attacker = null;
        _attackTarget = null;
        _enemyPlanTarget = null;
        _enemyPlanPath = new List<Point>();
        _availableTargets.Clear();
        _moveCells.Clear();
        _attackCells.Clear();
        _pathPreview.Clear();
        _reachParents = new Dictionary<Point, Point>();
        AttacksResolved = 0;
        EnemyActionsTaken = 0;
        PlayerActionsTaken = 0;
        _animTime = 0f;

        foreach (var unit in _units)
            unit.ResetForEncounter(ContextScene);

        BuildRoundQueue();
        Phase = TacticalPhase.PlayerPhase;
        PushEvent("Battle joined - break the raider warband!");
        BeginCurrentTurn();
    }

    private void BuildRoundQueue()
    {
        _roundQueue.Clear();
        _roundQueue.AddRange(_units
            .Where(u => u.IsAlive)
            .OrderByDescending(u => u.Stats.Initiative)
            .ThenBy(u => u.IsPlayer ? 0 : 1)
            .ThenBy(u => u.DisplayName, StringComparer.Ordinal)
            .ThenBy(u => u.gameObject?.Name ?? string.Empty, StringComparer.Ordinal));
        _queueIndex = 0;
    }

    private bool AnyAlive(bool player)
    {
        foreach (var unit in _units)
            if (unit.IsAlive && unit.IsPlayer == player)
                return true;
        return false;
    }

    private void BeginCurrentTurn()
    {
        _movingUnit = null;
        _enemyPlanPath = new List<Point>();
        _enemyPlanTarget = null;
        _enemyPlanAttack = false;
        _enemyAttackTarget = null;
        _availableTargets.Clear();
        _pathPreview.Clear();
        _attackCells.Clear();

        while (_queueIndex < _roundQueue.Count && !_roundQueue[_queueIndex].IsAlive)
            _queueIndex++;

        if (!AnyAlive(true))
        {
            EndBattle(false);
            return;
        }
        if (!AnyAlive(false))
        {
            EndBattle(true);
            return;
        }

        if (_queueIndex >= _roundQueue.Count)
        {
            Round++;
            BuildRoundQueue();
            while (_queueIndex < _roundQueue.Count && !_roundQueue[_queueIndex].IsAlive)
                _queueIndex++;
            if (_queueIndex >= _roundQueue.Count)
            {
                EndBattle(!AnyAlive(false));
                return;
            }
            PushEvent($"Round {Round} begins");
        }

        ActiveUnit = _roundQueue[_queueIndex];
        CursorX = ActiveUnit.X;
        CursorY = ActiveUnit.Y;

        if (ActiveUnit.IsPlayer)
        {
            Phase = TacticalPhase.PlayerPhase;
            Step = TacticalStep.SelectingMove;
            RefreshMoveCells();
            Prompt = $"{ActiveUnit.DisplayName}: choose a destination";
            SubPrompt = "Cyan = move range, coral = attack range - click a cyan-outlined tile";
            PlaySfx("SfxSelect", 0.55f);
        }
        else
        {
            Phase = TacticalPhase.EnemyPhase;
            Step = TacticalStep.EnemyThinking;
            _enemyThinkTimer = EnemyThinkSeconds;
            RefreshMoveCells();
            PlanEnemyTurn(ActiveUnit);
            Prompt = $"{ActiveUnit.DisplayName} is advancing...";
            SubPrompt = "Enemy phase";
            PlaySfx("SfxTurn", 0.4f);
        }
    }

    private void EndUnitTurn()
    {
        if (IsBattleOver)
            return;
        _queueIndex++;
        BeginCurrentTurn();
    }

    private void EndBattle(bool victory)
    {
        Phase = victory ? TacticalPhase.Victory : TacticalPhase.Defeat;
        Step = TacticalStep.BattleOver;
        ActiveUnit = null;
        TargetPreviewUnit = null;
        _moveCells.Clear();
        _attackCells.Clear();
        _pathPreview.Clear();
        _availableTargets.Clear();
        Prompt = victory ? "Victory" : "Defeat";
        SubPrompt = "Press ENTER or R to play again";
        PushEvent(victory ? "Victory! The Sundered Bridge is held." : "Defeat... the squad has fallen.");
        PlaySfx(victory ? "SfxVictory" : "SfxDefeat", 0.85f);
    }

    // ---- player input ----------------------------------------------------
    private void HandlePlayerInput()
    {
        if (ActiveUnit == null)
            return;

        UpdatePointerCell();
        var leftClick = PrimaryPressed();
        var rightClick = SecondaryPressed();

        if (Step == TacticalStep.SelectingMove)
        {
            // Tab is deliberately unhandled here (bound to CycleNext, which is
            // only consulted while SelectingTarget) so it never leaks into
            // movement.
            HandleCursorKeys();

            if (rightClick && (CursorX != ActiveUnit.X || CursorY != ActiveUnit.Y))
            {
                CursorX = ActiveUnit.X;
                CursorY = ActiveUnit.Y;
            }

            RefreshPathPreview();

            var enter = ActionPressed("Confirm", Keys.Enter, Keys.Space);
            if (enter)
            {
                if (CursorX == ActiveUnit.X && CursorY == ActiveUnit.Y)
                    EnterChoosingAction();
                else
                    TryBeginPlayerMove(CursorX, CursorY);
            }

            if (leftClick && _mouseCellValid)
            {
                CursorX = _mouseCell.X;
                CursorY = _mouseCell.Y;
                RefreshPathPreview();
                if (_mouseCell.X == ActiveUnit.X && _mouseCell.Y == ActiveUnit.Y)
                    EnterChoosingAction();
                else
                    TryBeginPlayerMove(_mouseCell.X, _mouseCell.Y);
            }
        }
        else if (Step == TacticalStep.ChoosingAction)
        {
            if (ActionPressed("Attack", Keys.D1, Keys.NumPad1, Keys.A))
            {
                TryChooseAttack();
                return;
            }
            if (ActionPressed("Wait", Keys.D2, Keys.NumPad2, Keys.Space, Keys.S))
            {
                ChooseWait();
                return;
            }
            if (ActionPressed("Cancel", Keys.Escape) || rightClick)
            {
                BackToMoveSelection();
                return;
            }
            if (leftClick)
            {
                if (HudButtonClicked(HudButton.Attack))
                {
                    TryChooseAttack();
                    return;
                }
                if (HudButtonClicked(HudButton.Wait))
                {
                    ChooseWait();
                    return;
                }
            }
        }
        else if (Step == TacticalStep.SelectingTarget)
        {
            if (ActionPressed("Cancel", Keys.Escape) || rightClick)
            {
                CancelTargetSelection();
                return;
            }
            if (ActionPressed("CycleNext", Keys.Tab, Keys.E))
                CycleTarget(1);
            if (ActionPressed("CyclePrev", Keys.Q))
                CycleTarget(-1);

            // Moving the mouse onto one of the highlighted targets selects it.
            if (_mouseCellValid)
            {
                var hovered = GetUnitAt(_mouseCell.X, _mouseCell.Y);
                if (hovered != null)
                {
                    var index = _availableTargets.IndexOf(hovered);
                    if (index >= 0)
                        _selectedTargetIndex = index;
                }
            }

            var enter = ActionPressed("Confirm", Keys.Enter, Keys.Space);
            if (enter)
                ConfirmAttackTarget(SelectedTarget);

            if (leftClick && _mouseCellValid)
            {
                var clicked = GetUnitAt(_mouseCell.X, _mouseCell.Y);
                if (clicked != null && _availableTargets.Contains(clicked))
                    ConfirmAttackTarget(clicked);
            }
        }
    }

    private void HandleBattleOverInput()
    {
        // Doc 35 §8: win/lose restart requires EXPLICIT confirmation — the
        // first press arms the confirm prompt, a second deliberate press
        // restarts, Cancel backs out. No auto-restart loops.
        if (ActionPressed("Cancel", Keys.Escape))
        {
            RestartConfirmPending = false;
            return;
        }

        if (ActionPressed("Restart", Keys.R) || ActionPressed("Confirm", Keys.Enter, Keys.Space) ||
            PrimaryPressed())
        {
            if (RestartConfirmPending)
            {
                ResetEncounter();
                return;
            }

            RestartConfirmPending = true;
        }

        SubPrompt = RestartConfirmPending
            ? "Press R / ENTER again to confirm restarting the encounter   (Esc: back)"
            : string.Empty;
    }

    private void HandleCursorKeys()
    {
        var changed = false;
        if (HasActionMap)
        {
            // Authored MoveX/MoveY axes (keyboard, arrows, left stick, d-pad)
            // with a rising-edge step so a held direction advances one cell
            // per press, matching the former key-edge behaviour.
            var axisX = Input.GetAxis("MoveX");
            var axisY = Input.GetAxis("MoveY");
            var dirX = axisX <= -0.5f ? -1 : axisX >= 0.5f ? 1 : 0;
            var dirY = axisY <= -0.5f ? -1 : axisY >= 0.5f ? 1 : 0;
            var prevX = _prevMoveX <= -0.5f ? -1 : _prevMoveX >= 0.5f ? 1 : 0;
            var prevY = _prevMoveY <= -0.5f ? -1 : _prevMoveY >= 0.5f ? 1 : 0;
            _prevMoveX = axisX;
            _prevMoveY = axisY;

            if (dirX == -1 && prevX != -1)
            {
                CursorX--;
                changed = true;
            }
            else if (dirX == 1 && prevX != 1)
            {
                CursorX++;
                changed = true;
            }
            if (dirY == -1 && prevY != -1)
            {
                CursorY--;
                changed = true;
            }
            else if (dirY == 1 && prevY != 1)
            {
                CursorY++;
                changed = true;
            }
        }
        else
        {
            // Map-less fallback: the original raw keyboard edges.
            if (Input.WasPressed(Keys.A) || Input.WasPressed(Keys.Left))
            {
                CursorX--;
                changed = true;
            }
            else if (Input.WasPressed(Keys.D) || Input.WasPressed(Keys.Right))
            {
                CursorX++;
                changed = true;
            }
            if (Input.WasPressed(Keys.W) || Input.WasPressed(Keys.Up))
            {
                CursorY--;
                changed = true;
            }
            else if (Input.WasPressed(Keys.S) || Input.WasPressed(Keys.Down))
            {
                CursorY++;
                changed = true;
            }
        }

        if (_map != null && (changed || CursorX < 0 || CursorY < 0 || CursorX >= _map.Width || CursorY >= _map.Height))
        {
            CursorX = Math.Clamp(CursorX, 0, _map.Width - 1);
            CursorY = Math.Clamp(CursorY, 0, _map.Height - 1);
            if (changed)
            {
                // Keyboard input takes the cursor back from a resting mouse:
                // remember the current mouse position so it only regains the
                // cursor after the player actually moves it again.
                var mouse = Input.MousePosition;
                _lastMouseScreen = new Point((int)MathF.Round(mouse.X), (int)MathF.Round(mouse.Y));
            }
        }
    }

    private void UpdatePointerCell()
    {
        _mouseCellValid = false;
        if (_map == null || ContextScene == null)
            return;

        var vp = ResolveViewport();
        var cam = ContextScene.ActiveCamera;
        if (cam == null)
            return;

        var mouse = Input.MousePosition;
        var screenPoint = new Point((int)MathF.Round(mouse.X), (int)MathF.Round(mouse.Y));
        var mouseMoved = screenPoint != _lastMouseScreen;
        _lastMouseScreen = screenPoint;

        var world = cam.ScreenToWorld(mouse, vp);
        if (!IsoGrid.TryWorldToCell(_map, world, out var x, out var y))
            return;

        _mouseCellValid = true;
        _mouseCell = new Point(x, y);
        if (mouseMoved)
        {
            CursorX = x;
            CursorY = y;
        }
    }

    private Viewport ResolveViewport()
    {
        if (_viewport.Width > 0 && _viewport.Height > 0)
            return _viewport;
        var width = ContextScene?.Context?.CurrentProjectManifest?.Rendering?.TargetWidth ?? 0;
        var height = ContextScene?.Context?.CurrentProjectManifest?.Rendering?.TargetHeight ?? 0;
        if (width <= 0)
            width = 1280;
        if (height <= 0)
            height = 720;
        return new Viewport(0, 0, width, height);
    }

    private static bool PointInButton(Vector2 p, float cx, float cy, float w, float h)
        => p.X >= cx - w * 0.5f && p.X <= cx + w * 0.5f && p.Y >= cy - h * 0.5f && p.Y <= cy + h * 0.5f;

    // ---- HUD action-bar hit testing --------------------------------------
    // The Attack/Wait buttons live on the HUDCanvas, so their screen rect
    // follows the canvas's authored responsive layout (doc 35 §3.2). The
    // canvas + button transforms are resolved once and reused; the authored
    // centres are mapped through UICanvasLayoutMath exactly like the canvas
    // render and UIInputSystem hit-test passes.
    private enum HudButton { Attack, Wait }

    private UICanvasComponent? _hudCanvas;
    private TransformComponent? _hudBtnAttack;
    private TransformComponent? _hudBtnWait;
    private bool _hudResolved;

    private void ResolveHudCanvas()
    {
        if (_hudResolved || ContextScene == null)
            return;
        var canvasEntity = IsoTacticsRuntime.FindEntity(ContextScene, "HUDCanvas");
        if (canvasEntity == null)
            return;
        _hudCanvas = canvasEntity.GetComponent<UICanvasComponent>();
        _hudBtnAttack = IsoTacticsRuntime.FindEntity(ContextScene, "Hud_BtnAttackBg")?.GetComponent<TransformComponent>();
        _hudBtnWait = IsoTacticsRuntime.FindEntity(ContextScene, "Hud_BtnWaitBg")?.GetComponent<TransformComponent>();
        _hudResolved = true;
    }

    /// <summary>
    /// True when the current pointer press landed on the HUD action-bar
    /// button. When the canvas or button entity is missing the test falls
    /// back to the authored 1280x720 rect so the menu stays clickable.
    /// </summary>
    private bool HudButtonClicked(HudButton button)
    {
        ResolveHudCanvas();
        var transform = button == HudButton.Attack ? _hudBtnAttack : _hudBtnWait;
        var cx = transform?.X ?? (button == HudButton.Attack ? 492f : 788f);
        var cy = transform?.Y ?? (button == HudButton.Attack ? 685f : 685f);
        var w = transform?.SizeX ?? 176f;
        var h = transform?.SizeY ?? 44f;

        Vector2 scale = Vector2.One;
        Vector2 offset = Vector2.Zero;
        var canvas = _hudCanvas;
        if (canvas != null)
        {
            var vp = ResolveViewport();
            var layout = UICanvasLayoutMath.ComputeLayout(canvas, vp,
                ContextScene?.Context.PlayState == true);
            if (layout.Active)
            {
                scale = layout.Scale;
                offset = layout.Offset;
            }
        }

        var center = new Vector2(cx, cy) * scale + offset;
        return PointInButton(Input.MousePosition, center.X, center.Y, w * scale.X, h * scale.Y);
    }

    private void RefreshPathPreview()
    {
        _pathPreview.Clear();
        if (Step != TacticalStep.SelectingMove || ActiveUnit == null)
            return;
        var cursor = new Point(CursorX, CursorY);
        if (cursor.X == ActiveUnit.X && cursor.Y == ActiveUnit.Y)
            return;
        if (!_moveCells.Contains(cursor))
            return;
        _pathPreview.AddRange(IsoGrid.RebuildPath(_reachParents, cursor));
    }

    private void EnterChoosingAction()
    {
        if (ActiveUnit == null || (Step != TacticalStep.SelectingMove && Step != TacticalStep.Moving))
            return;
        Step = TacticalStep.ChoosingAction;
        _pathPreview.Clear();
        _availableTargets.Clear();
        RefreshAttackCells(ActiveUnit.X, ActiveUnit.Y, ActiveUnit);
        Prompt = $"{ActiveUnit.DisplayName}: choose an action";
        SubPrompt = "1 / A  Attack      2 / Space  Wait      Esc  Back";
        PlaySfx("SfxSelect", 0.45f);
    }

    /// <summary>
    /// The advertised Back action for the initial action menu: leave
    /// <see cref="TacticalStep.ChoosingAction"/> and return the unit to move
    /// selection without spending the turn. Move cells were never cleared on
    /// entry, so the previous reachable set is still valid.
    /// </summary>
    public bool BackToMoveSelection()
    {
        if (Phase != TacticalPhase.PlayerPhase || Step != TacticalStep.ChoosingAction || ActiveUnit == null)
            return false;

        Step = TacticalStep.SelectingMove;
        _availableTargets.Clear();
        _attackCells.Clear();
        RefreshPathPreview();
        Prompt = $"{ActiveUnit.DisplayName}: choose a destination";
        SubPrompt = "Cyan = move range, coral = attack range - click a cyan-outlined tile";
        PlaySfx("SfxSelect", 0.35f);
        return true;
    }

    public bool TryChooseAttack()
    {
        if (Phase != TacticalPhase.PlayerPhase || Step != TacticalStep.ChoosingAction || ActiveUnit == null)
            return false;

        _availableTargets.Clear();
        _availableTargets.AddRange(GetValidTargets(ActiveUnit, ActiveUnit.X, ActiveUnit.Y));
        if (_availableTargets.Count == 0)
        {
            PushEvent("No enemy in range - move closer or wait.");
            PlaySfx("SfxSelect", 0.35f);
            return false;
        }

        Step = TacticalStep.SelectingTarget;
        _selectedTargetIndex = 0;
        RefreshAttackCells(ActiveUnit.X, ActiveUnit.Y, ActiveUnit);
        Prompt = "Choose a target";
        SubPrompt = "TAB / Q / E cycle  |  ENTER confirm  |  ESC cancel";
        PlaySfx("SfxSelect", 0.5f);
        return true;
    }

    public bool ChooseWait()
    {
        if (Phase != TacticalPhase.PlayerPhase || Step != TacticalStep.ChoosingAction || ActiveUnit == null)
            return false;

        PlayerActionsTaken++;
        PushEvent($"{ActiveUnit.DisplayName} holds position.");
        PlaySfx("SfxSelect", 0.4f);
        EndUnitTurn();
        return true;
    }

    public void CancelTargetSelection()
    {
        if (Step != TacticalStep.SelectingTarget || ActiveUnit == null)
            return;
        Step = TacticalStep.ChoosingAction;
        _availableTargets.Clear();
        RefreshAttackCells(ActiveUnit.X, ActiveUnit.Y, ActiveUnit);
        Prompt = $"{ActiveUnit.DisplayName}: choose an action";
        SubPrompt = "1 / A  Attack      2 / Space  Wait      Esc  Back";
    }

    private void CycleTarget(int direction)
    {
        if (_availableTargets.Count == 0)
            return;
        _selectedTargetIndex = (_selectedTargetIndex + direction + _availableTargets.Count) % _availableTargets.Count;
        PlaySfx("SfxSelect", 0.3f);
    }

    public bool ConfirmAttackTarget(TacticalUnit? target = null)
    {
        if (Phase != TacticalPhase.PlayerPhase || Step != TacticalStep.SelectingTarget || ActiveUnit == null)
            return false;
        target ??= SelectedTarget;
        if (target == null || !_availableTargets.Contains(target) || !target.IsAlive)
            return false;

        StartAttack(ActiveUnit, target);
        return true;
    }

    private void RefreshMoveCells()
    {
        _moveCells.Clear();
        _reachParents = new Dictionary<Point, Point>();
        if (ActiveUnit == null || _navigation == null)
            return;

        var occupied = BuildOccupied(ActiveUnit);
        _reachParents = IsoGrid.ReachableCells(_navigation, ActiveUnit.X, ActiveUnit.Y,
            ActiveUnit.Stats.MoveRange, occupied, out var cells);
        _moveCells.AddRange(cells);
        _moveCells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
    }

    private HashSet<Point> BuildOccupied(TacticalUnit? except)
    {
        var set = new HashSet<Point>();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || ReferenceEquals(unit, except))
                continue;
            set.Add(new Point(unit.X, unit.Y));
        }
        return set;
    }

    private List<TacticalUnit> GetValidTargets(TacticalUnit attacker, int fromX, int fromY)
    {
        var targets = new List<TacticalUnit>();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.IsPlayer == attacker.IsPlayer)
                continue;
            if (IsoGrid.InAttackRange(attacker, fromX, fromY, unit))
                targets.Add(unit);
        }
        targets.Sort((a, b) =>
        {
            var hp = a.Hp.CompareTo(b.Hp);
            return hp != 0 ? hp : string.CompareOrdinal(a.DisplayName, b.DisplayName);
        });
        return targets;
    }

    private void RefreshAttackCells(int fromX, int fromY, TacticalUnit attacker)
    {
        _attackCells.Clear();
        if (_map == null)
            return;
        var min = Math.Max(1, attacker.Stats.AttackRangeMin);
        var max = Math.Max(min, attacker.Stats.AttackRangeMax);
        for (var y = 0; y < _map.Height; y++)
        {
            for (var x = 0; x < _map.Width; x++)
            {
                var d = IsoGrid.Manhattan(x, y, fromX, fromY);
                if (d >= min && d <= max)
                    _attackCells.Add(new Point(x, y));
            }
        }
    }

    private void UpdateTargetPreview()
    {
        TargetPreviewUnit = null;
        if (IsBattleOver || ActiveUnit == null || Phase != TacticalPhase.PlayerPhase)
            return;

        var hovered = GetUnitAt(CursorX, CursorY);
        if (Step == TacticalStep.SelectingTarget)
        {
            if (hovered != null && _availableTargets.Contains(hovered))
                TargetPreviewUnit = hovered;
            else
                TargetPreviewUnit = SelectedTarget;
        }
        else if (Step == TacticalStep.SelectingMove || Step == TacticalStep.ChoosingAction)
        {
            if (hovered != null && !hovered.IsPlayer)
                TargetPreviewUnit = hovered;
        }
    }

    // ---- movement --------------------------------------------------------
    public bool TryBeginPlayerMove(int x, int y)
    {
        if (Phase != TacticalPhase.PlayerPhase || Step != TacticalStep.SelectingMove || ActiveUnit == null || _map == null)
            return false;

        var goal = new Point(x, y);
        if (goal.X == ActiveUnit.X && goal.Y == ActiveUnit.Y)
        {
            EnterChoosingAction();
            return true;
        }
        if (!_moveCells.Contains(goal) || _navigation == null)
            return false;

        var occupied = BuildOccupied(ActiveUnit);
        var path = IsoGrid.FindPath(_navigation, new Point(ActiveUnit.X, ActiveUnit.Y), goal, occupied, _reachParents);
        if (path.Count == 0)
            return false;

        StartMove(ActiveUnit, path, AfterMoveAction.PlayerChooseAction, null);
        return true;
    }

    private void StartMove(TacticalUnit unit, List<Point> path, AfterMoveAction after, TacticalUnit? target)
    {
        if (_map == null || path.Count == 0)
        {
            if (after == AfterMoveAction.PlayerChooseAction)
                EnterChoosingAction();
            else
                EndUnitTurn();
            return;
        }

        _movingUnit = unit;
        _movingPath = path;
        _movingIndex = 0;
        _movingFrom = unit.GetWorldPosition();
        _movingTo = IsoGrid.CellCenter(_map, path[0].X, path[0].Y);
        _movingLegTimer = 0f;
        _afterMove = after;
        _enemyAttackTarget = target;
        Step = TacticalStep.Moving;
        _moveCells.Clear();
        _attackCells.Clear();
        _pathPreview.Clear();
        _availableTargets.Clear();
        Prompt = $"{unit.DisplayName} moves";
        SubPrompt = string.Empty;
        PlaySfx("SfxMove", 0.5f);
    }

    private void TickMove(float deltaTime)
    {
        if (_movingUnit == null || _movingPath.Count == 0 || _map == null)
        {
            _movingUnit = null;
            EndUnitTurn();
            return;
        }

        var duration = Math.Max(0.01f, MoveSecondsPerCell);
        _movingLegTimer += deltaTime;
        var t = Math.Clamp(_movingLegTimer / duration, 0f, 1f);
        var smooth = t * t * (3f - 2f * t);
        _movingUnit.SetWorldPosition(Vector2.Lerp(_movingFrom, _movingTo, smooth));

        if (t < 1f)
            return;

        var cell = _movingPath[_movingIndex];
        _movingUnit.SetGridPosition(cell.X, cell.Y);
        _movingUnit.SetWorldPosition(IsoGrid.CellCenter(_map, cell.X, cell.Y));
        _movingIndex++;

        if (_movingIndex < _movingPath.Count)
        {
            _movingFrom = _movingTo;
            _movingTo = IsoGrid.CellCenter(_map, _movingPath[_movingIndex].X, _movingPath[_movingIndex].Y);
            _movingLegTimer = 0f;
            return;
        }

        var unit = _movingUnit;
        _movingUnit = null;
        _movingPath = new List<Point>();
        _movingLegTimer = 0f;
        var after = _afterMove;
        _afterMove = AfterMoveAction.None;
        CursorX = unit.X;
        CursorY = unit.Y;

        if (after == AfterMoveAction.PlayerChooseAction)
        {
            EnterChoosingAction();
        }
        else if (after == AfterMoveAction.EnemyAttack && _enemyAttackTarget != null && _enemyAttackTarget.IsAlive)
        {
            var target = _enemyAttackTarget;
            _enemyAttackTarget = null;
            StartAttack(unit, target);
        }
        else
        {
            _enemyAttackTarget = null;
            PushEvent($"{unit.DisplayName} holds position.");
            EndUnitTurn();
        }
    }

    // ---- enemy AI --------------------------------------------------------
    private void PlanEnemyTurn(TacticalUnit enemy)
    {
        _enemyPlanTarget = null;
        _enemyPlanPath = new List<Point>();
        _enemyPlanAttack = false;
        if (_navigation == null || _map == null)
            return;

        var players = _units.Where(u => u.IsAlive && u.IsPlayer).ToList();
        if (players.Count == 0)
            return;

        var occupied = BuildOccupied(enemy);
        var parents = IsoGrid.ReachableCells(_navigation, enemy.X, enemy.Y, enemy.Stats.MoveRange, occupied, out var cells);
        var candidates = new List<Point> { new(enemy.X, enemy.Y) };
        candidates.AddRange(cells);

        // 1) Best attack position: lowest target HP, then fewest steps from the enemy.
        var bestScore = (Hp: int.MaxValue, Steps: int.MaxValue, Dist: int.MaxValue);
        Point bestCell = default;
        TacticalUnit? bestTarget = null;
        foreach (var cell in candidates)
        {
            var steps = StepsFrom(parents, cell);
            foreach (var player in players)
            {
                if (!IsoGrid.InAttackRange(enemy, cell.X, cell.Y, player))
                    continue;
                var score = (player.Hp, steps, IsoGrid.Manhattan(enemy.X, enemy.Y, player.X, player.Y));
                if (bestTarget == null || score.CompareTo(bestScore) < 0)
                {
                    bestScore = score;
                    bestCell = cell;
                    bestTarget = player;
                }
            }
        }

        if (bestTarget != null)
        {
            _enemyPlanTarget = bestTarget;
            _enemyPlanPath = IsoGrid.RebuildPath(parents, bestCell);
            _enemyPlanAttack = true;
            return;
        }

        // 2) No attack available: advance to the reachable cell closest to any player.
        var bestAdvance = (Dist: int.MaxValue, Steps: int.MaxValue);
        Point advanceCell = new(enemy.X, enemy.Y);
        TacticalUnit? advanceTarget = null;
        foreach (var cell in candidates)
        {
            var steps = StepsFrom(parents, cell);
            TacticalUnit? nearest = null;
            var nearestDist = int.MaxValue;
            foreach (var player in players)
            {
                var d = IsoGrid.Manhattan(cell.X, cell.Y, player.X, player.Y);
                if (d < nearestDist)
                {
                    nearestDist = d;
                    nearest = player;
                }
            }
            var score = (nearestDist, steps);
            if (advanceTarget == null || score.CompareTo(bestAdvance) < 0)
            {
                bestAdvance = score;
                advanceCell = cell;
                advanceTarget = nearest;
            }
        }
        _enemyPlanTarget = advanceTarget;
        _enemyPlanPath = IsoGrid.RebuildPath(parents, advanceCell);
        _enemyPlanAttack = false;
    }

    private static int StepsFrom(Dictionary<Point, Point> parents, Point cell)
    {
        var steps = 0;
        var current = cell;
        while (parents.TryGetValue(current, out var parent) && !parent.Equals(current))
        {
            steps++;
            current = parent;
            if (steps > 256)
                break;
        }
        return steps;
    }

    private void TickEnemyTurn(float deltaTime)
    {
        if (Step != TacticalStep.EnemyThinking || ActiveUnit == null)
            return;

        _enemyThinkTimer -= deltaTime;
        if (_enemyThinkTimer > 0f)
            return;

        EnemyActionsTaken++;
        var enemy = ActiveUnit;
        var target = _enemyPlanTarget;

        if (target != null && target.IsAlive)
        {
            if (_enemyPlanPath.Count > 0)
            {
                StartMove(enemy, _enemyPlanPath, _enemyPlanAttack ? AfterMoveAction.EnemyAttack : AfterMoveAction.EnemyEndTurn, _enemyPlanAttack ? target : null);
                return;
            }
            if (_enemyPlanAttack && IsoGrid.InAttackRange(enemy, enemy.X, enemy.Y, target))
            {
                StartAttack(enemy, target);
                return;
            }
        }

        PushEvent($"{enemy.DisplayName} holds position.");
        EndUnitTurn();
    }

    // ---- combat ----------------------------------------------------------
    private void StartAttack(TacticalUnit attacker, TacticalUnit target)
    {
        _attacker = attacker;
        _attackTarget = target;
        _attackElapsed = 0f;
        _attackDamageApplied = false;
        _attackFrom = attacker.GetWorldPosition();
        _attackTargetWorld = target.GetWorldPosition();
        _attackDamage = IsoGrid.PredictDamage(attacker, target);
        Step = TacticalStep.AttackLunge;
        _moveCells.Clear();
        _attackCells.Clear();
        _pathPreview.Clear();
        _availableTargets.Clear();
        Prompt = $"{attacker.DisplayName} strikes {target.DisplayName}!";
        SubPrompt = string.Empty;

        var cue = attacker.Stats.AttackSound switch
        {
            "Arrow" => "SfxArrow",
            "Fire" => "SfxFire",
            _ => "SfxSlash",
        };
        PlaySfx(cue, 0.75f);
        attacker.BeginStrike(target.GetWorldPosition());
    }

    private void TickAttack(float deltaTime)
    {
        if (_attacker == null || _attackTarget == null)
        {
            FinishAttack();
            return;
        }

        _attackElapsed += deltaTime;
        var hitAt = Math.Clamp(AttackHitTime, 0.01f, AttackDuration * 0.6f);
        var total = Math.Max(hitAt + 0.05f, AttackDuration);

        if (_attackElapsed < hitAt)
        {
            var u = Math.Clamp(_attackElapsed / hitAt, 0f, 1f);
            var ease = u * u * (3f - 2f * u);
            _attacker.SetWorldPosition(Vector2.Lerp(_attackFrom, _attackTargetWorld, ease * 0.22f));
        }
        else
        {
            if (!_attackDamageApplied)
            {
                _attackDamageApplied = true;
                ApplyAttackDamage();
            }
            var u = Math.Clamp((_attackElapsed - hitAt) / Math.Max(0.05f, total - hitAt), 0f, 1f);
            var ease = u * u * (3f - 2f * u);
            _attacker.SetWorldPosition(Vector2.Lerp(Vector2.Lerp(_attackFrom, _attackTargetWorld, 0.22f), _attackFrom, ease));
        }

        if (_attackElapsed >= total)
            FinishAttack();
    }

    private void ApplyAttackDamage()
    {
        if (_attacker == null || _attackTarget == null)
            return;

        var killed = _attackDamage >= _attackTarget.Hp;
        _attackTarget.TakeDamage(_attackDamage);
        _attackTarget.Flash(killed ? new Vector3(255f, 240f, 190f) : new Vector3(255f, 118f, 105f), 0.32f);
        AttacksResolved++;
        if (_attacker.IsPlayer)
            PlayerActionsTaken++;

        PlaySfx("SfxHit", 0.8f);
        PushPopup($"-{_attackDamage}{(killed ? "  DEFEATED" : string.Empty)}",
            _attackTarget.GetWorldPosition() + new Vector2(0f, -74f), killed);
        PushEvent(killed
            ? $"{_attacker.DisplayName} defeats {_attackTarget.DisplayName}!"
            : $"{_attacker.DisplayName} hits {_attackTarget.DisplayName} for {_attackDamage}.");
    }

    private void FinishAttack()
    {
        var attacker = _attacker;
        var target = _attackTarget;
        _attacker = null;
        _attackTarget = null;
        _attackDamageApplied = false;
        attacker?.EndStrike();

        if (attacker != null && _map != null)
            attacker.SetWorldPosition(IsoGrid.CellCenter(_map, attacker.X, attacker.Y));

        if (target != null && !target.IsAlive)
        {
            target.SetVisible(false);
            PlaySfx("SfxDeath", 0.65f);
        }

        if (!AnyAlive(false))
        {
            EndBattle(true);
            return;
        }
        if (!AnyAlive(true))
        {
            EndBattle(false);
            return;
        }
        EndUnitTurn();
    }

    // ---- automated player helper (tests / demos) -------------------------
    /// <summary>
    /// Executes one greedy player decision for the active unit: attack if a
    /// target can be reached, otherwise advance toward the nearest enemy, then
    /// attack or wait. Returns false while an animation/turn is resolving.
    /// </summary>
    public bool AutoPlayPlayerTurn()
    {
        if (Phase != TacticalPhase.PlayerPhase || ActiveUnit == null)
            return false;

        if (Step == TacticalStep.SelectingTarget)
            return ConfirmAttackTarget(SelectedTarget);

        if (Step == TacticalStep.ChoosingAction)
        {
            var targets = GetValidTargets(ActiveUnit, ActiveUnit.X, ActiveUnit.Y);
            if (targets.Count > 0 && TryChooseAttack())
                return ConfirmAttackTarget(SelectedTarget);
            return ChooseWait();
        }

        if (Step != TacticalStep.SelectingMove || _navigation == null || _map == null)
            return false;

        var enemyList = _units.Where(u => u.IsAlive && !u.IsPlayer).ToList();
        if (enemyList.Count == 0)
            return false;

        var occupied = BuildOccupied(ActiveUnit);
        var parents = IsoGrid.ReachableCells(_navigation, ActiveUnit.X, ActiveUnit.Y,
            ActiveUnit.Stats.MoveRange, occupied, out var cells);
        var candidates = new List<Point> { new(ActiveUnit.X, ActiveUnit.Y) };
        candidates.AddRange(cells);

        // Prefer a cell from which the unit can strike this turn.
        var attackScore = (Hp: int.MaxValue, Steps: int.MaxValue);
        var attackCell = new Point(ActiveUnit.X, ActiveUnit.Y);
        var foundAttack = false;
        foreach (var cell in candidates)
        {
            var steps = StepsFrom(parents, cell);
            foreach (var enemy in enemyList)
            {
                if (!IsoGrid.InAttackRange(ActiveUnit, cell.X, cell.Y, enemy))
                    continue;
                var score = (enemy.Hp, steps);
                if (!foundAttack || score.CompareTo(attackScore) < 0)
                {
                    foundAttack = true;
                    attackScore = score;
                    attackCell = cell;
                }
            }
        }

        if (!foundAttack)
        {
            // Otherwise move as close as possible to the nearest living enemy.
            var advanceScore = (Dist: int.MaxValue, Steps: int.MaxValue);
            foreach (var cell in candidates)
            {
                var steps = StepsFrom(parents, cell);
                var nearest = enemyList.Min(e => IsoGrid.Manhattan(cell.X, cell.Y, e.X, e.Y));
                var score = (nearest, steps);
                if (score.CompareTo(advanceScore) < 0)
                {
                    advanceScore = score;
                    attackCell = cell;
                }
            }
        }

        if (attackCell.X == ActiveUnit.X && attackCell.Y == ActiveUnit.Y)
        {
            EnterChoosingAction();
            return true;
        }

        return TryBeginPlayerMove(attackCell.X, attackCell.Y);
    }

    // ---- events / audio --------------------------------------------------
    private void PushEvent(string message)
    {
        LastEventMessage = message;
        LastEventAge = 0f;
        EventSerial++;
    }

    private void PushPopup(string text, Vector2 world, bool highlight)
    {
        LastPopupText = text;
        LastPopupWorld = world;
        LastPopupHighlight = highlight;
        PopupSerial++;
    }

    private void PlaySfx(string entityName, float volume)
    {
        if (ContextScene == null)
            return;
        if (!_audioCache.TryGetValue(entityName, out var audio) || audio == null)
        {
            audio = IsoTacticsRuntime.FindEntity(ContextScene, entityName)?.GetComponent<AudioComponent>();
            if (audio != null)
                _audioCache[entityName] = audio;
        }
        if (audio == null)
            return;
        audio.Volume = volume;
        audio.Play();
    }

    // ---- world overlay rendering ----------------------------------------
    // Crisp isometric outlines with a same-hue bloom halo: no fills, no white
    // highlight layers. Every outline is buffered first, then drawn as two soft
    // wide halo passes followed by one saturated core pass.
    private readonly List<(Vector2 A, Vector2 B, float Angle, float Length)> _outlineEdges = new();

    public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
    {
        if (spriteBatch == null)
            return;
        _viewport = spriteBatch.GraphicsDevice.Viewport;
        if (ContextScene?.Context.PlayState != true || !IsInitialized || _map == null || IsBattleOver)
            return;
        if (Phase != TacticalPhase.PlayerPhase || ActiveUnit == null)
            return;

        EnsureOverlayTextures(spriteBatch.GraphicsDevice);

        if (Step == TacticalStep.SelectingMove)
        {
            // Movement zone: vibrant electric-cyan outline along terrain edges.
            var region = new HashSet<Point>(_moveCells) { new Point(ActiveUnit.X, ActiveUnit.Y) };
            DrawRegionOutline(spriteBatch, region, new Color(0.16f, 0.72f, 1f), 2.2f, terrainOnly: true, bloom: 0.9f);

            // Attack range footprint from the hovered destination tile (or the
            // unit's tile when the cursor is elsewhere): saturated coral outline.
            var preview = new Point(CursorX, CursorY);
            var hazardX = ActiveUnit.X;
            var hazardY = ActiveUnit.Y;
            if (preview.X == ActiveUnit.X && preview.Y == ActiveUnit.Y || _moveCells.Contains(preview))
            {
                hazardX = preview.X;
                hazardY = preview.Y;
            }
            var attackRegion = BuildAttackRangeRegion(ActiveUnit, hazardX, hazardY);
            DrawRegionOutline(spriteBatch, attackRegion, new Color(1f, 0.36f, 0.12f), 2.2f, bloom: 0.9f);

            // Path preview: brightest aqua outline around just the route.
            if (_pathPreview.Count > 0)
            {
                var pathRegion = new HashSet<Point>(_pathPreview) { new Point(ActiveUnit.X, ActiveUnit.Y) };
                DrawRegionOutline(spriteBatch, pathRegion, new Color(0.15f, 1f, 0.74f), 3.0f, bloom: 1f);
            }
        }
        else if (Step == TacticalStep.ChoosingAction)
        {
            // Action menu: full-strength coral attack footprint around the unit.
            var attackRegion = BuildAttackRangeRegion(ActiveUnit, ActiveUnit.X, ActiveUnit.Y);
            DrawRegionOutline(spriteBatch, attackRegion, new Color(1f, 0.36f, 0.12f), 2.3f, bloom: 1f);
        }
        else if (Step == TacticalStep.SelectingTarget)
        {
            var attackRegion = BuildAttackRangeRegion(ActiveUnit, ActiveUnit.X, ActiveUnit.Y);
            DrawRegionOutline(spriteBatch, attackRegion, new Color(1f, 0.36f, 0.12f), 2.0f, bloom: 0.75f);

            foreach (var target in _availableTargets)
            {
                if (!target.IsAlive)
                    continue;
                var selected = ReferenceEquals(target, SelectedTarget);
                var cell = new HashSet<Point> { new Point(target.X, target.Y) };
                DrawRegionOutline(spriteBatch, cell, new Color(1f, 0.26f, 0.10f),
                    selected ? 2.9f : 2.2f, bloom: selected ? 1f : 0.8f);
            }
        }

        // Cursor tile selector: one hollow diamond, saturated gold/teal/coral
        // with a gentle breathing bloom.
        float cr = 1f, cg = 0.80f, cb = 0.20f;
        if (Step == TacticalStep.SelectingTarget)
        {
            cr = 1f; cg = 0.30f; cb = 0.14f;
        }
        else if (Step == TacticalStep.ChoosingAction)
        {
            cr = 0.18f; cg = 1f; cb = 0.90f;
        }
        else if (TargetPreviewUnit != null && TargetPreviewUnit.IsAlive)
        {
            cr = 1f; cg = 0.36f; cb = 0.18f;
        }

        var cursorBloom = 0.72f + 0.28f * (0.5f + 0.5f * MathF.Sin(_animTime * 6f));
        DrawRegionOutline(spriteBatch, new HashSet<Point> { new Point(CursorX, CursorY) },
            new Color(cr, cg, cb), 3.0f, bloom: cursorBloom);
    }

    private bool IsTerrainEdge(Point cell)
    {
        if (_map == null)
            return true;
        if (cell.X < 0 || cell.Y < 0 || cell.X >= _map.Width || cell.Y >= _map.Height)
            return true;
        return _map.IsCellColliderSolid(cell.X, cell.Y);
    }

    /// <summary>
    /// Attack-range footprint for the coral boundary outline: every in-bounds
    /// cell inside the unit's attack band (Manhattan distance, matching
    /// combat targeting in <see cref="IsoGrid.InAttackRange"/>). Cells closer
    /// than <c>AttackRangeMin</c> are excluded, so minimum-range units no
    /// longer paint too-close tiles.
    /// </summary>
    public HashSet<Point> BuildAttackRangeRegion(TacticalUnit attacker, int fromX, int fromY)
    {
        var region = new HashSet<Point>();
        if (_map == null)
            return region;
        var minRange = Math.Max(1, attacker.Stats.AttackRangeMin);
        var maxRange = Math.Max(minRange, attacker.Stats.AttackRangeMax);
        for (var y = 0; y < _map.Height; y++)
        {
            for (var x = 0; x < _map.Width; x++)
            {
                var distance = IsoGrid.Manhattan(x, y, fromX, fromY);
                if (distance >= minRange && distance <= maxRange)
                    region.Add(new Point(x, y));
            }
        }
        return region;
    }

    private void DrawRegionOutline(SpriteBatch sb, HashSet<Point> region, Color color, float thickness, bool terrainOnly = false, float bloom = 1f)
    {
        if (_pixelLine == null || _map == null || region.Count == 0)
            return;

        _outlineEdges.Clear();
        bool IsOpenEdge(Point neighbor) => terrainOnly ? IsTerrainEdge(neighbor) : !region.Contains(neighbor);

        void AddEdge(Vector2 a, Vector2 b)
        {
            var delta = b - a;
            var length = delta.Length();
            if (length <= 0.001f)
                return;
            _outlineEdges.Add((a, b, MathF.Atan2(delta.Y, delta.X), length));
        }

        var half = _map.TileSize * 0.5f;
        foreach (var cell in region)
        {
            var c = IsoGrid.CellCenter(_map, cell.X, cell.Y);
            var top = new Vector2(c.X, c.Y - half);
            var right = new Vector2(c.X + half, c.Y);
            var bottom = new Vector2(c.X, c.Y + half);
            var left = new Vector2(c.X - half, c.Y);

            // Each diamond edge is shared with one logical 4-neighbour:
            // (x+1,y) down-right, (x,y+1) down-left, (x-1,y) up-left, (x,y-1) up-right.
            if (IsOpenEdge(new Point(cell.X + 1, cell.Y)))
                AddEdge(right, bottom);
            if (IsOpenEdge(new Point(cell.X, cell.Y + 1)))
                AddEdge(bottom, left);
            if (IsOpenEdge(new Point(cell.X - 1, cell.Y)))
                AddEdge(left, top);
            if (IsOpenEdge(new Point(cell.X, cell.Y - 1)))
                AddEdge(top, right);
        }

        if (_outlineEdges.Count == 0)
            return;

        var strength = Math.Clamp(bloom, 0f, 1.25f);
        if (strength > 0.01f)
        {
            // Same-hue bloom: wide faint halo, then a tighter brighter halo.
            DrawEdgePass(sb, color, thickness * 4.2f, 0.12f * strength);
            DrawEdgePass(sb, color, thickness * 2.1f, 0.22f * strength);
        }
        DrawEdgePass(sb, color, thickness, 1f);
    }

    private void DrawEdgePass(SpriteBatch sb, Color color, float thickness, float alpha)
    {
        if (_pixelLine == null)
            return;
        var tint = alpha >= 0.999f ? color : color * Math.Clamp(alpha, 0f, 1f);
        foreach (var edge in _outlineEdges)
        {
            sb.Draw(_pixelLine, edge.A, null, tint, edge.Angle, new Vector2(0f, 0.5f),
                new Vector2(edge.Length, thickness), SpriteEffects.None, 0f);
        }
    }

    private void EnsureOverlayTextures(GraphicsDevice device)
    {
        if (_pixelLine != null)
            return;
        _pixelLine = new Texture2D(device, 1, 1);
        _pixelLine.SetData(new[] { Color.White });
    }
}
