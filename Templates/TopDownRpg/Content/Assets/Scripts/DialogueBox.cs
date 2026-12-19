#nullable enable
using System.Collections.Generic;
using System.Text;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// Modal dialogue presenter living on the "Game" entity. Opens a supplied
/// <see cref="DialogueRunnerComponent"/>, disables the player controller,
/// shows/hides the panel via UI transform scale (UI ignores active flags),
/// renders speaker/line/choices labels and advances or chooses with the
/// Interact button and MoveY navigation.
/// </summary>
public class DialogueBox : ScriptComponent
{
    public GameObject? DialoguePanel;
    public GameObject? SpeakerLabel;
    public GameObject? TextLabel;
    public GameObject? ChoicesLabel;

    public bool IsOpen => _isOpen;
    public DialogueRunnerComponent? Runner => _runner;
    public int SelectedChoice => _selectedChoice;
    public IReadOnlyList<string> VisibleChoices => _visibleChoices;
    public string CurrentText => _runner?.CurrentLine ?? string.Empty;
    public string CurrentSpeaker => _runner?.CurrentSpeaker ?? string.Empty;
    public bool IsWaitingForChoice => _runner?.IsWaitingForChoice ?? false;

    private readonly List<string> _visibleChoices = new();

    private DialogueRunnerComponent? _runner;
    private PlayerControllerComponent? _playerController;
    private CharacterControllerComponent? _playerCharacter;
    private bool _playerControllerDisabled;
    private bool _playerControllerWasEnabled;
    private bool _playerCharacterWasEnabled;
    private float _playerVelocityX;
    private float _playerVelocityY;
    private bool _playerMotorCaptured;
    private bool _isOpen;
    private bool _skipInputFrame;
    private int _selectedChoice;
    private int _lastNavSign;

    private GameObject? _capturedPanel;
    private Vector2 _panelOpenScale = Vector2.One;

    /// <summary>
    /// Optional dialogue portrait sprite (HUDCanvas child). Faceset art is not
    /// part of the current asset set, so the portrait stays hidden; the binding
    /// is kept for scale bookkeeping alongside the dialogue panel.
    /// </summary>
    public GameObject? PortraitSprite;
    private Vector2 _portraitOpenScale = Vector2.One;
    private bool _portraitVisible;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        EnsureReferences();
        TuneFonts();
        CapturePanelScale();
        HidePanel();
        ClearLabels();
    }

    /// <summary>Starts the runner's graph and opens the dialogue UI; no-op while already open or if Start fails.</summary>
    public void Open(DialogueRunnerComponent runner)
    {
        if (_isOpen || runner == null)
            return;

        EnsureReferences();
        if (!runner.Start())
            return;

        _runner = runner;
        _isOpen = true;
        _selectedChoice = 0;
        _lastNavSign = 0;
        _skipInputFrame = true;

        DisablePlayerController();
        CapturePanelScale();
        UpdatePortraitFromSpeaker(runner.gameObject);
        ShowPanel();
        SyncLabels();
    }

    public override void Update()
    {
        EnsureReferences();
        // doc 35 sec. 3.3: font tracking is recorded at config time
        // (EnsureReferences resolving a label applies it immediately) and the
        // engine applies it to the loaded SpriteFont at font-load time -- no
        // per-frame TuneFonts walk here anymore.
        if (!_isOpen)
            return;

        // Skip the frame that opened the dialogue so the same Interact press
        // that triggered Talk/opened the box cannot advance the first line.
        if (_skipInputFrame)
        {
            _skipInputFrame = false;
            SyncLabels();
            return;
        }

        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState == true && _runner != null)
        {
            float axis = Input.GetAxis("MoveY");
            int navSign = axis > 0.1f ? 1 : axis < -0.1f ? -1 : 0;
            if (navSign != _lastNavSign)
            {
                _lastNavSign = navSign;
                if (navSign != 0 && _runner.IsWaitingForChoice && _visibleChoices.Count > 0)
                {
                    _selectedChoice += navSign;
                    if (_selectedChoice < 0)
                        _selectedChoice = 0;
                    else if (_selectedChoice >= _visibleChoices.Count)
                        _selectedChoice = _visibleChoices.Count - 1;
                }
            }

            if (Input.WasPressed("Interact"))
            {
                if (_runner.IsWaitingForChoice)
                {
                    _runner.Choose(_selectedChoice);
                    _selectedChoice = 0;
                    _lastNavSign = 0;
                    if (!_runner.IsRunning)
                    {
                        Close();
                        return;
                    }
                }
                else if (_runner.IsRunning)
                {
                    _runner.Advance();
                    if (!_runner.IsRunning)
                    {
                        Close();
                        return;
                    }
                }
            }
        }

        SyncLabels();
    }

    /// <summary>Stops the runner, hides the panel, clears labels and re-enables the player controller.</summary>
    public void Close()
    {
        _runner?.Stop();
        _runner = null;
        _isOpen = false;
        _selectedChoice = 0;
        _lastNavSign = 0;
        _skipInputFrame = false;
        _visibleChoices.Clear();

        HidePanel();
        ClearLabels();
        EnablePlayerController();
    }

    private void EnsureReferences()
    {
        var scene = gameObject?.ContextScene;
        DialoguePanel ??= RpgRuntimeUtil.FindEntity(scene, "DialoguePanel");
        SpeakerLabel ??= RpgRuntimeUtil.FindEntity(scene, "DialogueSpeakerLabel") ??
                         RpgRuntimeUtil.FindEntity(scene, "SpeakerLabel");
        TextLabel ??= RpgRuntimeUtil.FindEntity(scene, "DialogueTextLabel") ??
                      RpgRuntimeUtil.FindEntity(scene, "TextLabel");
        ChoicesLabel ??= RpgRuntimeUtil.FindEntity(scene, "DialogueChoicesLabel") ??
                         RpgRuntimeUtil.FindEntity(scene, "ChoicesLabel");

        // doc 35 sec. 3.3: track labels once when their refs resolve (idempotent;
        // the engine applies FontSpacing to the font at load time).
        TuneFonts();
    }

    private void TuneFonts()
    {
        RpgRuntimeUtil.TuneReadableFont(SpeakerLabel);
        RpgRuntimeUtil.TuneReadableFont(TextLabel);
        RpgRuntimeUtil.TuneReadableFont(ChoicesLabel);
    }

    private string FormatDialogueText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var label = TextLabel?.GetComponent<LabelComponent>();
        RpgRuntimeUtil.TuneReadableFont(label);
        if (label?.Font != null)
        {
            float scale = label.TextSize / 48f;
            var wrappedByFont = WrapByMeasure(text, label.Font, scale, 960f);
            if (!string.IsNullOrEmpty(wrappedByFont))
                return wrappedByFont;
        }

        return WrapByChars(text, 74);
    }

    private static string WrapByMeasure(string text, SpriteFont font, float scale, float maxWidth)
    {
        var result = new StringBuilder();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = new StringBuilder();
            foreach (var word in words)
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && font.MeasureString(candidate).X * scale > maxWidth)
                {
                    if (result.Length > 0)
                        result.Append('\n');
                    result.Append(line);
                    line.Clear();
                    line.Append(word);
                }
                else
                {
                    if (line.Length > 0)
                        line.Append(' ');
                    line.Append(word);
                }
            }
            if (line.Length > 0)
            {
                if (result.Length > 0)
                    result.Append('\n');
                result.Append(line);
            }
        }
        return result.ToString();
    }

    private static string WrapByChars(string text, int maxChars)
    {
        var result = new StringBuilder();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = new StringBuilder();
            foreach (var word in words)
            {
                int extra = line.Length == 0 ? 0 : 1;
                if (line.Length > 0 && line.Length + word.Length + extra > maxChars)
                {
                    if (result.Length > 0)
                        result.Append('\n');
                    result.Append(line);
                    line.Clear();
                }
                if (line.Length > 0)
                    line.Append(' ');
                line.Append(word);
            }
            if (line.Length > 0)
            {
                if (result.Length > 0)
                    result.Append('\n');
                result.Append(line);
            }
        }
        return result.ToString();
    }

    private void CapturePanelScale()
    {
        if (DialoguePanel == null)
            return;
        if (ReferenceEquals(_capturedPanel, DialoguePanel))
            return;

        _capturedPanel = DialoguePanel;
        var transform = DialoguePanel.GetComponent<TransformComponent>();
        if (transform != null && transform.Scale.LengthSquared() > 0.0001f)
            _panelOpenScale = transform.Scale;
        else
            _panelOpenScale = Vector2.One;

        var portrait = PortraitSprite?.GetComponent<TransformComponent>();
        // sticky: keep the last non-zero portrait scale (HidePanel zeroes it)
        if (portrait != null && portrait.Scale.LengthSquared() > 0.0001f)
            _portraitOpenScale = portrait.Scale;
    }

    private void ShowPanel()
    {
        var transform = DialoguePanel?.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = _panelOpenScale;
        var portrait = PortraitSprite?.GetComponent<TransformComponent>();
        if (portrait != null)
            portrait.Scale = _portraitVisible ? _portraitOpenScale : Vector2.Zero;
    }

    private void HidePanel()
    {
        var transform = DialoguePanel?.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = Vector2.Zero;
        var portrait = PortraitSprite?.GetComponent<TransformComponent>();
        if (portrait != null)
            portrait.Scale = Vector2.Zero;
    }

    /// <summary>
    /// Portrait hook for the speaking NPC. No faceset art ships with the
    /// current asset set, so the portrait always stays hidden (its scale is
    /// kept in sync with the panel by the caller).
    /// </summary>
    private void UpdatePortraitFromSpeaker(GameObject? speaker)
    {
        _portraitVisible = false;
    }

    /// <summary>
    /// Freezes the player's motor while dialogue is modal: disables the
    /// PlayerControllerComponent, disables its CharacterControllerComponent and
    /// zeroes the captured velocity (and the physics body's, since a disabled
    /// controller no longer resyncs it) so the player stops immediately. The
    /// prior enabled states and velocity are captured and restored exactly by
    /// <see cref="EnablePlayerController"/>.
    /// </summary>
    private void DisablePlayerController()
    {
        var player = RpgRuntimeUtil.FindEntity(gameObject?.ContextScene, "Player");
        _playerController = player?.GetComponent<PlayerControllerComponent>();
        _playerCharacter = player?.GetComponent<CharacterControllerComponent>();
        _playerMotorCaptured = false;

        if (_playerController != null)
        {
            _playerControllerWasEnabled = _playerController.isEnabled;
            _playerController.isEnabled = false;
            _playerControllerDisabled = true;
        }

        if (_playerCharacter != null)
        {
            _playerCharacterWasEnabled = _playerCharacter.isEnabled;
            _playerVelocityX = _playerCharacter.VelocityX;
            _playerVelocityY = _playerCharacter.VelocityY;
            _playerCharacter.isEnabled = false;
            _playerCharacter.VelocityX = 0f;
            _playerCharacter.VelocityY = 0f;

            // A physics-driven player keeps its body velocity when the
            // controller stops syncing it, so zero the body too.
            var body = player?.GetComponent<PhysicsBodyComponent>()?.physicsBody;
            if (body != null)
                body.LinearVelocity = Vector2.Zero;

            _playerMotorCaptured = true;
        }
    }

    /// <summary>Restores the exact controller/velocity state captured on open.</summary>
    private void EnablePlayerController()
    {
        if (!_playerControllerDisabled && !_playerMotorCaptured)
            return;

        if (_playerController == null || _playerController.gameObject == null ||
            _playerCharacter == null && _playerControllerDisabled)
        {
            var player = RpgRuntimeUtil.FindEntity(gameObject?.ContextScene, "Player");
            if (_playerController == null || _playerController.gameObject == null)
                _playerController = player?.GetComponent<PlayerControllerComponent>();
            if (_playerCharacter == null)
                _playerCharacter = player?.GetComponent<CharacterControllerComponent>();
        }

        if (_playerController != null && _playerControllerDisabled)
            _playerController.isEnabled = _playerControllerWasEnabled;

        if (_playerCharacter != null && _playerMotorCaptured)
        {
            _playerCharacter.isEnabled = _playerCharacterWasEnabled;
            _playerCharacter.VelocityX = _playerVelocityX;
            _playerCharacter.VelocityY = _playerVelocityY;
            // No body write here: CharacterControllerSystem resyncs the body
            // from the restored velocity on the next frame it is enabled.
        }

        _playerControllerDisabled = false;
        _playerMotorCaptured = false;
    }

    private void SyncLabels()
    {
        _visibleChoices.Clear();
        var row = _runner?.CurrentRow as DialogueLineDataComponent;
        if (row?.Choices != null)
        {
            for (int i = 0; i < row.Choices.Count; i++)
            {
                if (row.Choices[i] != null)
                    _visibleChoices.Add(row.Choices[i]);
            }
        }

        if (_visibleChoices.Count == 0)
            _selectedChoice = 0;
        else if (_selectedChoice < 0)
            _selectedChoice = 0;
        else if (_selectedChoice >= _visibleChoices.Count)
            _selectedChoice = _visibleChoices.Count - 1;

        SetLabelText(SpeakerLabel, _runner?.CurrentSpeaker ?? string.Empty);
        SetLabelText(TextLabel, FormatDialogueText(_runner?.CurrentLine ?? string.Empty));

        string choicesText;
        if (_visibleChoices.Count == 0)
        {
            choicesText = "[E] Continue";
        }
        else
        {
            var builder = new StringBuilder();
            for (int i = 0; i < _visibleChoices.Count; i++)
            {
                if (i > 0)
                    builder.Append('\n');
                builder.Append(i == _selectedChoice ? "> " : "  ");
                builder.Append(_visibleChoices[i]);
            }
            choicesText = builder.ToString();
        }

        SetLabelText(ChoicesLabel, choicesText);
    }

    private void ClearLabels()
    {
        SetLabelText(SpeakerLabel, string.Empty);
        SetLabelText(TextLabel, string.Empty);
        SetLabelText(ChoicesLabel, string.Empty);
    }

    private static void SetLabelText(GameObject? labelObject, string text)
    {
        var label = labelObject?.GetComponent<LabelComponent>();
        if (label != null && label.Text != text)
            label.Text = text;
    }
}
