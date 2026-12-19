#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Vector3 = Microsoft.Xna.Framework.Vector3;

/// <summary>
/// Scene controller for the Card Roguelite vertical slice: title -> branching
/// graph run map -> card battles / rest / treasure -> boss -> victory or defeat.
/// Content rows come from the Cards/Enemies/Relics databases; the run map is
/// the run_map.graph asset; combat effects resolve through CardEffectSystem;
/// play sequencing rides the battle_flow timeline; seeding comes from the
/// run_seed noise asset; visuals use AnimTree/Animation, ShaderComponent,
/// drag-and-drop and Audio.
/// </summary>
public class CardRogueliteGame : ScriptComponent
{
    private float FrameDt => DeltaTime;

    public CardBattleState? Battle { get; private set; }
    public string Screen { get; private set; } = "Title";
    public int RunSeed { get; private set; }
    public int RunNumber { get; private set; }
    public string RelicRow { get; private set; } = string.Empty;
    public string CurrentRoomId { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public int HandCount { get; private set; }
    public int Hp => _hp;
    public int MaxHp => _maxHp;
    public int CardsPlayed => _cardsPlayed;
    public IReadOnlyList<string> Deck => _deck;
    public IReadOnlyList<string> RewardChoices => _rewardChoices;

    private GameScene? _scene;
    private NoiseComponent? _noise;
    private GraphComponent? _mapGraphComponent;
    private TimelineComponent? _timeline;
    private CardEffectQueueComponent? _queue;
    private StateComponent? _heroState;
    private GameObject? _hero;
    private GameObject? _enemy;
    private GameObject? _bossAura;
    private TransformComponent? _heroTransform;
    private TransformComponent? _enemyTransform;
    private TransformComponent? _bossAuraTransform;
    private ShaderComponent? _heroShader;
    private ShaderComponent? _enemyShader;
    private SpriteComponent? _enemySprite;
    private AnimationComponent? _enemyAnimation;
    private GameObject? _canvasGo;

    private readonly Vector2 _heroBasePos = new(-170f, -10f);
    private Vector2 _enemyBasePos = new(170f, -10f);
    private float _enemyWorldSize = 76f;

    private readonly List<string> _deck = new();
    private int _maxHp = CardRogueliteRun.StartMaxHp;
    private int _hp = CardRogueliteRun.StartMaxHp;
    private int _cardsPlayed;
    private int _rewardPicks;
    private float _time;

    private bool _busy;
    private float _busyTimer;
    private bool _cardImpactDone;
    private bool _pendingCardFinish;
    private CardDataComponent? _activeCard;
    private string _activeCardRow = string.Empty;
    private CardEffectResult? _pendingResult;
    private bool _pendingResolution;

    private bool _enemyResolved;
    private bool _pendingEnemyFinish;
    private EnemyTurnResult? _lastEnemyResult;

    private float _enemyFlash;
    private float _heroHitFlash;
    private float _heroLunge;
    private float _enemyLunge;
    private float _heroStateTimer;

    private string _combatLog = string.Empty;
    private string _queuedAction = string.Empty;
    private string _pendingRewardRow = string.Empty;
    private string _pendingDropRow = string.Empty;

    private bool _rewardFromTreasure;
    private readonly List<string> _rewardChoices = new();
    private readonly List<CardView> _handViews = new();
    private readonly List<CardView> _rewardViews = new();

    // doc 35 sec.6.5: keyboard/gamepad hand navigation. MIGRATED to the engine
    // focus API (sec.3.4): the selection index now MIRRORS the canvas's
    // FocusedElement (hand cards carry UIFocusTargetComponents; arrows/d-pad
    // and hover sync come from the engine), so CardView renders the lift/glow
    // highlight from the same source of truth. -1 = no selection.
    private int _handSelection = -1;

    /// <summary>The focused reward card (engine focus), picked by Confirm on the Reward screen.</summary>
    private string _focusedRewardRow = string.Empty;

    // doc 35 sec.8: the template's shell overlay (RogueliteShell on "Shell").
    private RogueliteShell? _shell;

    // doc 35 sec.6.5: per-frame HUD nodes are resolved once by name and then
    // cached; the combat layout pass runs every frame and must not walk the
    // scene hierarchy per lookup.
    private readonly Dictionary<string, GameObject?> _hudEntities = new(StringComparer.Ordinal);
    private EnemyDataComponent? _combatEnemyRow;
    private RelicDataComponent? _relicRowCache;
    private string _relicRowCacheKey = "\u0000unset";

    private sealed class PendingCardSpawn
    {
        public string Name = string.Empty;
        public CardDataComponent Card = null!;
        public bool IsReward;
        public int HandIndex;
        public int RewardSlot;
        public int Version;
    }

    private readonly List<PendingCardSpawn> _pendingCardSpawns = new();
    private readonly List<GameObject> _pendingCardDestroys = new();
    private int _handViewVersion;
    private int _rewardViewVersion;
    private bool _canvasRefreshPending;

    private readonly List<MapRoom> _rooms = new();
    private readonly List<(string From, string To)> _edges = new();
    private readonly HashSet<string> _visited = new();

    private sealed class MapRoom
    {
        public string Id = string.Empty;
        public string Title = string.Empty;
        public string Kind = "battle";
        public string Encounter = string.Empty;
        public int Floor;
        public int Column;
    }

    public override void Start()
    {
        IsActive = true;
        _scene = gameObject?.ContextScene;
        if (_scene == null)
            return;

        var gameGo = gameObject!;
        _noise = gameGo.GetComponent<NoiseComponent>();
        _mapGraphComponent = gameGo.GetComponent<GraphComponent>();
        _timeline = gameGo.GetComponent<TimelineComponent>();
        _queue = gameGo.GetComponent<CardEffectQueueComponent>();

        _canvasGo = RogueliteUi.FindEntity(_scene, "UICanvas");
        if (_canvasGo?.GetComponent<UICanvasComponent>() is { } canvas)
        {
            // doc 35 sec.3.4: the game canvas owns focus navigation - hand and
            // reward cards carry UIFocusTargetComponents, and the authored
            // buttons become keyboard/gamepad navigable through the engine
            // focus API (no authored Navigate actions needed).
            canvas.FocusNavigationEnabled = true;
        }
        _shell = RogueliteUi.FindEntity(_scene, "Shell")?.GetComponent<RogueliteShell>();
        _hero = RogueliteUi.FindEntity(_scene, "Hero");
        _enemy = RogueliteUi.FindEntity(_scene, "Enemy");
        _bossAura = RogueliteUi.FindEntity(_scene, "BossAura");
        _heroTransform = _hero?.GetComponent<TransformComponent>();
        _enemyTransform = _enemy?.GetComponent<TransformComponent>();
        _bossAuraTransform = _bossAura?.GetComponent<TransformComponent>();
        _heroState = _hero?.GetComponent<StateComponent>();
        _heroShader = _hero?.GetComponent<ShaderComponent>();
        _enemyShader = _enemy?.GetComponent<ShaderComponent>();
        _enemySprite = _enemy?.GetComponent<SpriteComponent>();
        _enemyAnimation = _enemy?.GetComponent<AnimationComponent>();

        foreach (var entity in AllEntities())
        {
            var button = entity.GetComponent<RogueliteButton>();
            if (button != null)
            {
                button.Controller = this;
                // Plan 34 Phase 3 colour normalization: the resting button tint
                // is authored on the scene sprite in the 0-255 byte contract
                // (255,255,255 over the kit button chrome); the built-in button
                // state machine adopts it as its base tint.
            }

            // Doc 35 sec.3.4: the template's pointer-driven game buttons stay
            // OUT of the canvas focus set, so keyboard focus walks exactly the
            // hand/reward card fan (the shell overlay owns menu navigation).
            if (entity.GetComponent<ButtonComponent>() is { } gameButton)
                gameButton.IsFocusable = false;

            var label = entity.GetComponent<LabelComponent>();
            if (label != null)
            {
                label.isEnabled = false; // labels are presentation-only; never steal pointer input
                var displayFont = string.Equals(entity.Name, "TitleHeadingLabel", StringComparison.Ordinal)
                    || string.Equals(entity.Name, "MapTitleLabel", StringComparison.Ordinal)
                    || string.Equals(entity.Name, "EnemyNameLabel", StringComparison.Ordinal)
                    || string.Equals(entity.Name, "RewardTitleLabel", StringComparison.Ordinal)
                    || string.Equals(entity.Name, "ResultTitleLabel", StringComparison.Ordinal)
                    || entity.Name.StartsWith("MapNodeTitle_", StringComparison.Ordinal);
                var fontPath = displayFont ? RogueliteUi.DisplayFont : RogueliteUi.BodyFont;
                if (!string.Equals(label.FontAssetPath, fontPath, StringComparison.Ordinal))
                    label.FontAssetPath = fontPath;

                // doc 35 sec. 3.3: tracking at config time (engine applies it
                // to the SpriteFont once at load) instead of a per-frame walk.
                RogueliteUi.ApplyTracking(label);
            }
        }

        LoadMapGraph();
        ShowScreen("Title");
    }

    private IEnumerable<GameObject> AllEntities()
    {
        if (_scene == null)
            yield break;

        foreach (var entity in _scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;
            yield return entity;
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null)
                    yield return child;
            }
        }
    }

    // ---------------------------------------------------------------- input intents

    public void OnUiAction(string action)
    {
        _queuedAction = action ?? string.Empty;
    }

    public bool CanInteractWithHand(CardView view) => Screen == "Combat" && !_busy;

    public void OnCardDragDropped(CardView view)
    {
        if (Screen != "Combat" || _busy)
            return;

        var target = view.Drag?.LastDropTarget;
        if (target != null && string.Equals(target.Name, "PlayZone", StringComparison.Ordinal))
            _pendingDropRow = view.CardRow;
    }

    public void OnRewardCardClicked(CardView view)
    {
        if (Screen == "Reward")
            _pendingRewardRow = view.CardRow;
    }

    // ------------------------------------------------ shell integration (doc 35 sec.8)

    /// <summary>True while a card/enemy resolution animates; the shell refuses to open mid-timeline.</summary>
    public bool Busy => _busy;

    /// <summary>Confirmed shell restart: starts a fresh run (explicit confirmation already happened).</summary>
    public void ShellRestartRun() => StartNewRun();

    /// <summary>Confirmed shell quit: abandons the run and returns to the title screen.</summary>
    public void ShellQuitToTitle()
    {
        StartNewRun();
        ShowScreen("Title");
    }

    /// <summary>
    /// Doc 35 sec.3.4 adoption: hand/reward cards carry UIFocusTargetComponents,
    /// so the engine's directional navigation and hover-to-focus sync own the
    /// selection; this mirrors the focused card into the template's selection
    /// index (and its lift/glow highlight) instead of stepping a local index.
    /// </summary>
    private void SyncHandSelectionWithFocus()
    {
        var focused = _canvasGo?.GetComponent<UICanvasComponent>()?.FocusedElement?.gameObject;
        if (focused == null)
            return;

        var view = focused.GetComponent<CardView>();
        if (view == null)
            return;

        if (view.IsReward)
        {
            if (Screen == "Reward")
                _focusedRewardRow = view.CardRow;
            return;
        }

        if (Screen != "Combat" || _busy)
            return;

        if (_handSelection != view.HandIndex)
        {
            _handSelection = view.HandIndex;
            RogueliteUi.PlaySfx(_scene, "SfxClick");
            ApplyHandSelection();
        }
    }

    // ------------------------------------------------ hand selection (keyboard/gamepad)

    /// <summary>Plays the selected card through the same drop pipeline as drag-drop.</summary>
    private void SubmitHandSelection()
    {
        var hand = Battle?.Hand;
        if (hand == null || _handSelection < 0 || _handSelection >= hand.Count)
            return;
        _pendingDropRow = hand[_handSelection];
    }

    private void ApplyHandSelection()
    {
        for (var i = 0; i < _handViews.Count; i++)
            _handViews[i]?.SetSelected(i == _handSelection);
    }

    private void ClearHandSelection()
    {
        if (_handSelection < 0)
            return;
        _handSelection = -1;
        ApplyHandSelection();
    }

    // Timeline GameEvent callbacks (battle_flow.timeline)
    public void OnTimelineCardImpact()
    {
        if (Screen != "Combat" || _cardImpactDone)
            return;

        _cardImpactDone = true;
        _enemyFlash = 1f;
        var result = _pendingResult;
        if (result != null)
        {
            _combatLog = BuildCardSummary(_activeCard, result);
            if (result.Healed > 0)
                RogueliteUi.PlaySfx(_scene, "SfxHeal");
            else if (result.BlockGained > 0 && result.TotalDamage == 0 && result.DamageBlockedByEnemy == 0)
                RogueliteUi.PlaySfx(_scene, "SfxBlock");
            else if (result.TotalDamage > 0 || result.DamageBlockedByEnemy > 0)
            {
                RogueliteUi.PlaySfx(_scene, "SfxEnemyHit");
                RogueliteUi.PlaySfx(_scene, "SfxHit");
            }
            else
                RogueliteUi.PlaySfx(_scene, "SfxCardPlay");
        }
        UpdateCombatUi();
    }

    public void OnTimelineCardFinish()
    {
        _pendingCardFinish = true;
    }

    public void OnTimelineEnemyImpact()
    {
        if (Screen != "Combat" || Battle == null || _enemyResolved)
            return;

        _enemyResolved = true;
        var enemy = CombatEnemyRow();
        var result = Battle.ResolveEnemyTurn(enemy);
        _lastEnemyResult = result;
        _enemyLunge = 0.22f;
        if (result.DamageToPlayer > 0)
        {
            _heroHitFlash = 1f;
            _heroStateTimer = 0.28f;
            SetHeroState("hit");
            RogueliteUi.PlaySfx(_scene, "SfxHit");
        }
        if (result.BlockGained > 0)
            RogueliteUi.PlaySfx(_scene, "SfxBlock");
        if (result.PoisonDamage > 0)
            RogueliteUi.PlaySfx(_scene, "SfxEnemyHit");
        if (result.EnragedNow)
            OnBossEnraged();

        _combatLog = result.Summary;
        UpdateCombatUi();
    }

    public void OnTimelineEnemyFinish()
    {
        _pendingEnemyFinish = true;
    }

    // CardEffectSystem callback (same frame the queue drains)
    public void OnCardEffectResolved(CardDataComponent card, CardEffectResult result)
    {
        _pendingResult = result;
        _pendingResolution = true;
    }

    // ---------------------------------------------------------------- frame loop

    public override void Update()
    {
        if (!IsActive)
            return;

        _scene ??= gameObject?.ContextScene;
        if (_scene == null)
            return;

        // doc 35 sec. 3.3: font tracking is now applied at label-config/font-
        // load time (RogueliteUi.ApplyTracking -> engine load pass); no
        // per-frame font traversal here anymore.
        var dt = FrameDt;

        var paused = RogueliteShell.IsPaused(_scene);

        if (!string.IsNullOrEmpty(_queuedAction) && !paused)
        {
            var action = _queuedAction;
            _queuedAction = string.Empty;
            HandleUiAction(action);
        }

        if (_scene.Context?.PlayState == true && !RogueliteShell.IsPaused(_scene))
        {
            SyncHandSelectionWithFocus();

            if (Input.WasPressed("Restart"))
            {
                // Doc 35 sec.8: restart is confirmed through the shell's
                // focus-navigable confirm screen (or a second R press) - no
                // auto-restart loops.
                if (Screen != "Title")
                    _shell?.OpenRestartConfirm();
            }
            else if (Input.WasPressed("Confirm"))
            {
                if (Screen == "Title" || Screen == "Result")
                    StartNewRun();
                else if (Screen == "Combat" && !_busy)
                    SubmitHandSelection();
                else if (Screen == "Reward" && !string.IsNullOrEmpty(_focusedRewardRow))
                    _pendingRewardRow = _focusedRewardRow;
            }
            else if (Input.WasPressed("EndTurn"))
            {
                if (Screen == "Combat")
                    RequestEndTurn();
            }
            else if (Screen == "Combat" && string.IsNullOrEmpty(_pendingDropRow) && TryGetHotkeySlot(out var hotkeySlot))
            {
                // Number keys 1-8 (and 0 for a 9th card) play the matching
                // left-to-right hand card through the same path as drag-drop.
                var hand = Battle?.Hand;
                if (hand != null && hotkeySlot >= 0 && hotkeySlot < hand.Count)
                    _pendingDropRow = hand[hotkeySlot];
            }
        }

        // Doc 35 sec.8: nothing resolves while the shell overlay owns the
        // scene (intents queue up and drain on resume).
        if (!paused)
        {
            if (Screen == "Reward" && !string.IsNullOrEmpty(_pendingRewardRow))
            {
                var chosen = _pendingRewardRow;
                _pendingRewardRow = string.Empty;
                CompleteRewardPick(chosen);
            }

            if (Screen == "Combat" && !string.IsNullOrEmpty(_pendingDropRow))
            {
                var row = _pendingDropRow;
                _pendingDropRow = string.Empty;
                TryPlayCard(row);
            }

            if (Screen == "Combat" && _pendingResolution)
                ProcessCardResolution();

            if (Screen == "Combat" && _busy && _activeCard != null)
            {
                _busyTimer += dt;
                if (!_cardImpactDone && _busyTimer >= 0.5f)
                    OnTimelineCardImpact();
                if (_pendingCardFinish || _busyTimer >= 0.9f)
                    CompleteCardPlay();
            }
            else if (Screen == "Combat" && _busy && _activeCard == null)
            {
                _busyTimer += dt;
                if (!_enemyResolved && _busyTimer >= 0.45f)
                    OnTimelineEnemyImpact();
                if (_enemyResolved && (_pendingEnemyFinish || _busyTimer >= 0.85f))
                    CompleteEnemyTurn();
            }
        }

        UpdateVisuals(dt);
    }

    // ---------------------------------------------------------------- screens & flow

    private void ShowScreen(string screen)
    {
        if (screen != "Title" && screen != "Map" && screen != "Combat" && screen != "Reward" && screen != "Result")
            screen = "Title";
        Screen = screen;

        RogueliteUi.SetUiTreeVisible(_scene, "TitleRoot", screen == "Title");
        RogueliteUi.SetUiTreeVisible(_scene, "MapRoot", screen == "Map");
        RogueliteUi.SetUiTreeVisible(_scene, "CombatRoot", screen == "Combat");
        RogueliteUi.SetUiTreeVisible(_scene, "RewardRoot", screen == "Reward");
        RogueliteUi.SetUiTreeVisible(_scene, "ResultRoot", screen == "Result");

        var combat = screen == "Combat";
        SetActorVisible(_heroTransform, combat);
        SetActorVisible(_enemyTransform, combat);
        SetActorVisible(_bossAuraTransform, combat && (Battle?.EnemyIsBoss ?? false));

        if (!combat)
        {
            ClearHandSelection();
            DestroyCardViews(_handViews);
            HandCount = 0;
        }
        if (screen != "Reward")
        {
            DestroyCardViews(_rewardViews);
            _focusedRewardRow = string.Empty;
        }

        if (screen == "Map")
            RefreshMapUi();
        else if (screen == "Combat")
            UpdateCombatUi();
        else if (screen == "Reward")
            RefreshRewardUi();
        else if (screen == "Result")
            RefreshResultUi();
        else if (screen == "Title")
            RefreshTitleUi();
    }

    private static void SetActorVisible(TransformComponent? transform, bool visible)
    {
        if (transform == null)
            return;
        transform.ScaleX = visible ? 1f : 0f;
        transform.ScaleY = visible ? 1f : 0f;
    }

    private void RefreshTitleUi()
    {
        RogueliteUi.SetText(_scene, "TitleHeadingLabel", "ARCANE SPIRE");
        RogueliteUi.SetText(_scene, "TitleSubtitleLabel", "A compact deckbuilding roguelite");
        RogueliteUi.SetText(_scene, "StartRunLabel", "START RUN");
        RogueliteUi.SetText(_scene, "TitleFooterLabel",
            "16 CARDS  |  4 FOES  |  6 ROOMS  |  1 RELIC");
        RogueliteUi.SetText(_scene, "TitleControlsLabel",
            "Drag a card into the arena or press [1]-[8].\n" +
            "Cards cost Energy. End Turn with [E] or click.\n" +
            "Rest at campfires, loot vaults, and beat the Lich King.");

        RogueliteUi.SetLabelStyle(_scene, "TitleHeadingLabel", 84f, RogueliteUi.AccentGold);
        RogueliteUi.SetLabelStyle(_scene, "TitleSubtitleLabel", 48f, RogueliteUi.TextSoft);
        RogueliteUi.SetLabelStyle(_scene, "StartRunLabel", 48f, RogueliteUi.TextOnButton);
        RogueliteUi.SetLabelStyle(_scene, "TitleControlsLabel", 48f, RogueliteUi.TextPrimary);
        RogueliteUi.SetLabelStyle(_scene, "TitleFooterLabel", 48f, RogueliteUi.TextMuted);
    }

    private void StartNewRun()
    {
        RunNumber = CardRogueliteRun.NextRunNumber();
        RunSeed = NextSeed(0);
        _maxHp = CardRogueliteRun.StartMaxHp;
        _hp = _maxHp;
        _deck.Clear();
        _deck.AddRange(CardRogueliteRun.StarterDeck);
        RelicRow = string.Empty;
        CurrentRoomId = string.Empty;
        _visited.Clear();
        _rewardPicks = 0;
        _cardsPlayed = 0;
        _busy = false;
        _activeCard = null;
        _pendingResult = null;
        _pendingResolution = false;
        _pendingCardFinish = false;
        _enemyResolved = false;
        _pendingEnemyFinish = false;
        _lastEnemyResult = null;
        _lastEnemyDefeatedTitle = string.Empty;
        _combatLog = string.Empty;
        Battle = null;

        // doc 35 sec.6.5: a new run must not inherit stale pending state -
        // drop/reward intents queued in the input pass of the previous run
        // would otherwise fire in the next combat/reward screen.
        _queuedAction = string.Empty;
        _pendingDropRow = string.Empty;
        _pendingRewardRow = string.Empty;
        _rewardFromTreasure = false;
        _rewardChoices.Clear();
        _pendingCardSpawns.Clear();
        _cardImpactDone = false;
        _handSelection = -1;
        _combatEnemyRow = null;
        Message = "Choose a room on the map. Defeat the Lich King to win.";
        _timeline?.Stop();
        ShowScreen("Map");
    }

    private string _lastEnemyDefeatedTitle = string.Empty;

    private void LoadMapGraph()
    {
        _rooms.Clear();
        _edges.Clear();

        if (_mapGraphComponent != null && _mapGraphComponent.TryGetGraph(out var graph, _scene?.Context) && graph != null)
        {
            foreach (var node in graph.Nodes)
            {
                _rooms.Add(new MapRoom
                {
                    Id = node.Id,
                    Title = ReadProp(node, "title", node.Id),
                    Kind = ReadProp(node, "kind", "battle").ToLowerInvariant(),
                    Encounter = ReadProp(node, "encounter", string.Empty),
                    Floor = ReadPropInt(node, "floor", 0),
                    Column = ReadPropInt(node, "col", 0),
                });
            }

            foreach (var edge in graph.Edges)
                _edges.Add((edge.FromNode, edge.ToNode));
        }
    }

    private static string ReadProp(GraphNode node, string key, string fallback)
    {
        if (node.Properties == null || !node.Properties.TryGetValue(key, out var value) || value == null)
            return fallback;
        return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? fallback;
    }

    private static int ReadPropInt(GraphNode node, string key, int fallback)
    {
        var raw = ReadProp(node, key, string.Empty);
        return int.TryParse(raw, out var parsed) ? parsed : fallback;
    }

    private List<MapRoom> AvailableRooms()
    {
        var result = new List<MapRoom>();
        if (string.IsNullOrEmpty(CurrentRoomId))
        {
            foreach (var room in _rooms)
            {
                if (!_edges.Any(edge => string.Equals(edge.To, room.Id, StringComparison.Ordinal)))
                    result.Add(room);
            }
        }
        else
        {
            foreach (var room in _rooms)
            {
                if (_edges.Any(edge =>
                    string.Equals(edge.From, CurrentRoomId, StringComparison.Ordinal) &&
                    string.Equals(edge.To, room.Id, StringComparison.Ordinal)))
                {
                    result.Add(room);
                }
            }
        }
        return result;
    }

    private void HandleUiAction(string action)
    {
        if (string.IsNullOrWhiteSpace(action))
            return;

        if (string.Equals(action, "start", StringComparison.OrdinalIgnoreCase))
        {
            if (Screen == "Title")
                StartNewRun();
        }
        else if (string.Equals(action, "restart", StringComparison.OrdinalIgnoreCase))
        {
            StartNewRun();
        }
        else if (string.Equals(action, "end_turn", StringComparison.OrdinalIgnoreCase))
        {
            if (Screen == "Combat")
                RequestEndTurn();
        }
        else if (action.StartsWith("map:", StringComparison.OrdinalIgnoreCase))
        {
            if (Screen != "Map")
                return;
            var roomId = action.Substring(4);
            var room = _rooms.Find(candidate => string.Equals(candidate.Id, roomId, StringComparison.OrdinalIgnoreCase));
            if (room == null)
                return;
            if (!AvailableRooms().Any(candidate => string.Equals(candidate.Id, room.Id, StringComparison.Ordinal)))
                return;
            EnterRoom(room);
        }
    }

    private void EnterRoom(MapRoom room)
    {
        CurrentRoomId = room.Id;
        _visited.Add(room.Id);
        Message = string.Empty;

        switch (room.Kind)
        {
            case "rest":
                ResolveRest();
                break;
            case "treasure":
                ResolveTreasure();
                break;
            default:
                BeginCombat(room);
                break;
        }
    }

    private void ResolveRest()
    {
        var heal = Math.Max(4, (int)Math.Ceiling(_maxHp * 0.3f));
        var before = _hp;
        _hp = Math.Min(_maxHp, _hp + heal);
        var healed = _hp - before;
        Message = healed > 0
            ? $"Campfire: you rest by the embers and recover {healed} HP."
            : "Campfire: the embers are warm, but you are already at full health.";
        RogueliteUi.PlaySfx(_scene, "SfxHeal");
        ShowScreen("Map");
    }

    private void ResolveTreasure()
    {
        if (string.IsNullOrEmpty(RelicRow))
        {
            RelicRow = "EmberIdol";
            Message = "Cursed Vault: claimed the Ember Idol (+1 Energy on turn 1)!";
            RogueliteUi.PlaySfx(_scene, "SfxHeal");
        }
        else
        {
            Message = "Cursed Vault: a cache of forgotten techniques!";
        }
        OpenReward(fromTreasure: true);
    }

    // ---------------------------------------------------------------- map UI

    private void RefreshMapUi()
    {
        if (_scene == null)
            return;

        var available = new HashSet<string>(AvailableRooms().Select(room => room.Id), StringComparer.Ordinal);
        foreach (var room in _rooms)
        {
            var node = RogueliteUi.FindEntity(_scene, "MapNode_" + room.Id);
            if (node == null)
                continue;

            var availableHere = available.Contains(room.Id);
            var visited = _visited.Contains(room.Id);
            var isCurrent = string.Equals(room.Id, CurrentRoomId, StringComparison.Ordinal);

            RogueliteUi.SetText(_scene, "MapNodeTitle_" + room.Id, room.Title);
            var kind = room.Kind.ToUpperInvariant();
            if (isCurrent)
                kind += " | HERE";
            else if (visited)
                kind += " | CLEARED";
            else if (availableHere)
                kind += " | OPEN";
            else
                kind += " | LOCKED";
            RogueliteUi.SetText(_scene, "MapNodeKind_" + room.Id, kind);

            // Doc 35 sec.3.1 migration: locked nodes are disabled buttons, and
            // the built-in button state machine dims disabled buttons to 40%
            // of the sprite tint, so the locked tint is authored pre-divided
            // to render at the designed locked color (92,102,102).
            var nodeTint = isCurrent
                ? new Vector3(255f, 230f, 158f)
                : availableHere ? new Vector3(255f, 255f, 255f)
                : visited ? new Vector3(163f, 179f, 214f)
                : new Vector3(230f, 255f, 255f);
            var sprite = node.GetComponent<SpriteComponent>();
            if (sprite != null)
                sprite.Colour = nodeTint;
            // Doc 35 sec.3.1 migration: no RogueliteButton.BaseTint anymore -- the
            // built-in button state machine derives hover/press/disabled
            // presentation from the live sprite tint above.

            var button = node.GetComponent<ButtonComponent>();
            if (button != null)
                button.isEnabled = availableHere;

            var titleColor = availableHere ? RogueliteUi.TextPrimary
                : isCurrent ? RogueliteUi.AccentGold
                : visited ? RogueliteUi.TextMuted
                : RogueliteUi.TextDim;
            var kindColor = availableHere ? RogueliteUi.AccentCyan
                : isCurrent ? RogueliteUi.AccentGold
                : visited ? RogueliteUi.TextMuted
                : RogueliteUi.TextDim;
            RogueliteUi.SetLabelStyle(_scene, "MapNodeTitle_" + room.Id, 48f, titleColor);
            RogueliteUi.SetLabelStyle(_scene, "MapNodeKind_" + room.Id, 48f, kindColor);
        }

        RogueliteUi.SetText(_scene, "MapTitleLabel", "CHOOSE YOUR PATH");
        RogueliteUi.SetLabelStyle(_scene, "MapTitleLabel", 64f, RogueliteUi.AccentGold);
        RogueliteUi.SetText(_scene, "MapHpLabel",
            $"HP {_hp}/{_maxHp}   |   DECK {_deck.Count}   |   RELIC {RelicNameOrDash()}");
        RogueliteUi.SetLabelStyle(_scene, "MapHpLabel", 48f, RogueliteUi.TextPrimary);
        RogueliteUi.SetText(_scene, "MapProgressLabel",
            $"ROOM {_visited.Count}/{_rooms.Count}   |   CARDS PLAYED {_cardsPlayed}");
        RogueliteUi.SetLabelStyle(_scene, "MapProgressLabel", 48f, RogueliteUi.TextSoft);
        RogueliteUi.SetText(_scene, "MapMessageLabel", Message);
        RogueliteUi.SetLabelStyle(_scene, "MapMessageLabel", 48f, RogueliteUi.AccentGold);
        RogueliteUi.SetText(_scene, "MapTipLabel",
            "Click an OPEN room to travel  |  [E] end turn  |  [R] restart");
        RogueliteUi.SetLabelStyle(_scene, "MapTipLabel", 48f, RogueliteUi.TextMuted);
    }

    // ---------------------------------------------------------------- combat start

    private void BeginCombat(MapRoom room)
    {
        var enemyRow = FindEnemyRow(room.Encounter) ?? AllEnemyRows().FirstOrDefault();
        if (enemyRow == null)
        {
            Message = $"{room.Title}: no enemy row found.";
            ShowScreen("Map");
            return;
        }

        var relic = FindRelicRow(RelicRow);
        var state = new CardBattleState
        {
            PlayerHp = _hp,
            PlayerMaxHp = _maxHp,
            EnemyRowKey = enemyRow.DisplayName,
            EnemyTitle = enemyRow.Title,
            EnemyHp = enemyRow.MaxHp,
            EnemyMaxHp = enemyRow.MaxHp,
            EnemyIsBoss = enemyRow.IsBoss,
            EnemyIsElite = string.Equals(room.Kind, "elite", StringComparison.OrdinalIgnoreCase),
            RelicEnergyBonus = relic?.BonusEnergyFirstTurn ?? 0,
            Deck = new List<string>(_deck),
        };

        var offset = room.Kind switch
        {
            "elite" => 211,
            "boss" => 977,
            _ => StableHash(room.Id) + RunNumber * 3 + 17,
        };
        var shuffled = ShuffleCards(state.Deck, NextSeed(offset));
        state.DrawPile.AddRange(shuffled);
        state.BeginPlayerTurn(firstTurn: true);

        Battle = state;
        _combatEnemyRow = enemyRow;
        _hp = state.PlayerHp;
        _busy = false;
        _busyTimer = 0f;
        _activeCard = null;
        _activeCardRow = string.Empty;
        _pendingResolution = false;
        _pendingCardFinish = false;
        _pendingResult = null;
        _enemyResolved = false;
        _pendingEnemyFinish = false;
        _lastEnemyResult = null;
        _enemyFlash = 0f;
        _heroHitFlash = 0f;
        _heroLunge = 0f;
        _enemyLunge = 0f;
        _heroStateTimer = 0f;
        _lastEnemyDefeatedTitle = enemyRow.Title;
        _timeline?.Stop();

        ConfigureEnemyVisual(enemyRow);
        _combatLog = $"{enemyRow.Title} blocks your path!";
        ShowScreen("Combat");
        SpawnHandViews();
        SetHeroState("idle");
        RogueliteUi.PlaySfx(_scene, "SfxCardDraw");
        UpdateCombatUi();
    }

    private void ConfigureEnemyVisual(EnemyDataComponent enemyRow)
    {
        if (_enemy == null || _enemyTransform == null)
            return;

        var slice = enemyRow.SpriteSlice;
        var altSlice = slice + 1;
        var size = Math.Max(48, enemyRow.WorldSize);
        _enemyWorldSize = size;

        _enemyBasePos = new Vector2(170f, -10f);
        _enemyTransform.Origin = TransformComponent.TransformOrigin.Center;
        _enemyTransform.SizeX = size;
        _enemyTransform.SizeY = size;
        _enemyTransform.ScaleX = 1f;
        _enemyTransform.ScaleY = 1f;
        _enemyTransform.Rotation = 0f;
        _enemyTransform.WorldPosition = _enemyBasePos;

        if (_enemySprite != null)
        {
            _enemySprite.SpriteSheetPath = enemyRow.SpriteSheet;
            _enemySprite.SliceIndex = slice;
            // Plan 34 Phase 3 colour normalization: full-bright is authored on
            // the scene sprite (0-255 contract) - no runtime compensation.
        }

        if (_enemyAnimation != null)
        {
            _enemyAnimation.SpriteSheetPath = enemyRow.SpriteSheet;
            _enemyAnimation.Frames = new List<int> { slice, altSlice };
            _enemyAnimation.Fps = enemyRow.IsBoss ? 2.4f : 3.2f;
            _enemyAnimation.Loop = true;
            _enemyAnimation.Speed = 1f;
            _enemyAnimation.Playing = true;
        }

        if (_enemyShader != null)
        {
            _enemyShader.Color = enemyRow.IsBoss
                ? new Vector4(0.85f, 0.25f, 0.4f, 1f)
                : new Vector4(1f, 0.55f, 0.45f, 1f);
            _enemyShader.Strength = enemyRow.IsBoss ? 0.75f : 0.4f;
            _enemyShader.MarkParametersDirty();
        }

        RogueliteUi.SetShaderFloat(_enemy, "Flash", 0f);

        if (_bossAura != null && _bossAuraTransform != null)
        {
            var auraShader = _bossAura.GetComponent<ShaderComponent>();
            if (auraShader != null)
            {
                auraShader.Color = new Vector4(0.95f, 0.3f, 0.55f, 1f);
                auraShader.Strength = 0.85f;
                auraShader.MarkParametersDirty();
            }
            var auraSprite = _bossAura.GetComponent<SpriteComponent>();
            if (auraSprite != null)
                auraSprite.Colour = new Vector3(255, 235, 245);
            _bossAuraTransform.Origin = TransformComponent.TransformOrigin.Center;
            _bossAuraTransform.SizeX = 200f;
            _bossAuraTransform.SizeY = 200f;
            _bossAuraTransform.WorldPosition = _enemyBasePos;
        }
    }

    // ---------------------------------------------------------------- combat turn flow

    private static bool TryGetHotkeySlot(out int slot)
    {
        slot = -1;
        if (Input.WasPressed(Keys.D1) || Input.WasPressed(Keys.NumPad1)) slot = 0;
        else if (Input.WasPressed(Keys.D2) || Input.WasPressed(Keys.NumPad2)) slot = 1;
        else if (Input.WasPressed(Keys.D3) || Input.WasPressed(Keys.NumPad3)) slot = 2;
        else if (Input.WasPressed(Keys.D4) || Input.WasPressed(Keys.NumPad4)) slot = 3;
        else if (Input.WasPressed(Keys.D5) || Input.WasPressed(Keys.NumPad5)) slot = 4;
        else if (Input.WasPressed(Keys.D6) || Input.WasPressed(Keys.NumPad6)) slot = 5;
        else if (Input.WasPressed(Keys.D7) || Input.WasPressed(Keys.NumPad7)) slot = 6;
        else if (Input.WasPressed(Keys.D8) || Input.WasPressed(Keys.NumPad8)) slot = 7;
        else if (Input.WasPressed(Keys.D9) || Input.WasPressed(Keys.NumPad9)) slot = 8;
        else if (Input.WasPressed(Keys.D0) || Input.WasPressed(Keys.NumPad0)) slot = 9;
        return slot >= 0;
    }

    public void RequestEndTurn()
    {
        if (Screen != "Combat" || _busy || Battle == null || Battle.EnemyDead || Battle.PlayerDead)
            return;

        Battle.EndPlayerTurn();
        DestroyCardViews(_handViews);
        HandCount = 0;
        _handSelection = -1;

        _busy = true;
        _busyTimer = 0f;
        _activeCard = null;
        _activeCardRow = string.Empty;
        _cardImpactDone = false;
        _pendingCardFinish = false;
        _pendingResolution = false;
        _pendingResult = null;
        _enemyResolved = false;
        _pendingEnemyFinish = false;
        _lastEnemyResult = null;

        SetHeroState("idle");
        PlayTimeline("EnemyStrike");
        UpdateCombatUi();
    }

    private void TryPlayCard(string row)
    {
        if (Screen != "Combat" || _busy || Battle == null)
            return;

        var card = CardEffectSystem.FindCardRow(_scene, row);
        if (card == null || !Battle.Hand.Any(handRow => string.Equals(handRow, row, StringComparison.OrdinalIgnoreCase)))
            return;

        if (Battle.Energy < card.Cost)
        {
            _combatLog = $"Not enough energy for {card.Title} (needs {card.Cost}).";
            RogueliteUi.PlaySfx(_scene, "SfxClick");
            UpdateCombatUi();
            return;
        }

        Battle.Energy -= card.Cost;
        Battle.PlayCardFromHand(row);
        _cardsPlayed++;
        HandCount = Battle.Hand.Count;

        _busy = true;
        _busyTimer = 0f;
        _cardImpactDone = false;
        _pendingCardFinish = false;
        _pendingResolution = false;
        _pendingResult = null;
        _activeCard = card;
        _activeCardRow = card.DisplayName;
        _heroLunge = 0.2f;
        _heroStateTimer = 0.3f;

        // doc 35 sec.6.5: incremental sync - only the played slot's view is
        // destroyed; survivors keep their widgets and re-slot in place.
        SpawnHandViews();
        SetHeroState("attack");
        RogueliteUi.PlaySfx(_scene, "SfxCardPlay");
        PlayTimeline("CardPlay");
        _queue?.Pending.Add(new CardPlayRequest { CardRow = card.DisplayName });
        UpdateCombatUi();
    }

    private void PlayTimeline(string chainName)
    {
        if (_timeline == null)
            return;

        if (_timeline.TryGetTimeline(out var timeline, _scene?.Context) && timeline != null)
        {
            var chain = timeline.FindChain(chainName);
            if (chain != null)
            {
                _timeline.ActiveChains.RemoveAll(playback =>
                    string.Equals(playback.ChainName, chain.Name, StringComparison.OrdinalIgnoreCase));
                _timeline.ActiveChains.Add(new TimelineChainPlayback(chain, chain.Name));
                return;
            }
        }

        _timeline.Play(chainName);
    }

    private void ProcessCardResolution()
    {
        _pendingResolution = false;
        if (Screen != "Combat" || Battle == null)
            return;

        if (!string.IsNullOrEmpty(_activeCardRow))
        {
            Battle.DiscardPile.Add(_activeCardRow);
            _activeCardRow = string.Empty;
        }

        var enemyRow = CombatEnemyRow();
        if (Battle.CheckEnrage(enemyRow))
            OnBossEnraged();

        SpawnHandViews();
        UpdateCombatUi();
    }

    private void CompleteCardPlay()
    {
        _busy = false;
        _busyTimer = 0f;
        _activeCard = null;
        _activeCardRow = string.Empty;
        _cardImpactDone = false;
        _pendingCardFinish = false;
        _pendingResolution = false;
        _heroStateTimer = 0f;
        _busyTimer = 0f;
        SetHeroState("idle");

        if (Screen != "Combat" || Battle == null)
            return;

        if (Battle.PlayerDead)
        {
            _hp = 0;
            EnterResult(victory: false);
            return;
        }

        if (Battle.EnemyDead)
        {
            HandleEnemyDefeated();
            return;
        }

        UpdateCombatUi();
    }

    private void CompleteEnemyTurn()
    {
        _busy = false;
        _busyTimer = 0f;
        _pendingEnemyFinish = false;
        _enemyResolved = false;
        _pendingResolution = false;
        _activeCard = null;
        _heroStateTimer = 0f;
        SetHeroState("idle");

        if (Screen != "Combat" || Battle == null)
            return;

        if (Battle.PlayerDead)
        {
            _hp = 0;
            EnterResult(victory: false);
            return;
        }

        if (Battle.EnemyDead)
        {
            HandleEnemyDefeated();
            return;
        }

        Battle.BeginPlayerTurn(firstTurn: false);
        _hp = Battle.PlayerHp;
        SpawnHandViews();
        RogueliteUi.PlaySfx(_scene, "SfxCardDraw");
        UpdateCombatUi();
    }

    private void HandleEnemyDefeated()
    {
        if (Battle == null)
            return;

        var wasBoss = Battle.EnemyIsBoss;
        var title = Battle.EnemyTitle;
        _hp = Math.Max(1, Battle.PlayerHp);
        _enemyFlash = 1f;
        Battle = null;
        _activeCard = null;
        _busy = false;
        _pendingResolution = false;

        if (wasBoss)
        {
            EnterResult(victory: true);
            return;
        }

        _lastEnemyDefeatedTitle = title;
        Message = $"Defeated {title}! Choose a reward card.";
        OpenReward(fromTreasure: false);
    }

    private void EnterResult(bool victory)
    {
        _busy = false;
        _activeCard = null;
        _pendingResolution = false;
        _pendingCardFinish = false;
        _pendingEnemyFinish = false;
        _enemyResolved = false;
        _timeline?.Stop();

        if (victory)
        {
            _hp = Math.Max(1, _hp);
            RogueliteUi.PlaySfx(_scene, "SfxWin");
        }
        else
        {
            _hp = 0;
            RogueliteUi.PlaySfx(_scene, "SfxLose");
        }
        _resultVictory = victory;
        Battle = null;
        ShowScreen("Result");
    }

    private bool _resultVictory;

    private void RefreshResultUi()
    {
        if (_scene == null)
            return;

        RogueliteUi.SetText(_scene, "ResultTitleLabel", _resultVictory ? "VICTORY" : "DEFEAT");
        RogueliteUi.SetLabelStyle(_scene, "ResultTitleLabel", 80f,
            _resultVictory ? RogueliteUi.AccentGold : RogueliteUi.AccentRed);
        RogueliteUi.SetText(_scene, "RestartButtonLabel", "NEW RUN");
        RogueliteUi.SetLabelStyle(_scene, "RestartButtonLabel", 48f, RogueliteUi.TextOnButton);

        var lines = _resultVictory
            ? "The Lich King falls. The Spire is silent."
            : "The Spire claims another wanderer.";
        var stats =
            $"{lines}\n" +
            $"Rooms cleared: {_visited.Count}/{_rooms.Count}   |   Cards played: {_cardsPlayed}\n" +
            $"Deck size: {_deck.Count}   |   Relic: {RelicNameOrDash()}\n" +
            $"Cards added: {_rewardPicks}";
        RogueliteUi.SetText(_scene, "ResultStatsLabel", stats);
        RogueliteUi.SetLabelStyle(_scene, "ResultStatsLabel", 48f, RogueliteUi.TextPrimary);
        RogueliteUi.SetText(_scene, "ResultTipLabel",
            "Click NEW RUN or press [R] / [Enter] to start a fresh run.");
        RogueliteUi.SetLabelStyle(_scene, "ResultTipLabel", 48f, RogueliteUi.TextMuted);
    }

    // ---------------------------------------------------------------- rewards

    private void OpenReward(bool fromTreasure)
    {
        _rewardFromTreasure = fromTreasure;
        _rewardChoices.Clear();

        var pool = AllCardRows()
            .Where(card => !string.Equals(card.Rarity, "Basic", StringComparison.OrdinalIgnoreCase))
            .Select(card => card.DisplayName)
            .ToList();
        if (pool.Count == 0)
            pool = AllCardRows().Select(card => card.DisplayName).ToList();

        var rng = new Random(NextSeed(307 + _visited.Count * 19 + _rewardPicks * 7 + (fromTreasure ? 101 : 0)));
        for (var i = pool.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        for (var i = 0; i < 3 && i < pool.Count; i++)
            _rewardChoices.Add(pool[i]);

        ShowScreen("Reward");
        SpawnRewardViews();
        RogueliteUi.PlaySfx(_scene, "SfxCardDraw");
    }

    private void RefreshRewardUi()
    {
        if (_scene == null)
            return;

        RogueliteUi.SetText(_scene, "RewardTitleLabel",
            _rewardFromTreasure ? "CURSED VAULT - CHOOSE A CARD" : "VICTORY - CLAIM A REWARD");
        RogueliteUi.SetLabelStyle(_scene, "RewardTitleLabel", 64f, RogueliteUi.AccentGold);
        RogueliteUi.SetText(_scene, "RewardMessageLabel", Message);
        RogueliteUi.SetLabelStyle(_scene, "RewardMessageLabel", 48f, RogueliteUi.TextSoft);
        RogueliteUi.SetText(_scene, "RewardDeckLabel",
            $"Deck: {_deck.Count} cards   |   Relic: {RelicNameOrDash()}   |   HP: {_hp}/{_maxHp}");
        RogueliteUi.SetLabelStyle(_scene, "RewardDeckLabel", 48f, RogueliteUi.TextMuted);
        RogueliteUi.SetText(_scene, "RewardTipLabel", "Click a card to add it to your deck.");
        RogueliteUi.SetLabelStyle(_scene, "RewardTipLabel", 48f, RogueliteUi.TextSoft);
    }

    private void SpawnRewardViews()
    {
        DestroyCardViews(_rewardViews);
        if (_scene == null)
            return;
        var version = _rewardViewVersion;
        for (var slot = 0; slot < _rewardChoices.Count; slot++)
        {
            var card = CardEffectSystem.FindCardRow(_scene, _rewardChoices[slot]);
            if (card == null)
                continue;

            _pendingCardSpawns.Add(new PendingCardSpawn
            {
                Name = "RewardCard_" + slot,
                Card = card,
                IsReward = true,
                HandIndex = 0,
                RewardSlot = slot,
                Version = version,
            });
        }
        _canvasRefreshPending = true;
    }

    private void CompleteRewardPick(string row)
    {
        if (Screen != "Reward" || !_rewardChoices.Any(choice => string.Equals(choice, row, StringComparison.OrdinalIgnoreCase)))
            return;

        // Validate against the actual reward choices (iterating CardViews passes row keys).
        if (!_rewardChoices.Contains(row))
            return;

        var card = CardEffectSystem.FindCardRow(_scene, row);
        _deck.Add(row);
        _rewardPicks++;
        RogueliteUi.PlaySfx(_scene, "SfxCardDraw");
        var prefix = _rewardFromTreasure ? "Treasure claimed! " : string.Empty;
        Message = $"{prefix}Added {card?.Title ?? row} to your deck. Choose your next room.";
        _rewardFromTreasure = false;
        ShowScreen("Map");
    }

    // ---------------------------------------------------------------- hand cards

    private void SpawnHandViews()
    {
        HandCount = Battle?.Hand.Count ?? 0;
        if (Battle == null || _scene == null)
            return;

        // doc 35 sec.6.5: incremental hand sync. Each hand slot claims the
        // first live view carrying the same card row, so views for cards that
        // are still in hand are kept alive (preserving their hover/drag
        // state); only slots that actually changed card are destroyed and
        // respawned - playing one card updates O(1) views instead of
        // rebuilding the whole fan. Full redraws (end turn) destroy every
        // view first and therefore fall through to a complete respawn. No
        // pooling layer.
        var claimed = new CardView?[Battle.Hand.Count];
        var available = new List<CardView>(_handViews);
        for (var i = 0; i < Battle.Hand.Count; i++)
        {
            for (var j = 0; j < available.Count; j++)
            {
                var candidate = available[j];
                if (candidate != null && string.Equals(candidate.CardRow, Battle.Hand[i], StringComparison.Ordinal))
                {
                    claimed[i] = candidate;
                    available.RemoveAt(j);
                    break;
                }
            }
        }

        foreach (var leftover in available)
        {
            if (leftover?.gameObject != null)
                _pendingCardDestroys.Add(leftover.gameObject);
        }
        if (available.Count > 0)
            _handViewVersion++; // stale queued spawns for the destroyed slots are now invalid

        _handViews.Clear();
        for (var i = 0; i < claimed.Length; i++)
        {
            var view = claimed[i];
            if (view == null)
                continue;
            view.SetHandIndex(i);
            _handViews.Add(view);
        }

        var version = _handViewVersion;
        for (var i = 0; i < Battle.Hand.Count; i++)
        {
            if (claimed[i] != null)
                continue;
            var card = CardEffectSystem.FindCardRow(_scene, Battle.Hand[i]);
            if (card == null)
                continue;

            _pendingCardSpawns.Add(new PendingCardSpawn
            {
                Name = "HandCard_" + i,
                Card = card,
                IsReward = false,
                HandIndex = i,
                RewardSlot = 0,
                Version = version,
            });
        }

        // Keep the selection inside the new hand bounds (claimed views were
        // already re-slotted above), then refresh the highlight.
        if (_handSelection >= Battle.Hand.Count)
            _handSelection = Battle.Hand.Count - 1;
        ApplyHandSelection();
        _canvasRefreshPending = true;
    }

    /// <summary>
    /// Creates/destroys runtime card widgets outside the script update pass
    /// (driven by <see cref="CardEffectSystem"/>), so spawning or destroying a
    /// CardView never mutates the script system's entity set mid-iteration.
    /// </summary>
    public void FlushDeferredCardViews()
    {
        if (_pendingCardDestroys.Count > 0)
        {
            foreach (var go in _pendingCardDestroys)
            {
                if (go != null && !go._isDestroyed)
                    go.Destroy();
            }
            _pendingCardDestroys.Clear();
            _canvasRefreshPending = true;
        }

        if (_pendingCardSpawns.Count > 0)
        {
            var spawns = _pendingCardSpawns.ToArray();
            _pendingCardSpawns.Clear();
            foreach (var req in spawns)
            {
                if (req.IsReward ? req.Version != _rewardViewVersion : req.Version != _handViewVersion)
                    continue;

                var view = SpawnCardView(req.Name, req.Card, req.IsReward, req.HandIndex, req.RewardSlot);
                if (view == null)
                    continue;

                if (req.IsReward)
                    _rewardViews.Add(view);
                else
                    _handViews.Add(view);
            }
            _canvasRefreshPending = true;
        }

        if (_canvasRefreshPending)
        {
            _canvasRefreshPending = false;
            RefreshCanvasChildren();
        }
    }

    private CardView? SpawnCardView(string name, CardDataComponent card, bool isReward, int handIndex, int rewardSlot)
    {
        if (_scene == null || _canvasGo == null)
            return null;

        var go = _scene.Spawn(name, _canvasGo, true);
        var view = go.AddComponent<CardView>();
        view.Configure(this, card, isReward, handIndex, rewardSlot);
        return view;
    }

    private void DestroyCardViews(List<CardView> views)
    {
        foreach (var view in views)
        {
            if (view?.gameObject != null)
                _pendingCardDestroys.Add(view.gameObject);
        }
        views.Clear();
        if (ReferenceEquals(views, _handViews))
            _handViewVersion++;
        else if (ReferenceEquals(views, _rewardViews))
            _rewardViewVersion++;
        _canvasRefreshPending = true;
    }

    private void RefreshCanvasChildren()
    {
        var canvas = _canvasGo?.GetComponent<UICanvasComponent>();
        canvas?.ReloadChildren();
    }

    // ---------------------------------------------------------------- UI text

    private void UpdateCombatUi()
    {
        if (_scene == null || Battle == null)
            return;

        RogueliteUi.SetLabelStyle(_scene, "EndTurnButtonLabel", 48f, RogueliteUi.TextOnButton);
        RogueliteUi.SetLabelStyle(_scene, "PlayZoneLabel", 48f, RogueliteUi.AccentCyan);
        LayoutCombatWorldUi();
    }

    private static Vector2 RotateVector(Vector2 v, float radians)
    {
        float cos = (float)Math.Cos(radians);
        float sin = (float)Math.Sin(radians);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private Vector2 GetUiViewportSize()
    {
        var viewport = _scene?.Session?.Viewport;
        var width = viewport.HasValue && viewport.Value.Width > 1 ? viewport.Value.Width : 1280f;
        var height = viewport.HasValue && viewport.Value.Height > 1 ? viewport.Value.Height : 720f;
        return new Vector2(width, height);
    }

    /// <summary>Viewport width the hand fan lays out against (CardView spacing input).</summary>
    public float GetUiViewportWidth() => GetUiViewportSize().X;

    // -------------------------------------------------- cached HUD lookups

    /// <summary>
    /// Resolves a scene node by name once and caches it (doc 35 sec.6.5). Only
    /// static scene nodes (HUD panels, labels, map nodes, SFX emitters) go
    /// through here; runtime card widgets are tracked in _handViews/_rewardViews.
    /// </summary>
    private GameObject? HudEntity(string name)
    {
        if (_hudEntities.TryGetValue(name, out var cached))
            return cached;
        var entity = RogueliteUi.FindEntity(_scene, name);
        _hudEntities[name] = entity;
        return entity;
    }

    private TransformComponent? HudTransform(string name) => HudEntity(name)?.GetComponent<TransformComponent>();
    private LabelComponent? HudLabel(string name) => HudEntity(name)?.GetComponent<LabelComponent>();
    private SpriteComponent? HudSprite(string name) => HudEntity(name)?.GetComponent<SpriteComponent>();

    private void SetHudText(string name, string text)
    {
        var label = HudLabel(name);
        if (label != null)
            label.Text = text ?? string.Empty;
    }

    /// <summary>Enemy row for the running combat; resolved once per BeginCombat.</summary>
    private EnemyDataComponent? CombatEnemyRow()
        => _combatEnemyRow ?? (Battle != null ? FindEnemyRow(Battle.EnemyRowKey) : null);

    private RelicDataComponent? CachedRelicRow()
    {
        if (!string.Equals(_relicRowCacheKey, RelicRow, StringComparison.Ordinal))
        {
            _relicRowCacheKey = RelicRow;
            _relicRowCache = FindRelicRow(RelicRow);
        }
        return _relicRowCache;
    }

    private Vector2 WorldToUi(Vector2 world, Vector2 viewport)
        => new(viewport.X * 0.5f + world.X, viewport.Y * 0.5f + world.Y);

    private void PlaceHudPanel(string name, float x, float y, float width, float height, bool visible)
    {
        var transform = HudTransform(name);
        if (transform == null)
            return;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = new Vector2(x, y);
        transform.SizeX = Math.Max(1f, width);
        transform.SizeY = Math.Max(1f, height);
        transform.ScaleX = visible ? 1f : 0f;
        transform.ScaleY = visible ? 1f : 0f;
    }

    private void SetHudPanelColor(string name, Vector3 color)
    {
        var sprite = HudSprite(name);
        if (sprite != null)
            sprite.Colour = color;
    }

    /// <summary>
    /// Plan 34 Phase 3: HP fills are kit bar-fill textures (health = red,
    /// stamina = green), so low-HP feedback swaps the texture instead of
    /// tinting across hues; fills always draw full-bright.
    /// </summary>
    private void SetHudPanelFill(string name, string texture)
    {
        var sprite = HudSprite(name);
        if (sprite == null)
            return;
        if (!string.Equals(sprite.TexturePath, texture, StringComparison.Ordinal))
            sprite.TexturePath = texture;
        sprite.Colour = new Vector3(255f, 255f, 255f);
    }

    private float MeasureHudText(LabelComponent label, string text, float size)
    {
        if (string.IsNullOrEmpty(text))
            return 0f;
        float scale = size / 48f;
        float width = label.Font != null
            ? label.Font.MeasureString(text).X * scale
            : text.Length * 10.2f * scale;
        return width;
    }

    private void PlaceHudLabelAt(string name, string text, Func<float, float> positionX, float topY, float size, Vector3 color)
    {
        var label = HudLabel(name);
        if (label == null)
            return;
        label.Text = text ?? string.Empty;
        label.TextSize = size;
        label.TextColor = color;
        // doc 35 sec. 3.3: tracking is recorded on the label; the engine
        // applies it to the loaded SpriteFont at font-load time.
        RogueliteUi.ApplyTracking(label);
        if (string.IsNullOrEmpty(label.Text))
            return;

        var transform = label.gameObject?.GetComponent<TransformComponent>();
        if (transform == null)
            return;
        float width = MeasureHudText(label, label.Text, size);
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = new Vector2(positionX(width), topY);
    }

    private void PlaceHudLabelCentered(string name, string text, float centerX, float topY, float size, Vector3 color)
        => PlaceHudLabelAt(name, text, width => centerX - width * 0.5f, topY, size, color);

    /// <summary>
    /// World-space style combat HUD: HP/armor bars anchored above the hero and
    /// enemy sprites (screen-space UI projected from their world positions),
    /// intent/name/status above the enemy, an energy gem bottom-left, and a
    /// compact turn/relic/log strip along the top edge.
    /// </summary>
    private void LayoutCombatWorldUi()
    {
        if (_scene == null || Battle == null)
            return;

        var viewport = GetUiViewportSize();
        const float barW = 220f;
        const float barH = 26f;
        const float fillW = 210f;
        const float fillH = 16f;

        // Energy gem (bottom-left)
        const float orbSize = 84f;
        var orbCenter = new Vector2(96f, viewport.Y - 104f);
        PlaceHudPanel("EnergyOrb", orbCenter.X - orbSize * 0.5f, orbCenter.Y - orbSize * 0.5f, orbSize, orbSize, true);
        PlaceHudLabelCentered("EnergyLabel", $"{Battle.Energy}/{Battle.MaxEnergy}", orbCenter.X, orbCenter.Y - 8f, 48f,
            Battle.Energy > 0 ? RogueliteUi.TextPrimary : RogueliteUi.TextMuted);

        // Hero world-space bar (above the hero)
        var heroWorld = _heroTransform?.WorldPosition ?? _heroBasePos;
        var heroUi = WorldToUi(heroWorld, viewport);
        float heroHalf = (_heroTransform?.SizeY ?? 92f) * 0.5f;
        var heroBar = new Vector2(heroUi.X - barW * 0.5f, heroUi.Y - heroHalf - 30f);
        PlaceHudPanel("HeroHpBarBg", heroBar.X, heroBar.Y, barW, barH, true);
        float heroFraction = Math.Clamp(Battle.PlayerHp / (float)Math.Max(1, Battle.PlayerMaxHp), 0f, 1f);
        PlaceHudPanel("HeroHpBarFill", heroBar.X + 5f, heroBar.Y + 5f, Math.Max(1f, fillW * heroFraction), fillH, heroFraction > 0.001f);
        SetHudPanelFill("HeroHpBarFill", heroFraction <= 0.28f
            ? "ui_hp_fill"
            : "ui_hp_fill");
        PlaceHudLabelCentered("HpLabel", $"{Battle.PlayerHp}/{Battle.PlayerMaxHp}", heroUi.X, heroBar.Y + 5f, 48f,
            heroFraction <= 0.25f ? RogueliteUi.AccentRed : RogueliteUi.TextPrimary);

        bool showHeroBlock = Battle.PlayerBlock > 0;
        var heroShield = new Vector2(heroBar.X - 44f, heroBar.Y - 9f);
        PlaceHudPanel("HeroShieldIcon", heroShield.X, heroShield.Y, 40f, 44f, showHeroBlock);
        if (showHeroBlock)
            PlaceHudLabelCentered("BlockLabel", $"{Battle.PlayerBlock}", heroShield.X + 20f, heroShield.Y + 12f, 48f, new Vector3(0.96f, 0.99f, 1f));
        else
            SetHudText("BlockLabel", string.Empty);

        var heroStatus = Battle.Strength > 0 || Battle.Metallicize > 0
            ? $"Strength {Battle.Strength}   Metallicize {Battle.Metallicize}"
            : string.Empty;
        if (heroStatus.Length > 0)
            PlaceHudLabelCentered("HeroStatusLabel", heroStatus, heroUi.X, heroBar.Y - 30f, 48f, RogueliteUi.AccentCyan);
        else
            SetHudText("HeroStatusLabel", string.Empty);

        // Enemy world-space bar + intent above the enemy sprite
        var enemyWorld = _enemyTransform?.WorldPosition ?? _enemyBasePos;
        var enemyUi = WorldToUi(enemyWorld, viewport);
        float enemyTop = enemyUi.Y - _enemyWorldSize * 0.5f;
        var enemyBar = new Vector2(enemyUi.X - barW * 0.5f, enemyTop - 30f);
        PlaceHudPanel("EnemyHpBarBg", enemyBar.X, enemyBar.Y, barW, barH, true);
        float enemyFraction = Math.Clamp(Battle.EnemyHp / (float)Math.Max(1, Battle.EnemyMaxHp), 0f, 1f);
        PlaceHudPanel("EnemyHpBarFill", enemyBar.X + 5f, enemyBar.Y + 5f, Math.Max(1f, fillW * enemyFraction), fillH, enemyFraction > 0.001f);
        SetHudPanelFill("EnemyHpBarFill", "ui_hp_fill");
        PlaceHudLabelCentered("EnemyHpLabel", $"{Battle.EnemyHp}/{Battle.EnemyMaxHp}", enemyUi.X, enemyBar.Y + 5f, 48f, RogueliteUi.TextPrimary);

        bool showEnemyBlock = Battle.EnemyBlock > 0;
        var enemyShield = new Vector2(enemyBar.X - 44f, enemyBar.Y - 9f);
        PlaceHudPanel("EnemyShieldIcon", enemyShield.X, enemyShield.Y, 40f, 44f, showEnemyBlock);
        if (showEnemyBlock)
            PlaceHudLabelCentered("EnemyBlockLabel", $"{Battle.EnemyBlock}", enemyShield.X + 20f, enemyShield.Y + 12f, 48f, new Vector3(0.96f, 0.99f, 1f));
        else
            SetHudText("EnemyBlockLabel", string.Empty);

        var enemyRow = CombatEnemyRow();
        PlaceHudLabelCentered("EnemyNameLabel", Battle.EnemyTitle, enemyUi.X, enemyTop - 100f, 48f, RogueliteUi.AccentOrange);
        PlaceHudLabelCentered("EnemyIntentLabel", Battle.DescribeIntent(enemyRow), enemyUi.X, enemyTop - 66f, 48f, RogueliteUi.AccentGold);

        var status = new List<string>();
        if (Battle.EnemyPoison > 0)
            status.Add($"Poison {Battle.EnemyPoison}");
        if (Battle.EnemyEnraged)
            status.Add("ENRAGED - PHASE 2");
        else if (enemyRow?.IsBoss == true)
            status.Add("BOSS");
        else if (Battle.EnemyIsElite)
            status.Add("ELITE");
        if (status.Count > 0)
            PlaceHudLabelCentered("EnemyStatusLabel", string.Join("   ", status), enemyUi.X, enemyTop - 134f, 48f,
                Battle.EnemyEnraged ? RogueliteUi.AccentRed : RogueliteUi.AccentCyan);
        else
            SetHudText("EnemyStatusLabel", string.Empty);

        // Top strip: turn info left, relic right, action log centered below.
        PlaceHudLabelAt("TurnLabel",
            $"TURN {Battle.TurnNumber}  |  DRAW {Battle.DrawPile.Count}  |  DISCARD {Battle.DiscardPile.Count}",
            _ => 28f, 14f, 48f, RogueliteUi.TextSoft);
        var relic = CachedRelicRow();
        PlaceHudLabelAt("RelicLabel",
            relic != null ? $"RELIC: {relic.Title}" : "RELIC: -",
            width => viewport.X - 28f - width, 14f, 48f, RogueliteUi.AccentGold);
        PlaceHudLabelCentered("CombatLogLabel", _combatLog, viewport.X * 0.5f, 52f, 48f, RogueliteUi.TextPrimary);
    }

    private string BuildCardSummary(CardDataComponent? card, CardEffectResult result)
    {
        var title = card?.Title ?? result.CardTitle;
        var parts = new List<string>();
        if (result.TotalDamage > 0 || result.DamageBlockedByEnemy > 0)
        {
            var damage = result.TotalDamage > 0 ? $"{result.TotalDamage} damage" : "0 damage";
            if (card != null && card.Hits > 1)
                damage = $"hits {card.Hits} times for {result.TotalDamage} total";
            if (result.DamageBlockedByEnemy > 0)
                damage += $" ({result.DamageBlockedByEnemy} blocked)";
            parts.Add(damage);
        }
        if (result.BlockGained > 0)
            parts.Add($"+{result.BlockGained} Block");
        if (result.Healed > 0)
            parts.Add($"heal {result.Healed} HP");
        if (result.PoisonApplied > 0)
            parts.Add($"apply {result.PoisonApplied} Poison");
        if (result.StrengthGained > 0)
            parts.Add($"+{result.StrengthGained} Strength");
        if (result.MetallicizeGained > 0)
            parts.Add($"+{result.MetallicizeGained} Metallicize");
        if (result.EnergyGained > 0)
            parts.Add($"+{result.EnergyGained} Energy");
        if (result.CardsDrawn > 0)
            parts.Add($"draw {result.CardsDrawn}");
        return parts.Count == 0
            ? $"{title} has no effect."
            : $"{title}: {string.Join(" | ", parts)}.";
    }

    // ---------------------------------------------------------------- visuals & juice

    private void UpdateVisuals(float dt)
    {
        _time += dt;

        if (_heroStateTimer > 0f)
        {
            _heroStateTimer = Math.Max(0f, _heroStateTimer - dt);
            if (_heroStateTimer <= 0f && Screen == "Combat" && !_busy)
                SetHeroState("idle");
        }

        if (_heroLunge > 0f)
            _heroLunge = Math.Max(0f, _heroLunge - dt);
        if (_enemyLunge > 0f)
            _enemyLunge = Math.Max(0f, _enemyLunge - dt);
        if (_heroHitFlash > 0f)
            _heroHitFlash = Math.Max(0f, _heroHitFlash - dt * 3.5f);
        if (_enemyFlash > 0f)
            _enemyFlash = Math.Max(0f, _enemyFlash - dt * 4f);

        RogueliteUi.SetShaderFloat(_enemy, "Flash", _enemyFlash);

        if (Screen == "Combat")
        {
            var heroPhase = _heroLunge > 0f ? 1f - _heroLunge / 0.2f : 0f;
            var heroPush = _heroLunge > 0f ? (float)Math.Sin(MathHelper.Clamp(heroPhase, 0f, 1f) * MathF.PI) * 44f : 0f;
            if (_heroTransform != null)
            {
                _heroTransform.WorldPosition = _heroBasePos + new Vector2(heroPush, (float)Math.Sin(_time * 2.4f) * 2.2f);
                _heroTransform.Rotation = _heroLunge > 0f ? 0.12f * (float)Math.Sin(heroPhase * MathF.PI) : 0f;
            }

            var enemyPhase = _enemyLunge > 0f ? 1f - _enemyLunge / 0.22f : 0f;
            var enemyPush = _enemyLunge > 0f ? (float)Math.Sin(MathHelper.Clamp(enemyPhase, 0f, 1f) * MathF.PI) * 40f : 0f;
            if (_enemyTransform != null)
            {
                _enemyTransform.WorldPosition = _enemyBasePos + new Vector2(-enemyPush, (float)Math.Sin(_time * 2f + 1f) * 2.6f);
                _enemyTransform.Rotation = _enemyLunge > 0f ? -0.1f * (float)Math.Sin(enemyPhase * MathF.PI) : 0f;
            }

            if (_bossAuraTransform != null && _enemyTransform != null && (Battle?.EnemyIsBoss == true))
            {
                _bossAuraTransform.WorldPosition = _enemyTransform.WorldPosition;
                var pulse = 1f + 0.07f * (float)Math.Sin(_time * 4.2f) + _enemyFlash * 0.12f;
                _bossAuraTransform.ScaleX = pulse;
                _bossAuraTransform.ScaleY = pulse;
                _bossAuraTransform.Rotation = _time * 0.55f;
            }

            if (Battle != null)
                LayoutCombatWorldUi();
        }

        if (_heroShader != null)
        {
            _heroShader.Strength = 0.5f + 0.14f * (float)Math.Sin(_time * 3.2f) + _heroHitFlash * 0.45f;
            _heroShader.Color = _heroHitFlash > 0.1f
                ? new Vector4(1f, 0.35f, 0.3f, 1f)
                : new Vector4(0.72f, 0.92f, 1f, 1f);
            _heroShader.MarkParametersDirty();
        }
    }

    private void SetHeroState(string stateName)
    {
        if (_heroState == null)
            return;
        if (string.Equals(_heroState.CurrentState, stateName, StringComparison.Ordinal))
            return;
        _heroState.SetState(stateName);
    }

    private void OnBossEnraged()
    {
        if (Battle == null)
            return;
        _enemyFlash = 1f;
        _combatLog = $"{Battle.EnemyTitle} ENRAGES! Its strikes grow heavier (+{CardBattleState.BossEnrageBonus} damage).";
        if (_enemyShader != null)
        {
            _enemyShader.Color = new Vector4(1f, 0.18f, 0.28f, 1f);
            _enemyShader.Strength = 0.95f;
            _enemyShader.MarkParametersDirty();
        }
        var auraShader = _bossAura?.GetComponent<ShaderComponent>();
        if (auraShader != null)
        {
            auraShader.Color = new Vector4(1f, 0.2f, 0.35f, 1f);
            auraShader.Strength = 1.1f;
            auraShader.MarkParametersDirty();
        }
        RogueliteUi.PlaySfx(_scene, "SfxEnemyHit");
        UpdateCombatUi();
    }

    // ---------------------------------------------------------------- database helpers & seeding

    private CardDataComponent? FindCardRow(string row)
    {
        var database = _scene?.Database?.GetDatabaseByName(CardRogueliteRun.CardDatabaseName);
        return database?.GetComponent(row) as CardDataComponent;
    }

    private EnemyDataComponent? FindEnemyRow(string row)
    {
        if (string.IsNullOrWhiteSpace(row))
            return null;
        var database = _scene?.Database?.GetDatabaseByName(CardRogueliteRun.EnemyDatabaseName);
        var direct = database?.GetComponent(row) as EnemyDataComponent;
        if (direct != null)
            return direct;
        return database?.ComponentDatabase.Values.OfType<EnemyDataComponent>()
            .FirstOrDefault(enemy => string.Equals(enemy.Title, row, StringComparison.OrdinalIgnoreCase));
    }

    private RelicDataComponent? FindRelicRow(string row)
    {
        if (string.IsNullOrWhiteSpace(row))
            return null;
        return _scene?.Database?.GetDatabaseByName(CardRogueliteRun.RelicDatabaseName)?.GetComponent(row) as RelicDataComponent;
    }

    private IEnumerable<CardDataComponent> AllCardRows()
        => _scene?.Database?.GetDatabaseByName(CardRogueliteRun.CardDatabaseName)?.ComponentDatabase.Values
            .OfType<CardDataComponent>()
            .OrderBy(card => card.DisplayName, StringComparer.Ordinal)
            ?? Enumerable.Empty<CardDataComponent>();

    private IEnumerable<EnemyDataComponent> AllEnemyRows()
        => _scene?.Database?.GetDatabaseByName(CardRogueliteRun.EnemyDatabaseName)?.ComponentDatabase.Values
            .OfType<EnemyDataComponent>()
            .OrderBy(enemy => enemy.DisplayName, StringComparer.Ordinal)
            ?? Enumerable.Empty<EnemyDataComponent>();

    private string RelicNameOrDash()
    {
        var relic = FindRelicRow(RelicRow);
        return relic != null ? relic.Title : "-";
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 23;
            foreach (var ch in text ?? string.Empty)
                hash = hash * 31 + ch;
            return hash & 0x7fffffff;
        }
    }

    private static List<string> ShuffleCards(List<string> source, int seed)
    {
        var list = new List<string>(source);
        var rng = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    /// <summary>Derives a deterministic integer seed from the bound NoiseComponent.</summary>
    private int NextSeed(int salt)
    {
        unchecked
        {
            var seed = RunNumber * 7919 + salt * 104729 + 31;
            if (_noise != null)
            {
                long acc = seed;
                for (var i = 0; i < 5; i++)
                {
                    float x = RunNumber * 0.37f + salt * 0.11f + i * 1.9f;
                    float y = 1.3f + i * 0.7f;
                    float sample = _noise.Sample01(x, y, 0.25f, 0.5f, _scene?.Context);
                    acc = acc * 31 + (int)Math.Round(sample * 100000f);
                }
                seed = (int)(acc ^ (acc >> 32));
            }
            return seed == 0 ? 1337 : seed;
        }
    }
}

