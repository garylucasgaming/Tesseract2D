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
/// HUD presenter for the Doomlike template. Finds all labels/panels by entity
/// name (including nested canvas children), pushes status lines, interaction
/// prompts, transient messages and the victory/defeat end screen, derives the
/// controls list and restart hint from the ACTIVE action-map bindings (plan
/// doc 35 §6.3: no hardcoded key text), keeps readable font spacing applied
/// every frame, and rescales the authored 1280x720 layout to the live game
/// viewport so the HUD stays inside the editor viewport and resized desktop
/// windows.
/// </summary>
public class DoomHud : ScriptComponent
{
    public string MessageText => _messageText;
    public string PromptText => _promptText;
    public bool IsEndScreenVisible => _endVisible;
    public string EndTitle => _endTitle;

    // ------------------------------------------------------------------
    // Professional shell state (plan doc 35 §8)
    // ------------------------------------------------------------------

    private bool _shellBuilt;
    private bool _shellActive;
    private string _shellScreen = "pause";
    private GameObject? _pauseRoot;
    private GameObject? _optionsRoot;
    private GameObject? _controlsRoot;
    private readonly Dictionary<string, LabelComponent?> _shellLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UISliderComponent?> _shellSliders = new(StringComparer.OrdinalIgnoreCase);
    private string? _rebindAction;
    private DateTime _quitArmedAt = DateTime.MinValue;
    private const double QuitConfirmSeconds = 5;

    /// <summary>Test hook: true while the shell overlay is open (DoomPlayer owns the pause flag).</summary>
    public bool IsShellActive => _shellActive;

    /// <summary>Test hook: which shell screen is open ("pause" / "options" / "controls"), or "none".</summary>
    public string ShellScreen => _shellActive ? _shellScreen : "none";

    /// <summary>Test hook: the action currently waiting for a rebind key, or null.</summary>
    public string? PendingRebindAction => _rebindAction;

    private float FrameDt => DeltaTime;
    private const float DesignWidth = 1280f;
    private const float DesignHeight = 720f;

    /// <summary>Fallback when no action map is loaded (headless/rootless hosts).</summary>
    private const string FallbackControlsText =
        "WASD  Move / Strafe\n" +
        "MOUSE  Turn   ARROWS Turn\n" +
        "LMB / SPACE / F  Fire\n" +
        "E / ENTER  Use   R  Restart";

    private const string ObjectiveBaseText = "Destroy all demons, then activate the exit switch.";

    private GameObject? _objectivePanel;
    private GameObject? _objectiveAccent;
    private GameObject? _objectiveTitleLabel;
    private GameObject? _objectiveLabel;
    private GameObject? _controlsPanel;
    private GameObject? _controlsLabel;
    private GameObject? _weaponOverlay;
    private GameObject? _statusPanel;
    private GameObject? _statusAccent;
    private GameObject? _healthLabel;
    private GameObject? _ammoLabel;
    private GameObject? _killsLabel;
    private GameObject? _crosshair;
    private GameObject? _messageLabel;
    private GameObject? _messagePanel;
    private GameObject? _promptLabel;
    private GameObject? _promptPanel;
    private GameObject? _endPanel;
    private GameObject? _endTitleLabel;
    private GameObject? _endSubtitleLabel;
    private GameObject? _endHintLabel;

    private readonly List<GameObject> _alwaysVisible = new();
    private readonly List<GameObject> _messageElements = new();
    private readonly List<GameObject> _promptElements = new();
    private readonly List<GameObject> _endElements = new();
    private readonly Dictionary<GameObject, Vector2> _basePositions = new();

    private string _messageText = string.Empty;
    private string _promptText = string.Empty;
    private string _endTitle = string.Empty;
    private float _messageRemaining;
    private bool _endVisible;
    private bool _messageVisible;
    private bool _promptVisible;
    private bool _layoutCaptured;
    private float _layoutScale = 1f;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;

        _messageText = string.Empty;
        _promptText = string.Empty;
        _endTitle = string.Empty;
        _messageRemaining = 0f;
        _endVisible = false;
        _messageVisible = false;
        _promptVisible = false;

        ResolveReferences();
        CaptureLayout();
        TuneAllLabels();

        SetLabelText(_objectiveTitleLabel, "OBJECTIVE");
        SetLabelText(_controlsLabel, BuildControlsText());
        SetLabelText(_healthLabel, "HEALTH 100");
        SetLabelText(_ammoLabel, "AMMO 24");
        SetLabelText(_killsLabel, "DEMONS 0/6");
        SetLabelText(_objectiveLabel, ObjectiveBaseText + "\nRemaining: 6");
        SetLabelText(_messageLabel, string.Empty);
        SetLabelText(_promptLabel, string.Empty);
        SetLabelText(_endTitleLabel, string.Empty);
        SetLabelText(_endSubtitleLabel, string.Empty);
        SetLabelText(_endHintLabel, string.Empty);

        ApplyLayout(1f);
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        ResolveReferences();
        CaptureLayout();
        // doc 35 sec. 3.3: label tracking is recorded when refs resolve
        // (ResolveReferences) and applied by the engine at font-load time; no
        // per-frame tune walk here anymore.

        // Follow the live game viewport (editor play area or desktop window).
        // Headless hosts leave the default 1x1 session viewport, which keeps
        // the authored 1280x720 coordinates and the scripted test baseline.
        float scale = 1f;
        var viewport = scene.Session?.Viewport ?? default;
        if (viewport.Width >= 320 && viewport.Height >= 180)
        {
            float scaleX = viewport.Width / DesignWidth;
            float scaleY = viewport.Height / DesignHeight;
            scale = MathF.Min(scaleX, scaleY);
            if (scale <= 0.05f)
                scale = 1f;
        }

        if (MathF.Abs(scale - _layoutScale) > 0.0005f)
            ApplyLayout(scale);

        if (_messageRemaining > 0f || !string.IsNullOrEmpty(_messageText))
        {
            _messageRemaining -= FrameDt;
            if (_messageRemaining <= 0f)
            {
                _messageRemaining = 0f;
                _messageText = string.Empty;
                SetLabelText(_messageLabel, string.Empty);
                _messageVisible = false;
                ApplyVisibility();
            }
        }
    }

    public void SetStatus(int health, int maxHealth, int ammo, int kills, int totalEnemies)
    {
        ResolveReferences();
        TuneAllLabels();

        if (maxHealth < 0)
            maxHealth = 0;
        if (totalEnemies < 0)
            totalEnemies = 0;
        int remaining = Math.Max(0, totalEnemies - kills);

        SetLabelText(_healthLabel, $"HEALTH {health}");
        SetLabelText(_ammoLabel, $"AMMO {ammo}");
        SetLabelText(_killsLabel, $"DEMONS {kills}/{totalEnemies}");
        SetLabelText(_objectiveLabel, $"{ObjectiveBaseText}\nRemaining: {remaining}");
    }

    public void SetPrompt(string text)
    {
        ResolveReferences();
        _promptText = text ?? string.Empty;
        SetLabelText(_promptLabel, _promptText);
        _promptVisible = !string.IsNullOrEmpty(_promptText);
        ApplyVisibility();
    }

    public void ShowMessage(string text, float seconds = 2.0f)
    {
        ResolveReferences();
        _messageText = text ?? string.Empty;
        _messageRemaining = string.IsNullOrEmpty(_messageText) ? 0f : Math.Max(0f, seconds);
        TuneLabel(_messageLabel);
        SetLabelText(_messageLabel, _messageText);
        _messageVisible = !string.IsNullOrEmpty(_messageText);
        ApplyVisibility();
    }

    public void ShowEndScreen(bool victory)
    {
        ResolveReferences();
        TuneAllLabels();

        _endVisible = true;
        _endTitle = victory ? "FOUNDRY CLEARED" : "YOU DIED";

        SetLabelText(_endTitleLabel, _endTitle);
        var titleLabel = _endTitleLabel?.GetComponent<LabelComponent>();
        if (titleLabel != null)
        {
            titleLabel.TextColor = victory
                ? new Vector3(0.62f, 1f, 0.38f)
                : new Vector3(1f, 0.28f, 0.24f);
        }

        SetLabelText(
            _endSubtitleLabel,
            victory
                ? "All demons purged. The Foundry is sealed."
                : "The demons claim another soul.");
        SetLabelText(_endHintLabel, BuildRestartHint());

        _messageVisible = false;
        _messageText = string.Empty;
        _messageRemaining = 0f;
        SetLabelText(_messageLabel, string.Empty);
        _promptVisible = false;
        _promptText = string.Empty;
        SetLabelText(_promptLabel, string.Empty);

        ApplyVisibility();
    }

    private void ResolveReferences()
    {
        var scene = gameObject?.ContextScene;
        _objectivePanel ??= DoomRuntimeUtil.FindEntity(scene, "ObjectivePanel");
        _objectiveAccent ??= DoomRuntimeUtil.FindEntity(scene, "ObjectiveAccent");
        _objectiveTitleLabel ??= DoomRuntimeUtil.FindEntity(scene, "ObjectiveTitleLabel");
        _objectiveLabel ??= DoomRuntimeUtil.FindEntity(scene, "ObjectiveLabel");
        _controlsPanel ??= DoomRuntimeUtil.FindEntity(scene, "ControlsPanel");
        _controlsLabel ??= DoomRuntimeUtil.FindEntity(scene, "ControlsLabel");
        _weaponOverlay ??= DoomRuntimeUtil.FindEntity(scene, "WeaponOverlay");
        _statusPanel ??= DoomRuntimeUtil.FindEntity(scene, "StatusPanel");
        _statusAccent ??= DoomRuntimeUtil.FindEntity(scene, "StatusAccent");
        _healthLabel ??= DoomRuntimeUtil.FindEntity(scene, "HealthLabel");
        _ammoLabel ??= DoomRuntimeUtil.FindEntity(scene, "AmmoLabel");
        _killsLabel ??= DoomRuntimeUtil.FindEntity(scene, "KillsLabel");
        _crosshair ??= DoomRuntimeUtil.FindEntity(scene, "Crosshair");
        _messageLabel ??= DoomRuntimeUtil.FindEntity(scene, "MessageLabel");
        _messagePanel ??= DoomRuntimeUtil.FindEntity(scene, "MessagePanel");
        _promptLabel ??= DoomRuntimeUtil.FindEntity(scene, "PromptLabel");
        _promptPanel ??= DoomRuntimeUtil.FindEntity(scene, "PromptPanel");
        _endPanel ??= DoomRuntimeUtil.FindEntity(scene, "EndPanel");
        _endTitleLabel ??= DoomRuntimeUtil.FindEntity(scene, "EndTitleLabel");
        _endSubtitleLabel ??= DoomRuntimeUtil.FindEntity(scene, "EndSubtitleLabel");
        _endHintLabel ??= DoomRuntimeUtil.FindEntity(scene, "EndHintLabel");

        // doc 35 sec. 3.3: record label tracking once, when refs resolve
        // (idempotent; the engine applies FontSpacing at font-load time).
        TuneAllLabels();
    }

    private void CaptureLayout()
    {
        if (_layoutCaptured)
            return;

        _layoutCaptured = true;
        _basePositions.Clear();

        AddGroup(_alwaysVisible,
            _objectivePanel, _objectiveAccent, _objectiveTitleLabel, _objectiveLabel,
            _controlsPanel, _controlsLabel, _weaponOverlay,
            _statusPanel, _statusAccent, _healthLabel, _ammoLabel, _killsLabel, _crosshair);
        AddGroup(_messageElements, _messagePanel, _messageLabel);
        AddGroup(_promptElements, _promptPanel, _promptLabel);
        AddGroup(_endElements, _endPanel, _endTitleLabel, _endSubtitleLabel, _endHintLabel);

        foreach (var list in new[] { _alwaysVisible, _messageElements, _promptElements, _endElements })
        {
            foreach (var element in list)
            {
                var transform = element.GetComponent<TransformComponent>();
                if (transform != null)
                    _basePositions[element] = new Vector2(transform.X, transform.Y);
            }
        }
    }

    private static void AddGroup(List<GameObject> group, params GameObject?[] objects)
    {
        foreach (var obj in objects)
        {
            if (obj != null && !group.Contains(obj))
                group.Add(obj);
        }
    }

    private float CurrentScale => _layoutScale;

    private void ApplyLayout(float scale)
    {
        _layoutScale = scale;
        foreach (var pair in _basePositions)
        {
            var transform = pair.Key.GetComponent<TransformComponent>();
            if (transform == null)
                continue;
            float x = pair.Value.X * scale;
            float y = pair.Value.Y * scale;
            transform.X = x;
            transform.Y = y;
            transform.XOffset = x;
            transform.YOffset = y;
        }
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        float scale = CurrentScale;
        SetGroupScale(_alwaysVisible, scale);
        SetGroupScale(_messageElements, _messageVisible ? scale : 0f);
        SetGroupScale(_promptElements, _promptVisible ? scale : 0f);
        SetGroupScale(_endElements, _endVisible ? scale : 0f);
    }

    private void SetGroupScale(List<GameObject> group, float scale)
    {
        var vector = new Vector2(scale, scale);
        foreach (var element in group)
        {
            var transform = element.GetComponent<TransformComponent>();
            if (transform != null && transform.Scale != vector)
                transform.Scale = vector;
        }
    }

    private void TuneAllLabels()
    {
        TuneLabel(_objectiveTitleLabel);
        TuneLabel(_objectiveLabel);
        TuneLabel(_controlsLabel);
        TuneLabel(_healthLabel);
        TuneLabel(_ammoLabel);
        TuneLabel(_killsLabel);
        TuneLabel(_messageLabel);
        TuneLabel(_promptLabel);
        TuneLabel(_endTitleLabel);
        TuneLabel(_endSubtitleLabel);
        TuneLabel(_endHintLabel);
    }

    private static void TuneLabel(GameObject? labelObject)
    {
        DoomRuntimeUtil.TuneReadableFont(labelObject?.GetComponent<LabelComponent>(), 2f);
    }

    private static void SetLabelText(GameObject? labelObject, string text)
    {
        var label = labelObject?.GetComponent<LabelComponent>();
        if (label == null)
            return;

        DoomRuntimeUtil.TuneReadableFont(label, 2f);
        if (label.Text != text)
            label.Text = text;
    }

    /// <summary>
    /// Controls list derived from the ACTIVE action-map bindings (plan doc 35
    /// §6.3): keyboard/mouse display names per action. Rebinding re-labels the
    /// panel on the next HUD start; the authored text stays as fallback when
    /// no map is loaded.
    /// </summary>
    private static string BuildControlsText()
    {
        string move = DoomRuntimeUtil.KeyboardMouseKeyList("MoveForward");
        string strafe = DoomRuntimeUtil.KeyboardMouseKeyList("Strafe");
        string turn = DoomRuntimeUtil.KeyboardMouseKeyList("Turn");
        string fire = DoomRuntimeUtil.KeyboardMouseKeyList("Fire");
        string use = DoomRuntimeUtil.KeyboardMouseKeyList("Interact");
        string restart = DoomRuntimeUtil.KeyboardMouseKeyList("Restart");

        if (string.IsNullOrEmpty(move) || string.IsNullOrEmpty(fire))
            return FallbackControlsText;

        return
            $"{move}  Move   {strafe}  Strafe\n" +
            $"MOUSE  Turn   {turn}  Turn\n" +
            $"{fire}  Fire\n" +
            $"{use}  Use   {restart}  Restart";
    }

    /// <summary>Restart hint derived from the Restart action's active bindings.</summary>
    private static string BuildRestartHint()
    {
        string key = DoomRuntimeUtil.ActionDisplay("Restart");
        return string.IsNullOrWhiteSpace(key)
            ? "Press R to restart"
            : $"Press {key} to restart";
    }

    // ------------------------------------------------------------------
    // Professional shell: pause / options / controls / quit (plan doc 35 §8)
    // ------------------------------------------------------------------

    /// <summary>Opens the shell overlay; called by DoomPlayer when it pauses. Idempotent.</summary>
    public void PauseShell(GameScene? scene)
    {
        if (_shellActive)
            return;
        _shellActive = true;
        _rebindAction = null;

        // Engine focus fallbacks (§3.4): arrows/Tab/d-pad move focus between
        // the shell widgets and Enter/Space/A activates the focused one. The
        // canvas only enables it while the overlay is up.
        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = true;

        EnsureShellUi();
        ShowShellScreen("pause");
    }

    /// <summary>Closes the shell overlay; called by DoomPlayer when it unpauses.</summary>
    public void ResumeShell(GameScene? scene)
    {
        if (!_shellActive)
            return;
        _shellActive = false;
        _rebindAction = null;

        var canvas = ShellCanvas(scene);
        if (canvas != null)
            canvas.FocusNavigationEnabled = false;
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
    }

    /// <summary>Per-tick shell processing while paused: rebind capture. Called by DoomPlayer.</summary>
    public void TickShell(GameScene scene)
    {
        if (!_shellActive)
            return;

        // Rebind capture owns the keyboard while pending: Esc cancels the
        // capture instead of resuming (the Menu edge is skipped this frame).
        if (_rebindAction != null)
        {
            UpdateRebindCapture(scene, _rebindAction);
            return;
        }
    }

    /// <summary>The pause-panel hotkey settings readout (kept from the pre-shell prompt line).</summary>
    public void SetShellHotkeys(string text)
    {
        SetShellLabel(gameObject?.ContextScene, "PauseHotkeysLabel", text ?? string.Empty);
    }

    /// <summary>Entry point for every shell button click (via DoomShellButtonComponent).</summary>
    public void ShellAction(string action)
    {
        if (!_shellActive || string.IsNullOrWhiteSpace(action))
            return;

        var scene = gameObject?.ContextScene;
        switch (action)
        {
            case "resume":
                // DoomPlayer owns the pause flag + input context.
                DoomRuntimeUtil.FindPlayer(scene)?.ResumeFromShell();
                return;
            case "options":
            case "controls":
            case "back":
                ShowShellScreen(action == "back" ? "pause" : action);
                return;
            case "rebind-fire":
                _rebindAction = "Fire";
                RefreshShellLabels();
                return;
            case "rebind-use":
                _rebindAction = "Interact";
                RefreshShellLabels();
                return;
            case "quit":
                TryQuit(scene);
                return;
        }
    }

    /// <summary>
    /// Capture mode for keyboard rebinding through the engine's persistent
    /// rebind facility (plan doc 35 §7: InputManager.RebindAction persists to
    /// the session's rebind profile). The first keyboard/mouse binding of the
    /// action is replaced; other bindings (gamepad, extra keys) are kept.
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

            RebindFirstKeyboardBinding(actionName, key);
            _rebindAction = null;
            RefreshShellLabels();
            return;
        }
    }

    private static void RebindFirstKeyboardBinding(string actionName, Keys newKey)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return;

        var bindings = new List<InputBinding>(action.Bindings.Count);
        var replaced = false;
        foreach (var binding in action.Bindings)
        {
            if (!replaced && binding.Device == InputDevice.Keyboard)
            {
                bindings.Add(InputBinding.Key(newKey));
                replaced = true;
            }
            else
            {
                bindings.Add(binding);
            }
        }

        if (!replaced)
            bindings.Add(InputBinding.Key(newKey));

        // Persists the override to the session rebind profile automatically.
        Input.RebindAction(actionName, bindings.ToArray());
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
        // shell only closes (the editor owns the play session's lifetime).
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        if (entry != null && string.Equals(entry.GetName().Name, "Doomlike.Desktop", StringComparison.OrdinalIgnoreCase))
        {
            Environment.Exit(0);
            return;
        }

        SetShellLabel(scene, "PauseQuitLabel", "Quit is available in the standalone desktop host");
        DoomRuntimeUtil.FindPlayer(scene)?.ResumeFromShell();
    }

    private UICanvasComponent? ShellCanvas(GameScene? scene)
        => DoomRuntimeUtil.FindEntity(scene, "HUDCanvas")?.GetComponent<UICanvasComponent>();

    private void EnsureShellUi()
    {
        if (_shellBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if (scene?.Entities == null)
            return;
        var canvasEntity = DoomRuntimeUtil.FindEntity(scene, "HUDCanvas");
        var canvas = ShellCanvas(scene);
        if (canvasEntity == null || canvas == null)
            return;
        _shellBuilt = true;

        const string font = "Kenney Future";
        var titleColor = new Vector3(0.62f, 1f, 0.38f);
        var accentColor = new Vector3(1f, 0.9f, 0.5f);
        var textColor = new Vector3(1f, 1f, 1f);

        // -- Pause overlay (first in canvas draw order so focus navigation
        //    enters it before any other runtime HUD widget). --
        _pauseRoot = SpawnShellPanel(scene, canvasEntity, "PausePanel", new Vector2(400, 120), new Vector2(480, 480));
        AddShellLabel(scene, _pauseRoot, "PauseTitle", "PAUSED", new Vector2(40, 20), new Vector2(400, 60), font, 48f, titleColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseResumeButton", "RESUME", "resume", new Vector2(40, 100), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseOptionsButton", "OPTIONS", "options", new Vector2(40, 160), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseControlsButton", "CONTROLS", "controls", new Vector2(40, 220), new Vector2(400, 50), font, textColor);
        AddShellButton(scene, canvas, _pauseRoot, "PauseQuitButton", "QUIT", "quit", new Vector2(40, 280), new Vector2(400, 50), font, textColor);
        AddShellLabel(scene, _pauseRoot, "PauseQuitLabel", string.Empty, new Vector2(40, 342), new Vector2(400, 36), font, 24f, accentColor);
        // The hotkey settings readout (FOV/sensitivity/volume keys) keeps
        // working on the pause panel alongside the shell buttons.
        AddShellLabel(scene, _pauseRoot, "PauseHotkeysLabel", string.Empty, new Vector2(40, 384), new Vector2(400, 80), font, 20f, accentColor);

        // -- Options screen: sliders (FOV / sensitivity / volume) + rebind rows. --
        _optionsRoot = SpawnShellPanel(scene, canvasEntity, "PauseOptionsPanel", new Vector2(340, 100), new Vector2(600, 580));
        AddShellLabel(scene, _optionsRoot, "PauseOptionsTitle", "OPTIONS", new Vector2(30, 16), new Vector2(540, 52), font, 44f, titleColor);
        AddShellSlider(scene, canvas, _optionsRoot, "PauseFovSlider", "fov", "FOV", new Vector2(60, 90), new Vector2(340, 40), font, 24f, textColor,
            DoomSettings.MinFovDegrees, DoomSettings.MaxFovDegrees, 1f, titleColor);
        AddShellLabel(scene, _optionsRoot, "PauseFovLabel", string.Empty, new Vector2(420, 92), new Vector2(160, 40), font, 24f, textColor);
        AddShellSlider(scene, canvas, _optionsRoot, "PauseSensitivitySlider", "sensitivity", "SENS", new Vector2(60, 160), new Vector2(340, 40), font, 24f, textColor,
            DoomSettings.MinMouseSensitivityMultiplier * 100f, DoomSettings.MaxMouseSensitivityMultiplier * 100f, 5f, titleColor);
        AddShellLabel(scene, _optionsRoot, "PauseSensitivityLabel", string.Empty, new Vector2(420, 162), new Vector2(160, 40), font, 24f, textColor);
        AddShellSlider(scene, canvas, _optionsRoot, "PauseSfxSlider", "sfx", "SFX", new Vector2(60, 230), new Vector2(340, 40), font, 24f, textColor,
            DoomSettings.MinVolume * 100f, DoomSettings.MaxVolume * 100f, 5f, titleColor);
        AddShellLabel(scene, _optionsRoot, "PauseSfxLabel", string.Empty, new Vector2(420, 232), new Vector2(160, 40), font, 24f, textColor);
        AddShellSlider(scene, canvas, _optionsRoot, "PauseMusicSlider", "music", "MUSIC", new Vector2(60, 300), new Vector2(340, 40), font, 24f, textColor,
            DoomSettings.MinVolume * 100f, DoomSettings.MaxVolume * 100f, 5f, titleColor);
        AddShellLabel(scene, _optionsRoot, "PauseMusicLabel", string.Empty, new Vector2(420, 302), new Vector2(160, 40), font, 24f, textColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseRebindFireButton", "REBIND FIRE", "rebind-fire", new Vector2(60, 370), new Vector2(480, 50), font, textColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseRebindUseButton", "REBIND USE", "rebind-use", new Vector2(60, 430), new Vector2(480, 50), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseRebindLabel", string.Empty, new Vector2(60, 492), new Vector2(480, 30), font, 22f, accentColor);
        AddShellButton(scene, canvas, _optionsRoot, "PauseOptionsBackButton", "BACK", "back", new Vector2(60, 520), new Vector2(480, 50), font, textColor);

        // -- Controls screen: text generated from the ACTIVE bindings. --
        _controlsRoot = SpawnShellPanel(scene, canvasEntity, "PauseControlsPanel", new Vector2(240, 90), new Vector2(800, 560));
        AddShellLabel(scene, _controlsRoot, "PauseControlsTitle", "CONTROLS", new Vector2(30, 16), new Vector2(740, 56), font, 44f, titleColor);
        AddShellLabel(scene, _controlsRoot, "PauseControlsText", string.Empty, new Vector2(30, 84), new Vector2(740, 386), font, 22f, textColor);
        AddShellButton(scene, canvas, _controlsRoot, "PauseControlsBackButton", "BACK", "back", new Vector2(160, 486), new Vector2(480, 50), font, textColor);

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
        Vector3 color)
    {
        var entity = SpawnShellWidget(scene, parent, name, position, size);

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_accent";

        var button = entity.AddComponent<ButtonComponent>();
        button.Clicked = new GameEvent
        {
            TargetGameObject = entity,
            TargetComponentTypeName = "DoomShellButtonComponent",
            MethodName = "Click",
        };
        // UICanvasComponent rebuilds ChildElements during Render; register
        // immediately too so headless input dispatch and first-frame clicks
        // see the runtime button.
        canvas.ChildElements.Add(button);

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = 28f;
        label.TextColor = color;
        label.Text = text;
        DoomRuntimeUtil.TuneReadableFont(label);

        var shellButton = entity.AddComponent<DoomShellButtonComponent>();
        shellButton.Action = action;
    }

    private void AddShellSlider(
        GameScene scene,
        UICanvasComponent canvas,
        GameObject parent,
        string name,
        string setting,
        string caption,
        Vector2 position,
        Vector2 size,
        string font,
        float textSize,
        Vector3 color,
        float min,
        float max,
        float step,
        Vector3 fillColor)
    {
        var entity = SpawnShellWidget(scene, parent, name, position, size);

        // The element's own sprite is the slider track; the fill rides the
        // canvas's SpriteBatch through UIWidgetRendering.
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_accent";

        var slider = entity.AddComponent<UISliderComponent>();
        slider.Min = min;
        slider.Max = max;
        slider.Step = step;
        slider.FillDirection = UIFillDirection.LeftToRight;
        slider.FillSpritePath = "ui_panel";
        slider.FillColor = fillColor;
        slider.ValueChanged = new GameEvent
        {
            TargetGameObject = entity,
            TargetComponentTypeName = "DoomShellSliderComponent",
            MethodName = "ApplyValue",
        };
        canvas.ChildElements.Add(slider);

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = color;
        label.Text = caption;
        DoomRuntimeUtil.TuneReadableFont(label);

        var bridge = entity.AddComponent<DoomShellSliderComponent>();
        bridge.Setting = setting;
        _shellSliders[setting] = slider;
    }

    private GameObject SpawnShellWidget(GameScene scene, GameObject parent, string name, Vector2 position, Vector2 size)
    {
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;
        return entity;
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
        Vector3 color)
    {
        var entity = SpawnShellWidget(scene, parent, name, position, size);

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = color;
        label.Text = text;
        DoomRuntimeUtil.TuneReadableFont(label);
    }

    /// <summary>Shows exactly one shell screen (or none while inactive).</summary>
    private void ShowShellScreen(string screen)
    {
        _shellScreen = screen;
        SetShellRootVisible(_pauseRoot, _shellActive && screen == "pause");
        SetShellRootVisible(_optionsRoot, _shellActive && screen == "options");
        SetShellRootVisible(_controlsRoot, _shellActive && screen == "controls");
        RefreshShellLabels();
    }

    /// <summary>
    /// Shell visibility gate: the inactive root PanelComponent excludes the
    /// whole subtree from the render pass (IsVisible), the hit-test and the
    /// focus-candidate list (IsInteractive), so hidden shell widgets can never
    /// be clicked or reached by focus navigation.
    /// </summary>
    private static void SetShellRootVisible(GameObject? root, bool visible)
    {
        var panel = root?.GetComponent<PanelComponent>();
        if (panel != null)
            panel.IsActive = visible;
    }

    /// <summary>Rebuilds the shell label texts for the current screen.</summary>
    public void RefreshShellLabels()
    {
        var scene = gameObject?.ContextScene;
        SetShellLabel(scene, "PauseFovLabel", $"FOV {MathF.Round(DoomSettings.FovDegrees)}");
        SetShellLabel(scene, "PauseSensitivityLabel", $"SENS {MathF.Round(DoomSettings.MouseSensitivityMultiplier * 100f)}%");
        SetShellLabel(scene, "PauseSfxLabel", $"SFX {MathF.Round(DoomSettings.SfxVolume * 100f)}%");
        SetShellLabel(scene, "PauseMusicLabel", $"MUSIC {MathF.Round(DoomSettings.MusicVolume * 100f)}%");
        SetShellLabel(scene, "PauseRebindLabel",
            _rebindAction != null ? $"Press a key to rebind {_rebindAction} (Esc cancels)" : string.Empty);
        SetShellLabel(scene, "PauseQuitLabel",
            _quitArmedAt > DateTime.MinValue && (DateTime.UtcNow - _quitArmedAt).TotalSeconds <= QuitConfirmSeconds
                ? "QUIT? press Quit again to confirm"
                : string.Empty);

        // Sync the sliders to the live settings (hotkeys may have adjusted
        // them); equal values fire no ValueChanged, so this cannot loop.
        SyncSlider("fov", DoomSettings.FovDegrees);
        SyncSlider("sensitivity", DoomSettings.MouseSensitivityMultiplier * 100f);
        SyncSlider("sfx", DoomSettings.SfxVolume * 100f);
        SyncSlider("music", DoomSettings.MusicVolume * 100f);

        // Controls screen generated from the ACTIVE bindings (doc 35 §8.4).
        SetShellLabel(scene, "PauseControlsText", BuildControlsText());
    }

    private void SyncSlider(string setting, float value)
    {
        if (_shellSliders.TryGetValue(setting, out var slider) && slider != null)
            slider.SetValue(value);
    }

    private void SetShellLabel(GameScene? scene, string entityName, string text)
    {
        if (_shellLabels.TryGetValue(entityName, out var label) && label != null)
        {
            label.Text = text;
            return;
        }

        // Re-resolve once (shell UI is built lazily; after that labels are cached).
        var found = DoomRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        _shellLabels[entityName] = found;
        if (found != null)
            found.Text = text;
    }
}
