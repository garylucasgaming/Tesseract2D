#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

public enum LevelFlowState
{
    Title,
    Playing,
    Won,
    Lost,
}

/// <summary>
/// Platformer level state machine and UI presenter. Starts on the title card,
/// Begin() starts play, Win()/Lose() lock into terminal states, and Start input
/// begins or restarts. UI canvas rendering ignores GameObject/UIElement active
/// flags, so cards are hidden by zeroing UI transforms and clearing label text
/// (both captured from the authored scene in Start and restored on show).
/// </summary>
public class LevelFlow : ScriptComponent
{
    // Serialized scene references and tuning (public fields -> YAML keys match names).
    public GameObject? Player;
    public GameObject? Goal;
    public GameObject? TitleCard;
    public GameObject? WinCard;
    public GameObject? LoseCard;
    public GameObject? CoinLabel;
    public int TotalCoins = 0;
    public float KillY = 420f;
    public GameObject? StartSfx;
    public GameObject? WinSfx;
    public GameObject? LoseSfx;
    public string NextScene = string.Empty;
    public float AutoAdvanceDelay = 0.85f;

    public LevelFlowState State => _state;
    public int CoinsCollected => _coinsCollected;
    public bool IsPlaying => _state == LevelFlowState.Playing;

    private const float FrameDt = 1f / 60f;

    private LevelFlowState _state = LevelFlowState.Title;
    private int _coinsCollected = 0;
    private bool _initialized;
    private float _winTimer;
    private bool _advanceRequested;

    private PlatformerPlayer? _player;
    private TransformComponent? _playerTransform;
    private LabelComponent? _coinLabel;
    private readonly CardVisual _titleCardVisual = new();
    private readonly CardVisual _winCardVisual = new();
    private readonly CardVisual _loseCardVisual = new();

    /// <summary>Cached authored visuals for one UI card subtree (root + all descendants).</summary>
    private sealed class CardVisual
    {
        private readonly List<(TransformComponent Transform, Vector2 Scale)> _transforms = new();
        private readonly List<(LabelComponent Label, string Text, Vector3 Color)> _labels = new();
        private readonly List<(UIElementComponent Element, bool Active)> _elements = new();
        private bool _captured;

        public void Capture(GameObject? root)
        {
            if (_captured || root == null)
                return;
            _captured = true;

            var all = new List<GameObject> { root };
            all.AddRange(root.GetAllChildren());

            foreach (var go in all)
            {
                if (go == null)
                    continue;

                var transform = go.GetComponent<TransformComponent>();
                if (transform != null)
                    _transforms.Add((transform, transform.Scale));

                var label = go.GetComponent<LabelComponent>();
                if (label != null)
                    _labels.Add((label, label.Text, label.TextColor));

                var element = go.GetComponent<UIElementComponent>();
                if (element != null)
                    _elements.Add((element, element.IsActive));
            }
        }

        public void SetVisible(bool visible)
        {
            foreach (var (transform, scale) in _transforms)
                transform.Scale = visible ? scale : Vector2.Zero;

            foreach (var (label, text, color) in _labels)
            {
                label.Text = visible ? text : string.Empty;
                label.TextColor = color;
            }

            foreach (var (element, active) in _elements)
                element.IsActive = visible && active;
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized || gameObject == null)
            return;
        _initialized = true;

        var entities = gameObject.ContextScene?.Entities;
        Player ??= entities?.FindByName("Player");
        Goal ??= entities?.FindByName("Goal");
        TitleCard ??= entities?.FindByName("TitleCard");
        WinCard ??= entities?.FindByName("WinCard");
        LoseCard ??= entities?.FindByName("LoseCard");
        CoinLabel ??= entities?.FindByName("CoinLabel");

        _player = Player?.GetComponent<PlatformerPlayer>();
        _playerTransform = Player?.GetComponent<TransformComponent>();
        _coinLabel = CoinLabel?.GetComponent<LabelComponent>();

        // Capture authored visuals before any state is applied.
        _titleCardVisual.Capture(TitleCard);
        _winCardVisual.Capture(WinCard);
        _loseCardVisual.Capture(LoseCard);
    }

    public override void Start()
    {
        EnsureInitialized();
        ApplyState();
    }

    public override void Update()
    {
        EnsureInitialized();

        if (PlatformerInput.StartPressed)
        {
            if (_state == LevelFlowState.Title)
                Begin();
            else if (_state == LevelFlowState.Won)
                AdvanceToNextScene();
            else if (_state == LevelFlowState.Lost)
                RestartLevel();
        }

        if (_state == LevelFlowState.Won && !_advanceRequested &&
            !string.IsNullOrWhiteSpace(NextScene))
        {
            _winTimer += FrameDt;
            if (_winTimer >= Math.Max(0f, AutoAdvanceDelay))
                AdvanceToNextScene();
        }

        if (_state == LevelFlowState.Playing && _playerTransform != null &&
            _playerTransform.WorldPosition.Y > KillY)
        {
            Lose();
        }
    }

    /// <summary>Title -> Playing.</summary>
    public void Begin()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Title)
            return;
        TransitionTo(LevelFlowState.Playing);
        PlatformerAudio.Play(StartSfx);
    }

    /// <summary>Playing -> Won (terminal until RestartLevel).</summary>
    public void Win()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Playing)
            return;
        _winTimer = 0f;
        _advanceRequested = false;
        TransitionTo(LevelFlowState.Won);
        PlatformerAudio.Play(WinSfx);
    }

    /// <summary>Playing -> Lost (terminal until RestartLevel).</summary>
    public void Lose()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Playing)
            return;
        TransitionTo(LevelFlowState.Lost);
        PlatformerAudio.Play(LoseSfx);
    }

    /// <summary>Adds one coin while Playing and refreshes the coin label.</summary>
    public void AddCoin()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Playing)
            return;
        _coinsCollected++;
        UpdateCoinLabel();
    }

    /// <summary>
    /// Restarts play from Won/Lost: resets the player to spawn, hides cards, and
    /// re-enables movement. Collected coins and CoinsCollected are preserved.
    /// </summary>
    public void RestartLevel()
    {
        EnsureInitialized();
        _winTimer = 0f;
        _advanceRequested = false;
        _player?.ResetToSpawn();
        TransitionTo(LevelFlowState.Playing);
        PlatformerAudio.Play(StartSfx);
    }

    /// <summary>
    /// Requests a host-owned switch to <see cref="NextScene"/> (or restarts when
    /// no next scene is authored). The host reloads the target fresh from disk.
    /// </summary>
    public void AdvanceToNextScene()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Won || _advanceRequested)
            return;

        if (string.IsNullOrWhiteSpace(NextScene))
        {
            RestartLevel();
            return;
        }

        _advanceRequested = true;
        if (gameObject?.ContextScene?.RequestSceneChange(NextScene) != true)
            _advanceRequested = false;
    }

    private void TransitionTo(LevelFlowState newState)
    {
        _state = newState;
        ApplyState();
    }

    private void ApplyState()
    {
        _titleCardVisual.SetVisible(_state == LevelFlowState.Title);
        _winCardVisual.SetVisible(_state == LevelFlowState.Won);
        _loseCardVisual.SetVisible(_state == LevelFlowState.Lost);

        if (_player != null)
            _player.MovementEnabled = _state == LevelFlowState.Playing;

        UpdateCoinLabel();
    }

    private void UpdateCoinLabel()
    {
        _coinLabel?.SetText($"Coins: {_coinsCollected} / {TotalCoins}");
    }
}
