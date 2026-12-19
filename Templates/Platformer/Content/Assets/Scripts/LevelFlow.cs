#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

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

    /// <summary>
    /// Opt-in legacy behavior: advance to <see cref="NextScene"/> automatically
    /// once <see cref="AutoAdvanceDelay"/> elapses after winning. When false
    /// (default) the completion screen stays visible until explicit
    /// confirmation (Start input); <see cref="AutoAdvanceDelay"/> is then only
    /// the configured delay honored by the opt-in auto path.
    /// </summary>
    public bool AutoAdvanceAfterDelay = false;

    public LevelFlowState State => _state;
    public int CoinsCollected => _coinsCollected;
    public bool IsPlaying => _state == LevelFlowState.Playing && !_paused;

    // ------------------------------------------------------------------
    // Professional shell state (plan doc 35 §8)
    // ------------------------------------------------------------------

    private bool _shellBuilt;
    private bool _paused;
    private string _shellScreen = "pause";
    private UICanvasComponent? _canvas;
    private GameObject? _pauseRoot;
    private GameObject? _optionsRoot;
    private GameObject? _controlsRoot;
    private readonly Dictionary<string, LabelComponent?> _shellLabels = new(StringComparer.OrdinalIgnoreCase);
    private string? _rebindAction;
    private DateTime _quitArmedAt = DateTime.MinValue;
    private const double QuitConfirmSeconds = 5;
    private const double RestartConfirmSeconds = 5;
    private DateTime _restartArmedAt = DateTime.MinValue;

    /// <summary>Test hook: true while the pause overlay owns gameplay.</summary>
    public bool IsPaused => _paused;

    /// <summary>Test hook: which shell screen is open ("pause" / "options" / "controls"), or "none".</summary>
    public string ShellScreen => _paused ? _shellScreen : "none";

    /// <summary>Test hook: the action currently waiting for a rebind key, or null.</summary>
    public string? PendingRebindAction => _rebindAction;

    private float FrameDt => DeltaTime;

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

        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
        {
            // Play ended / editor stopped: never leave the pause context pushed
            // across a scene change or editor stop (doc 35 §8: resume restores
            // exactly).
            if (_paused)
                ResumeShell(scene);
            return;
        }

        // Shell/menu ownership (plan doc 35 §8): the Menu action or window
        // focus loss pauses gameplay; the shell overlay then owns input until
        // Menu or the RESUME button resumes.
        if (!_paused)
        {
            if (_state == LevelFlowState.Playing &&
                (PlatformerInput.MenuPressed || !Input.HasFocus))
            {
                PauseShell(scene);
                return;
            }
        }
        else
        {
            UpdateShellPaused(scene);
            return;
        }

        if (PlatformerInput.StartPressed)
        {
            if (_state == LevelFlowState.Title)
                Begin();
            else if (_state == LevelFlowState.Won)
                AdvanceToNextScene();
            else if (_state == LevelFlowState.Lost)
                RestartLevel();
        }

        if (_state == LevelFlowState.Won && !_advanceRequested)
        {
            _winTimer += FrameDt;

            // The completion screen stays visible until explicit confirmation
            // (Start input advances below). Auto-advance is an opt-in per-level
            // knob honoring the configurable AutoAdvanceDelay; a level with no
            // NextScene (final screen) always waits for confirmation.
            if (AutoAdvanceAfterDelay && AutoAdvanceDelay > 0f &&
                !string.IsNullOrWhiteSpace(NextScene) &&
                _winTimer >= AutoAdvanceDelay)
            {
                AdvanceToNextScene();
            }
        }

        if (_state == LevelFlowState.Playing && !IsPaused && _playerTransform != null &&
            _playerTransform.WorldPosition.Y > KillY)
        {
            Lose();
        }
    }

    // ------------------------------------------------------------------
    // Professional shell: pause / options / controls / quit (plan doc 35 §8)
    // ------------------------------------------------------------------

    private UICanvasComponent? ShellCanvas(GameScene? scene)
        => _canvas ??= PlatformerShellUi.FindComponent<UICanvasComponent>(scene);

    private void UpdateShellPaused(GameScene scene)
    {
        // Rebind capture owns the keyboard while pending: Esc cancels the
        // capture instead of resuming (the Menu edge is skipped this frame).
        if (_rebindAction != null)
        {
            UpdateRebindCapture(scene, _rebindAction);
            return;
        }

        if (PlatformerInput.MenuPressed)
            ResumeShell(scene);
    }

    /// <summary>
    /// Entry point for every shell button click (via
    /// <see cref="PlatformerShellButtonComponent"/>).
    /// </summary>
    public void ShellAction(string action)
    {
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
                PlatformerShellSettings.AdjustMasterVolume(-0.1f);
                PlatformerShellUi.ApplyAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "master-up":
                PlatformerShellSettings.AdjustMasterVolume(0.1f);
                PlatformerShellUi.ApplyAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "music-down":
                PlatformerShellSettings.AdjustMusicVolume(-0.1f);
                PlatformerShellUi.ApplyAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "music-up":
                PlatformerShellSettings.AdjustMusicVolume(0.1f);
                PlatformerShellUi.ApplyAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "rebind-jump":
                _rebindAction = PlatformerInput.JumpAction;
                RefreshShellLabels();
                return;
            case "rebind-menu":
                _rebindAction = PlatformerInput.MenuAction;
                RefreshShellLabels();
                return;
            case "restart":
                TryRestart();
                return;
            case "quit":
                TryQuit(scene);
                return;
        }
    }

    /// <summary>Gameplay pause: freezes the flow scripts and opens the shell overlay.</summary>
    public void PauseShell(GameScene? scene)
    {
        if (_paused || _state != LevelFlowState.Playing)
            return;
        _paused = true;
        _rebindAction = null;

        // Engine input context (plan doc 35 §7): only the menu action stays
        // enabled, so no gameplay press edge can fire while the overlay is up.
        Input.PushContext("PlatformerPause", PlatformerInput.MenuAction);

        // Engine focus fallbacks (§3.4): arrows/Tab/d-pad move focus between
        // the shell buttons and Enter/Space/A activates the focused one. The
        // canvas only enables it while the overlay is up.
        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = true;

        EnsureShellUi();
        ApplyState();
        ShowShellScreen("pause");
    }

    /// <summary>Resumes exactly: overlay hidden, focus navigation off, actions re-enabled.</summary>
    public void ResumeShell(GameScene? scene)
    {
        if (!_paused)
            return;
        _paused = false;
        _rebindAction = null;
        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.

        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = false;
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
        ApplyState();
    }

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

            PlatformerShellUi.RebindFirstKeyboardBinding(actionName, key);
            _rebindAction = null;
            RefreshShellLabels();
            return;
        }
    }

    /// <summary>
    /// Restart from the pause menu requires explicit confirmation (plan doc 35
    /// §8.5): the first press only arms; a second press inside the window
    /// reloads the level fresh from disk via the host-owned scene change.
    /// </summary>
    private void TryRestart()
    {
        var now = DateTime.UtcNow;
        if ((now - _restartArmedAt).TotalSeconds > RestartConfirmSeconds)
        {
            // First press only arms.
            _restartArmedAt = now;
            RefreshShellLabels();
            SetShellLabel(gameObject?.ContextScene, "PauseRestartLabel", "RESTART? press again to confirm");
            return;
        }

        var scene = gameObject?.ContextScene;
        string sceneName = scene?.SceneName ?? "Level1";
        if (string.IsNullOrWhiteSpace(sceneName))
            sceneName = "Level1";
        // Request the host-owned switch BEFORE unpausing: the host consumes the
        // pending change at the end of the next update pass and reloads fresh.
        scene?.RequestSceneChange(sceneName);
        ResumeShell(scene);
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
        if (entry != null && string.Equals(entry.GetName().Name, "Platformer.Desktop", StringComparison.OrdinalIgnoreCase))
        {
            Environment.Exit(0);
            return;
        }

        SetShellLabel(scene, "PauseQuitLabel", "Quit is available in the standalone desktop host");
        ResumeShell(scene);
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
        SetShellLabel(scene, "PauseMasterLabel", VolumeLabelText("Master", PlatformerShellSettings.MasterVolume));
        SetShellLabel(scene, "PauseMusicLabel", VolumeLabelText("Music", PlatformerShellSettings.MusicVolume));
        SetShellLabel(scene, "PauseRebindLabel",
            _rebindAction != null ? $"Press a key to rebind {_rebindAction} (Esc cancels)" : string.Empty);
        SetShellLabel(scene, "PauseRestartLabel",
            _restartArmedAt > DateTime.MinValue && (DateTime.UtcNow - _restartArmedAt).TotalSeconds <= RestartConfirmSeconds
                ? "RESTART? press again to confirm"
                : string.Empty);
        SetShellLabel(scene, "PauseQuitLabel",
            _quitArmedAt > DateTime.MinValue && (DateTime.UtcNow - _quitArmedAt).TotalSeconds <= QuitConfirmSeconds
                ? "QUIT? press Quit again to confirm"
                : string.Empty);

        // Controls screen generated from the ACTIVE bindings (doc 35 §8.4).
        var controlsText = PlatformerShellUi.BuildControlsText();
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
        var found = PlatformerShellUi.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        _shellLabels[entityName] = found;
        if (found != null)
            found.Text = text;
    }

    private void EnsureShellUi()
    {
        if (_shellBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if (scene?.Entities == null)
            return;
        var canvasEntity = PlatformerShellUi.FindEntity(scene, "HUDCanvas");
        if (canvasEntity == null)
            return;
        var canvas = ShellCanvas(scene);
        if (canvas == null)
            return;
        _shellBuilt = true;

        const string font = PlatformerShellUi.Font;
        var textColor = new Vector3(1f, 1f, 1f);

        // -- Pause overlay (first in canvas draw order so focus navigation
        //    enters it before any other runtime HUD button). --
        _pauseRoot = PlatformerShellUi.SpawnPanel(scene, canvasEntity, "PausePanel", new Vector2(400, 160), new Vector2(480, 400));
        PlatformerShellUi.AddLabel(scene, _pauseRoot, "PauseTitle", "PAUSED", new Vector2(40, 24), new Vector2(400, 60), font, 56f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _pauseRoot, "PauseResumeButton", "RESUME", "resume", new Vector2(40, 110), new Vector2(400, 50), font, 40f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _pauseRoot, "PauseOptionsButton", "OPTIONS", "options", new Vector2(40, 170), new Vector2(400, 50), font, 40f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _pauseRoot, "PauseControlsButton", "CONTROLS", "controls", new Vector2(40, 230), new Vector2(400, 50), font, 40f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _pauseRoot, "PauseRestartButton", "RESTART", "restart", new Vector2(40, 290), new Vector2(400, 50), font, 40f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _pauseRoot, "PauseQuitButton", "QUIT", "quit", new Vector2(40, 350), new Vector2(400, 50), font, 40f, textColor);
        PlatformerShellUi.AddLabel(scene, _pauseRoot, "PauseRestartLabel", string.Empty, new Vector2(40, 296), new Vector2(400, 40), font, 26f, new Vector3(1f, 0.9f, 0.5f));
        PlatformerShellUi.AddLabel(scene, _pauseRoot, "PauseQuitLabel", string.Empty, new Vector2(40, 356), new Vector2(400, 40), font, 26f, new Vector3(1f, 0.9f, 0.5f));

        // -- Options screen: volume rows + keyboard rebinding rows. --
        _optionsRoot = PlatformerShellUi.SpawnPanel(scene, canvasEntity, "PauseOptionsPanel", new Vector2(340, 100), new Vector2(600, 580));
        PlatformerShellUi.AddLabel(scene, _optionsRoot, "PauseOptionsTitle", "OPTIONS", new Vector2(30, 20), new Vector2(540, 56), font, 44f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseMasterDownButton", "-", "master-down", new Vector2(60, 100), new Vector2(64, 56), font, 38f, textColor);
        PlatformerShellUi.AddLabel(scene, _optionsRoot, "PauseMasterLabel", string.Empty, new Vector2(150, 108), new Vector2(300, 40), font, 38f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseMasterUpButton", "+", "master-up", new Vector2(476, 100), new Vector2(64, 56), font, 38f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseMusicDownButton", "-", "music-down", new Vector2(60, 175), new Vector2(64, 56), font, 38f, textColor);
        PlatformerShellUi.AddLabel(scene, _optionsRoot, "PauseMusicLabel", string.Empty, new Vector2(150, 183), new Vector2(300, 40), font, 38f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseMusicUpButton", "+", "music-up", new Vector2(476, 175), new Vector2(64, 56), font, 38f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseRebindJumpButton", "REBIND JUMP", "rebind-jump", new Vector2(60, 250), new Vector2(480, 56), font, 40f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseRebindMenuButton", "REBIND PAUSE", "rebind-menu", new Vector2(60, 320), new Vector2(480, 56), font, 40f, textColor);
        PlatformerShellUi.AddLabel(scene, _optionsRoot, "PauseRebindLabel", string.Empty, new Vector2(60, 388), new Vector2(480, 30), font, 26f, new Vector3(1f, 0.9f, 0.5f));
        PlatformerShellUi.AddButton(scene, canvas, _optionsRoot, "PauseOptionsBackButton", "BACK", "back", new Vector2(60, 430), new Vector2(480, 56), font, 40f, textColor);

        // -- Controls screen: text generated from the ACTIVE bindings. --
        _controlsRoot = PlatformerShellUi.SpawnPanel(scene, canvasEntity, "PauseControlsPanel", new Vector2(240, 90), new Vector2(800, 560));
        PlatformerShellUi.AddLabel(scene, _controlsRoot, "PauseControlsTitle", "CONTROLS", new Vector2(30, 16), new Vector2(740, 56), font, 44f, textColor);
        PlatformerShellUi.AddLabel(scene, _controlsRoot, "PauseControlsText", string.Empty, new Vector2(30, 84), new Vector2(740, 386), font, 22f, textColor);
        PlatformerShellUi.AddButton(scene, canvas, _controlsRoot, "PauseControlsBackButton", "BACK", "back", new Vector2(160, 486), new Vector2(480, 56), font, 40f, textColor);

        // Everything starts hidden; PauseShell/ShowShellScreen opens it.
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
    }

    /// <summary>Title -> Playing.</summary>
    public void Begin()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Title || _paused)
            return;
        TransitionTo(LevelFlowState.Playing);
        PlatformerAudio.Play(StartSfx);
    }

    /// <summary>Playing -> Won (terminal until RestartLevel).</summary>
    public void Win()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Playing || _paused)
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
        if (_state != LevelFlowState.Playing || _paused)
            return;
        TransitionTo(LevelFlowState.Lost);
        PlatformerAudio.Play(LoseSfx);
    }

    /// <summary>Adds one coin while Playing and refreshes the coin label.</summary>
    public void AddCoin()
    {
        EnsureInitialized();
        if (_state != LevelFlowState.Playing || _paused)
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
        if (_paused)
            return;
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
        if (_state != LevelFlowState.Won || _advanceRequested || _paused)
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
            _player.MovementEnabled = _state == LevelFlowState.Playing && !_paused;

        UpdateCoinLabel();
    }

    private void UpdateCoinLabel()
    {
        _coinLabel?.SetText($"Stars: {_coinsCollected} / {TotalCoins}");
    }
}
