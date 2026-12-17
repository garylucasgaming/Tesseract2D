#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;

/// <summary>
/// HUD presenter for the Doomlike template. Finds all labels/panels by entity
/// name (including nested canvas children), pushes status lines, interaction
/// prompts, transient messages and the victory/defeat end screen, keeps
/// readable font spacing applied every frame, and rescales the authored
/// 1280x720 layout to the live game viewport so the HUD stays inside the
/// editor viewport and resized desktop windows.
/// </summary>
public class DoomHud : ScriptComponent
{
    public string MessageText => _messageText;
    public string PromptText => _promptText;
    public bool IsEndScreenVisible => _endVisible;
    public string EndTitle => _endTitle;

    private const float FrameDt = 1f / 60f;
    private const float DesignWidth = 1280f;
    private const float DesignHeight = 720f;

    private const string ControlsText =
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
        SetLabelText(_controlsLabel, ControlsText);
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
        TuneAllLabels();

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
        SetLabelText(_endHintLabel, "Press R or Enter to restart");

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
}
