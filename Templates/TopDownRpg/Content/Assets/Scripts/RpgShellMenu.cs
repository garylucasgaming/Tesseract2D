#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// Professional shell for the TopDownRpg template (plan doc 35 sec.8):
/// a focus-navigable pause menu with Resume / Options / Controls / Quit.
///
/// - Pauses safely with the dialogue motor-freeze pattern: the player's
///   <c>PlayerControllerComponent</c> and <c>CharacterControllerComponent</c>
///   are disabled and their velocity (and the physics body's) is zeroed,
///   captured and restored exactly on resume; enemy/projectile/fx scripts
///   early-out on <see cref="RpgRuntimeUtil.IsPaused"/>.
/// - Menus are plain <c>ButtonComponent</c>/<c>UISliderComponent</c> elements
///   on a runtime-built <c>UICanvasComponent</c> with
///   <c>FocusNavigationEnabled</c>, so arrows/Tab/gamepad d-pad navigate and
///   Enter/Space/gamepad A submit through the ENGINE focus API (doc 35
///   sec.3.4). No authored Navigate actions are required; opening uses the
///   existing authored <c>Start</c> action (Enter / gamepad Start) plus the
///   canvas Cancel event (Escape / gamepad B).
/// - Options adopt the engine's audio mixer buses (Master/Music/SFX gains,
///   persisted in <c>SessionGlobals.GlobalState</c>) and the persistent
///   rebinding facility (<c>Input.RebindAction</c>). The Controls screen is
///   generated from the ACTIVE action-map bindings.
/// - Quit requires explicit confirmation and only raises
///   <see cref="QuitRequested"/> (plus the <see cref="HostQuitHandler"/> seam);
///   template scripts cannot reach the host process, so the actual
///   editor-play-stop / desktop <c>Game.Exit</c> wiring belongs to a host.
/// </summary>
public class RpgShellMenu : ScriptComponent
{
    public enum ShellScreen { Closed, Root, Options, Controls, ConfirmQuit }

    /// <summary>Host/test seam: invoked when a confirmed quit should end the session (e.g. MonoGame <c>Game.Exit</c>).</summary>
    public static Action? HostQuitHandler;

    /// <summary>True after the user confirmed quit on the confirm screen.</summary>
    public bool QuitRequested { get; private set; }

    public bool IsOpen => Screen != ShellScreen.Closed;
    public ShellScreen Screen { get; private set; } = ShellScreen.Closed;

    // ------------------------------------------------------------------ settings
    // Adopted engine facilities: the project AudioMixer's Master/Music/SFX bus
    // gains, persisted through the session's GlobalState store.

    public const string StateKeyPrefix = "rpg.shell.";
    public const float MinVolume = 0f;
    public const float MaxVolume = 1f;

    public static float MasterVolume { get; private set; } = 1f;
    public static float MusicVolume { get; private set; } = 1f;
    public static float SfxVolume { get; private set; } = 1f;

    /// <summary>Applies the current volumes to the scene's mixer buses and stores them on the session.</summary>
    public static void ApplyAudio(GameScene? scene)
    {
        var mixer = scene?.Systems?.GetSystem<AudioSystem>()?.Mixer;
        SetBusGain(mixer?.FindBus("Master"), MasterVolume);
        SetBusGain(mixer?.FindBus("Music"), MusicVolume);
        SetBusGain(mixer?.FindBus("SFX"), SfxVolume);

        var store = scene?.Session?.GlobalState;
        if (store == null)
            return;
        store.Set(StateKeyPrefix + "master", MasterVolume);
        store.Set(StateKeyPrefix + "music", MusicVolume);
        store.Set(StateKeyPrefix + "sfx", SfxVolume);
    }

    private static void SetBusGain(Engine.Core.Runtime.AudioBus? bus, float gain)
    {
        if (bus == null)
            return;
        float clamped = Math.Clamp(gain, MinVolume, MaxVolume);
        if (Math.Abs(bus.Gain - clamped) > 0.0001f)
            bus.Gain = clamped;
    }

    private static void LoadStoredVolumes(GameScene? scene)
    {
        var store = scene?.Session?.GlobalState;
        if (store == null)
            return;
        if (store.TryGet(StateKeyPrefix + "master", out float master)) MasterVolume = Math.Clamp(master, MinVolume, MaxVolume);
        if (store.TryGet(StateKeyPrefix + "music", out float music)) MusicVolume = Math.Clamp(music, MinVolume, MaxVolume);
        if (store.TryGet(StateKeyPrefix + "sfx", out float sfx)) SfxVolume = Math.Clamp(sfx, MinVolume, MaxVolume);
    }

    // ------------------------------------------------------------------ motor freeze (dialogue pattern)

    private PlayerControllerComponent? _playerController;
    private CharacterControllerComponent? _playerCharacter;
    private PhysicsBodyComponent? _playerBody;
    private bool _controllerWasEnabled;
    private bool _characterWasEnabled;
    private float _velocityX;
    private float _velocityY;
    private bool _controllerDisabled;
    private bool _motorCaptured;

    private void DisablePlayerMotor()
    {
        var player = RpgRuntimeUtil.FindEntity(gameObject?.ContextScene, "Player");
        _playerController = player?.GetComponent<PlayerControllerComponent>();
        _playerCharacter = player?.GetComponent<CharacterControllerComponent>();
        _playerBody = player?.GetComponent<PhysicsBodyComponent>();
        _controllerDisabled = false;
        _motorCaptured = false;

        if (_playerController != null)
        {
            _controllerWasEnabled = _playerController.isEnabled;
            _playerController.isEnabled = false;
            _controllerDisabled = true;
        }

        if (_playerCharacter != null)
        {
            _characterWasEnabled = _playerCharacter.isEnabled;
            _velocityX = _playerCharacter.VelocityX;
            _velocityY = _playerCharacter.VelocityY;
            _playerCharacter.isEnabled = false;
            _playerCharacter.VelocityX = 0f;
            _playerCharacter.VelocityY = 0f;

            // A physics-driven player keeps its body velocity when the
            // controller stops syncing it, so zero the body too.
            if (_playerBody?.physicsBody != null)
                _playerBody.physicsBody.LinearVelocity = Vector2.Zero;

            _motorCaptured = true;
        }
    }

    private void EnablePlayerMotor()
    {
        if (!_controllerDisabled && !_motorCaptured)
            return;

        if (_playerController == null || _playerController.gameObject == null)
        {
            var player = RpgRuntimeUtil.FindEntity(gameObject?.ContextScene, "Player");
            _playerController = player?.GetComponent<PlayerControllerComponent>();
            _playerCharacter ??= player?.GetComponent<CharacterControllerComponent>();
            _playerBody ??= player?.GetComponent<PhysicsBodyComponent>();
        }

        if (_playerController != null && _controllerDisabled)
            _playerController.isEnabled = _controllerWasEnabled;

        if (_playerCharacter != null && _motorCaptured)
        {
            _playerCharacter.isEnabled = _characterWasEnabled;
            _playerCharacter.VelocityX = _velocityX;
            _playerCharacter.VelocityY = _velocityY;
            // No body write here: CharacterControllerSystem resyncs the body
            // from the restored velocity on the next frame it is enabled.
        }

        _controllerDisabled = false;
        _motorCaptured = false;
    }

    // ------------------------------------------------------------------ UI construction

    private const int DesignWidth = 1280;
    private const int DesignHeight = 720;
    private const string Font = "Kenney Mini";

    private UICanvasComponent? _canvas;
    private GameObject? _canvasGo;
    private readonly Dictionary<string, GameObject> _widgets = new(StringComparer.Ordinal);
    private readonly Dictionary<GameObject, string> _rebindRows = new();
    private readonly List<GameObject> _rebindRowObjects = new();
    private static readonly Keys[] AllKeys = Enum.GetValues<Keys>();
    private static readonly Buttons[] AllButtons = Enum.GetValues<Buttons>();

    private string _capturingAction = string.Empty;
    private bool _skipCaptureFrame;

    public override void Start()
    {
        IsActive = true;
        var scene = gameObject?.ContextScene;
        if (scene == null)
            return;

        LoadStoredVolumes(scene);
        ApplyAudio(scene);
        BuildCanvas(scene);
    }

    private void BuildCanvas(GameScene scene)
    {
        _canvasGo = scene.Spawn("ShellCanvas", isRuntimeCreated: true);
        var transform = _canvasGo.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = new Vector2(0f, 0f);
        transform.SizeX = DesignWidth;
        transform.SizeY = DesignHeight;
        transform.ScaleX = 1f; // runtime TransformComponent defaults to 4x (world sprites)
        transform.ScaleY = 1f;

        _canvas = _canvasGo.AddComponent<UICanvasComponent>();
        _canvas.Space = UISpace.Screen;
        _canvas.CanvasDrawLayer = DrawLayer.UI;
        // doc 35 sec.3.4: the shell canvas owns focus navigation; engine
        // fallbacks cover keyboard (arrows/Tab/Enter/Esc) and gamepad
        // (d-pad/A/B) with no authored Navigate actions.
        _canvas.FocusNavigationEnabled = true;
        _canvas.Cancelled = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "RpgShellMenu",
            MethodName = "OnShellCancelled",
        };

        MakePanel("ShellDim", 0f, 0f, DesignWidth, DesignHeight, new Vector3(16f, 18f, 26f));

        var title = MakeLabel("ShellTitleLabel", 0f, 104f, "PAUSED", 64f, TextGold);
        CenterLabelX(title, DesignWidth * 0.5f);

        // Root menu.
        MakeMenuButton("ShellBtnResume", "Resume", RootY(0), "OnResumeClicked");
        MakeMenuButton("ShellBtnOptions", "Options", RootY(1), "OnOptionsClicked");
        MakeMenuButton("ShellBtnControls", "Controls", RootY(2), "OnControlsClicked");
        MakeMenuButton("ShellBtnQuit", "Quit", RootY(3), "OnQuitClicked");

        // Options screen: adopted mixer buses, one slider per bus.
        MakeSliderRow("Master", "Master Volume", OptionRowY(0));
        MakeSliderRow("Music", "Music Volume", OptionRowY(1));
        MakeSliderRow("SFX", "SFX Volume", OptionRowY(2));
        MakeMenuButtonAt("ShellBtnOptionsBack", "Back", OptionRowY(3) + 30f, "OnBackClicked");

        // Controls screen: rows are generated from the ACTIVE bindings.
        // (The Back button for this screen is appended by RefreshControlRows
        // so it sits after the generated rows in draw order.)

        // Confirm-quit screen.
        var confirm = MakeLabel("ShellQuitLabel", 0f, 250f,
            "Quit the game? Unsaved progress in this session is lost.", 40f, TextPrimary);
        CenterLabelX(confirm, DesignWidth * 0.5f);
        MakeMenuButtonAt("ShellBtnQuitConfirm", "Quit", 350f, "OnQuitConfirmedClicked");
        MakeMenuButtonAt("ShellBtnQuitBack", "Back", 424f, "OnBackClicked");

        // Runtime-built canvas: rebuild the child set now (the authored scene
        // path builds at load time; spawned children need one explicit pass).
        _canvas.ReloadChildren();

        ShowScreen(ShellScreen.Closed);
    }

    private static float RootY(int index) => 200f + index * 76f;
    private static float OptionRowY(int index) => 208f + index * 74f;

    // ------------------------------------------------------------------ per-frame

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
        {
            if (IsOpen && Screen != ShellScreen.Closed)
                Close();
            return;
        }

        if (!IsOpen)
        {
            // Opening: the authored Start action (Enter / gamepad Start) or a
            // canvas Cancel edge (Escape / gamepad B). Dialogue owns the modal
            // state, so the shell never opens over it.
            bool dialogueOpen = RpgRuntimeUtil.IsDialogueOpen(scene);
            bool startPressed = !dialogueOpen && (Input.WasPressed("Start") || Input.WasPressed(Buttons.Start));
            if (startPressed || (!dialogueOpen && _cancelEdgeThisFrame))
                Open();
        }
        else
        {
            if (_capturingAction.Length > 0)
            {
                UpdateRebindCapture();
            }
            else
            {
                // Gamepad Start toggles the menu closed without stealing
                // Enter: while open, Enter/Space are the engine's Submit
                // fallback for the focused button, and the authored Start
                // action's Enter binding would double-fire with it.
                if (Input.WasPressed(Buttons.Start))
                    Close();
            }
        }

        _cancelEdgeThisFrame = false;
    }

    private bool _cancelEdgeThisFrame;

    /// <summary>Canvas Cancel edge (Escape / gamepad B / authored Cancel): open, resume, or step back.</summary>
    public void OnShellCancelled()
    {
        _cancelEdgeThisFrame = true;

        if (!IsOpen)
            return;

        if (_capturingAction.Length > 0)
        {
            CancelRebindCapture();
            return;
        }

        if (Screen == ShellScreen.Root)
        {
            _cancelEdgeThisFrame = false;
            Close();
            return;
        }

        ShowScreen(ShellScreen.Root);
    }

    // ------------------------------------------------------------------ open / close / screens

    public void Open()
    {
        if (IsOpen || gameObject == null)
            return;

        var scene = gameObject.ContextScene;
        if (scene == null || RpgRuntimeUtil.IsDialogueOpen(scene) || RpgRuntimeUtil.IsPaused(scene))
            return;

        RpgRuntimeUtil.SetPaused(scene, true);
        Screen = ShellScreen.Root;
        ShowScreen(ShellScreen.Root);

        // Engine input context (plan doc 35 sec.7): gameplay press edges stop
        // firing while the overlay owns the session (the shell UI itself runs
        // on the engine focus fallbacks, which ignore contexts by design).
        Input.PushContext("RpgPause");
        DisablePlayerMotor();
    }

    public void Close()
    {
        if (!IsOpen)
            return;

        CancelRebindCapture();
        EnablePlayerMotor();
        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.
        RpgRuntimeUtil.SetPaused(gameObject?.ContextScene, false);
        ShowScreen(ShellScreen.Closed);
    }

    public override void OnDisable()
    {
        // Never leave the motor frozen or the context pushed across an
        // editor stop or scene unload.
        if (IsOpen)
            Close();
    }

    private void ShowScreen(ShellScreen screen)
    {
        Screen = screen;
        SetVisible("ShellDim", screen != ShellScreen.Closed);
        SetVisible("ShellTitleLabel", screen == ShellScreen.Root);
        SetVisible("ShellBtnResume", screen == ShellScreen.Root);
        SetVisible("ShellBtnOptions", screen == ShellScreen.Root);
        SetVisible("ShellBtnControls", screen == ShellScreen.Root);
        SetVisible("ShellBtnQuit", screen == ShellScreen.Root);

        SetVisible("ShellMasterRow", screen == ShellScreen.Options);
        SetVisible("ShellMusicRow", screen == ShellScreen.Options);
        SetVisible("ShellSFXRow", screen == ShellScreen.Options);
        SetVisible("ShellBtnOptionsBack", screen == ShellScreen.Options);

        SetControlsRowsVisible(screen == ShellScreen.Controls);
        if (screen == ShellScreen.Controls)
            RefreshControlRows();

        SetVisible("ShellQuitLabel", screen == ShellScreen.ConfirmQuit);
        SetVisible("ShellBtnQuitConfirm", screen == ShellScreen.ConfirmQuit);
        SetVisible("ShellBtnQuitBack", screen == ShellScreen.ConfirmQuit);
    }

    private void SetVisible(string widgetName, bool visible)
    {
        if (!_widgets.TryGetValue(widgetName, out var widget) || widget == null)
            return;

        var ui = widget.GetComponent<UIElementComponent>();
        if (ui != null)
            ui.IsActive = visible;

        foreach (var child in widget.GetAllChildren())
        {
            var childUi = child?.GetComponent<UIElementComponent>();
            if (childUi != null)
                childUi.IsActive = visible;
        }
    }

    // ------------------------------------------------------------------ click handlers (GameEvent targets)

    public void OnResumeClicked() => Close();

    public void OnOptionsClicked() => ShowScreen(ShellScreen.Options);

    public void OnControlsClicked() => ShowScreen(ShellScreen.Controls);

    public void OnQuitClicked() => ShowScreen(ShellScreen.ConfirmQuit);

    public void OnBackClicked() => ShowScreen(ShellScreen.Root);

    public void OnQuitConfirmedClicked()
    {
        // Explicit confirmation happened on the ConfirmQuit screen. Template
        // scripts cannot reach the host process, so quit only raises the
        // request (and the HostQuitHandler seam a host may wire); restoring
        // gameplay first keeps an editor session interactive.
        QuitRequested = true;
        Close();
        HostQuitHandler?.Invoke();
    }

    public void OnMasterVolumeChanged() => OnVolumeChanged("Master", "ShellMasterRow");

    public void OnMusicVolumeChanged() => OnVolumeChanged("Music", "ShellMusicRow");

    public void OnSFXVolumeChanged() => OnVolumeChanged("SFX", "ShellSFXRow");

    private void OnVolumeChanged(string busName, string rowName)
    {
        var slider = FindWidget(rowName + "Slider")?.GetComponent<UISliderComponent>();
        if (slider == null)
            return;

        float value = Math.Clamp(slider.Value, MinVolume, MaxVolume);
        switch (busName)
        {
            case "Master": MasterVolume = value; break;
            case "Music": MusicVolume = value; break;
            case "SFX": SfxVolume = value; break;
        }

        ApplyAudio(gameObject?.ContextScene);
        var percent = FindWidget(rowName + "Value")?.GetComponent<LabelComponent>();
        if (percent != null)
            percent.Text = Math.Round(value * 100f) + "%";
    }

    // ------------------------------------------------------------------ controls screen (generated from ACTIVE bindings)

    /// <summary>Button-type actions are rebindable; axis actions are display-only (a signed axis needs paired bindings).</summary>
    private static readonly string[] AxisActions = { "MoveX", "MoveY" };
    private static readonly string[] ButtonActions = { "Attack", "Cast", "Interact", "CycleSword", "CycleArmor", "CycleSpell", "Start" };

    private void RefreshControlRows()
    {
        foreach (var stale in _rebindRowObjects)
            stale?.Destroy();
        _rebindRowObjects.Clear();
        _rebindRows.Clear();

        var scene = gameObject?.ContextScene;
        if (scene == null)
            return;

        float y = 150f;
        int row = 0;
        foreach (var action in AxisActions)
            MakeControlRow(scene, action, y + (row++) * 40f, rebindable: false);
        foreach (var action in ButtonActions)
            MakeControlRow(scene, action, y + (row++) * 40f, rebindable: true);

        if (_capturingAction.Length > 0)
        {
            var capture = MakeLabel("ShellCaptureLabel", 0f, y + row * 40f + 12f,
                $"Press a key or gamepad button for {_capturingAction.ToUpperInvariant()} (Esc cancels)", 30f, TextGold);
            CenterLabelX(capture, DesignWidth * 0.5f);
            if (capture.gameObject != null)
                _rebindRowObjects.Add(capture.gameObject);
        }

        // Screen Back button: appended after the generated rows so keyboard
        // focus walks rows first, Back last.
        var backButton = MakeMenuButtonAt("ShellCtlBackButton", "Back", y + row * 40f + 60f, "OnBackClicked");
        _rebindRowObjects.Add(backButton);

        _canvas?.ReloadChildren();
    }

    private void SetControlsRowsVisible(bool visible)
    {
        foreach (var row in _rebindRowObjects)
        {
            var ui = row?.GetComponent<UIElementComponent>();
            if (ui != null)
                ui.IsActive = visible;
        }
    }

    private static string ActionBindingsText(string actionName)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return string.Empty;

        var builder = new System.Text.StringBuilder();
        foreach (var binding in action.Bindings)
        {
            string display = binding.GetDisplayName();
            if (string.IsNullOrWhiteSpace(display))
                continue;

            if (builder.Length > 0)
                builder.Append(" / ");
            builder.Append(display);
        }

        return builder.ToString();
    }

    private void MakeControlRow(GameScene scene, string action, float y, bool rebindable)
    {
        string bindings = ActionBindingsText(action);
        if (string.IsNullOrEmpty(bindings))
            bindings = "(unbound)";

        var rowGo = scene.Spawn("ShellCtlRow_" + action, _canvasGo, true);
        var transform = rowGo.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.LocalPosition = new Vector2(300f, y);
        transform.SizeX = 680f;
        transform.SizeY = 34f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;

        var sprite = rowGo.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 5;
        sprite.NineSliceTop = 5;
        sprite.NineSliceRight = 5;
        sprite.NineSliceBottom = 5;
        sprite.Colour = rebindable ? new Vector3(34f, 40f, 56f) : new Vector3(24f, 28f, 40f);

        var label = MakeChildLabel(rowGo, 14f, 5f,
            action + "   " + bindings + (rebindable ? "" : "  (axis, fixed)"), 24f, TextPrimary);

        if (rebindable)
        {
            var button = rowGo.AddComponent<ButtonComponent>();
            button.Sprite = sprite;
            button.HoverColor = new Vector3(1.25f);
            button.Clicked = new GameEvent
            {
                TargetGameObject = gameObject,
                TargetComponentTypeName = "RpgShellMenu",
                MethodName = "OnRebindRowClicked",
            };
            _rebindRows[rowGo] = action;
        }
        else
        {
            // Presentation-only rows never steal pointer input.
            label.isEnabled = false;
            var rowUi = rowGo.AddComponent<PanelComponent>();
            rowUi.Sprite = sprite;
            rowUi.isEnabled = false;
        }

        _rebindRowObjects.Add(rowGo);
    }

    /// <summary>Click-to-edit: mouse hover already moved engine focus to the row (doc 35 sec.3.4), so the focused row is the edited one.</summary>
    public void OnRebindRowClicked()
    {
        var canvas = _canvas;
        var focused = canvas?.FocusedElement;
        if (focused == null || focused.gameObject == null)
            return;

        if (!_rebindRows.TryGetValue(focused.gameObject, out var action))
            return;

        BeginRebindCapture(action);
    }

    private void BeginRebindCapture(string action)
    {
        _capturingAction = action;
        // The Submit edge that opened the capture is still "down" this
        // frame; consume nothing until the next frame so starting a capture
        // never rebinds the key that started it.
        _skipCaptureFrame = true;
        RefreshControlRows();
    }

    private void CancelRebindCapture()
    {
        if (_capturingAction.Length == 0)
            return;

        _capturingAction = string.Empty;
        _skipCaptureFrame = false;
        if (Screen == ShellScreen.Controls)
            RefreshControlRows();
    }

    private void UpdateRebindCapture()
    {
        if (_skipCaptureFrame)
        {
            _skipCaptureFrame = false;
            return;
        }

        // Raw device polls: the capture prompt consumes the very next
        // keyboard key or gamepad button; Escape cancels.
        if (Input.WasPressed(Keys.Escape))
        {
            CancelRebindCapture();
            return;
        }

        foreach (var key in AllKeys)
        {
            if (key == Keys.None || !Input.WasPressed(key))
                continue;
            ApplyRebind(action: _capturingAction, InputBinding.Key(key));
            return;
        }

        foreach (var button in AllButtons)
        {
            if (button == Buttons.None || !Input.WasPressed(button))
                continue;
            ApplyRebind(action: _capturingAction, InputBinding.Pad(button));
            return;
        }
    }

    private void ApplyRebind(string action, InputBinding binding)
    {
        _capturingAction = string.Empty;

        // Persistent rebinding facility (plan doc 35 sec.7): replaces the
        // captured device's bindings, keeps the other device's, and persists
        // the override to the session's rebind profile.
        var current = Input.Current?.ActionMap;
        if (current != null && current.TryGet(action, out var existing))
        {
            var kept = new List<InputBinding>();
            bool keyboardCapture = binding.Device == InputDevice.Keyboard;
            foreach (var keptBinding in existing.Bindings)
            {
                if (keyboardCapture && keptBinding.Device != InputDevice.Keyboard)
                    kept.Add(keptBinding);
                else if (!keyboardCapture && keptBinding.Device == InputDevice.Keyboard)
                    kept.Add(keptBinding);
            }
            kept.Add(binding);
            Input.RebindAction(action, kept.ToArray());
        }
        else
        {
            Input.RebindAction(action, binding);
        }

        RefreshControlRows();
    }

    // ------------------------------------------------------------------ widget factories

    private GameObject? FindWidget(string name)
        => _widgets.TryGetValue(name, out var widget) ? widget : null;

    private GameObject MakePanel(string name, float x, float y, float w, float h, Vector3 tint)
    {
        var scene = gameObject!.ContextScene!;
        var go = scene.Spawn(name, _canvasGo, true);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.LocalPosition = new Vector2(x, y);
        transform.SizeX = w;
        transform.SizeY = h;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;

        var sprite = go.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 5;
        sprite.NineSliceTop = 5;
        sprite.NineSliceRight = 5;
        sprite.NineSliceBottom = 5;
        sprite.Colour = tint;

        var panel = go.AddComponent<PanelComponent>();
        panel.Sprite = sprite;

        _widgets[name] = go;
        return go;
    }

    private GameObject MakeMenuButton(string name, string text, float y, string methodName)
        => MakeMenuButtonAt(name, text, y, methodName, (DesignWidth - 280f) * 0.5f, 280f, 56f);

    private GameObject MakeMenuButtonAt(string name, string text, float y, string methodName, float x = 500f, float w = 280f, float h = 56f)
    {
        // NOTE: one UI element per widget GO — the ButtonComponent IS the
        // interactive element here (a PanelComponent sibling would shadow it
        // in the canvas's ChildElements walk and lose focusability).
        var scene = gameObject!.ContextScene!;
        var go = scene.Spawn(name, _canvasGo, true);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.LocalPosition = new Vector2(x, y);
        transform.SizeX = w;
        transform.SizeY = h;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;

        var sprite = go.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 5;
        sprite.NineSliceTop = 5;
        sprite.NineSliceRight = 5;
        sprite.NineSliceBottom = 5;
        sprite.Colour = new Vector3(58f, 66f, 92f);

        var button = go.AddComponent<ButtonComponent>();
        button.Sprite = sprite;
        button.HoverColor = new Vector3(1.22f);
        button.Clicked = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "RpgShellMenu",
            MethodName = methodName,
        };

        var label = MakeChildLabel(go, 0f, (h - 30f) * 0.5f, text, 30f, TextOnButton);
        CenterLabelX(label, x + w * 0.5f);

        _widgets[name] = go;
        return go;
    }

    private void MakeSliderRow(string busName, string text, float y)
    {
        string rowName = "Shell" + busName + "Row";
        var scene = gameObject!.ContextScene!;

        var rowGo = scene.Spawn(rowName, _canvasGo, true);
        var rowTransform = rowGo.GetComponent<TransformComponent>()!;
        rowTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
        rowTransform.LocalPosition = new Vector2(340f, y);
        rowTransform.SizeX = 600f;
        rowTransform.SizeY = 44f;
        rowTransform.ScaleX = 1f;
        rowTransform.ScaleY = 1f;

        var label = MakeChildLabel(rowGo, 0f, 8f, text, 28f, TextPrimary);

        var sliderGo = scene.Spawn(rowName + "Slider", rowGo, true);
        var sliderTransform = sliderGo.GetComponent<TransformComponent>()!;
        sliderTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
        sliderTransform.LocalPosition = new Vector2(260f, 0f);
        sliderTransform.SizeX = 240f;
        sliderTransform.SizeY = 26f;
        sliderTransform.ScaleX = 1f;
        sliderTransform.ScaleY = 1f;

        var track = sliderGo.AddComponent<SpriteComponent>();
        track.isUI = true;
        track.TexturePath = "ui_panel";
        track.NineSliceEnabled = true;
        track.NineSliceLeft = 5;
        track.NineSliceTop = 5;
        track.NineSliceRight = 5;
        track.NineSliceBottom = 5;
        track.Colour = new Vector3(30f, 34f, 48f);

        var slider = sliderGo.AddComponent<UISliderComponent>();
        slider.Min = MinVolume;
        slider.Max = MaxVolume;
        slider.Step = 0.05f;
        slider.FillDirection = UIFillDirection.LeftToRight;
        slider.FillColor = new Vector3(120f, 190f, 255f);
        slider.FillSpritePath = "ui_panel";
        slider.ValueChanged = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "RpgShellMenu",
            MethodName = "On" + busName + "VolumeChanged",
        };

        float stored = busName switch
        {
            "Master" => MasterVolume,
            "Music" => MusicVolume,
            _ => SfxVolume,
        };
        slider.Value = stored;

        var valueLabel = MakeChildLabel(rowGo, 520f, 8f, Math.Round(stored * 100f) + "%", 28f, TextSoft);
        valueLabel.Text = Math.Round(stored * 100f) + "%";

        _widgets[rowName] = rowGo;
        _widgets[rowName + "Slider"] = sliderGo;
        _widgets[rowName + "Value"] = valueLabel.gameObject!;
    }

    private LabelComponent MakeChildLabel(GameObject parent, float x, float y, string text, float size, Vector3 color)
    {
        var scene = gameObject!.ContextScene!;
        var go = scene.Spawn(parent.Name + "Label", parent, true);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.LocalPosition = new Vector2(x, y);
        transform.SizeX = 10f;
        transform.SizeY = 10f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;

        var label = go.AddComponent<LabelComponent>();
        label.Text = text;
        label.TextSize = size;
        label.TextColor = color;
        label.FontAssetPath = Font;
        RpgRuntimeUtil.TuneReadableFont(label);
        label.isEnabled = false; // presentation-only: never steals pointer input
        return label;
    }

    private LabelComponent MakeLabel(string name, float x, float y, string text, float size, Vector3 color)
    {
        var scene = gameObject!.ContextScene!;
        var go = scene.Spawn(name, _canvasGo, true);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.LocalPosition = new Vector2(x, y);
        transform.SizeX = 10f;
        transform.SizeY = 10f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;

        var label = go.AddComponent<LabelComponent>();
        label.Text = text;
        label.TextSize = size;
        label.TextColor = color;
        label.FontAssetPath = Font;
        RpgRuntimeUtil.TuneReadableFont(label);
        label.isEnabled = false;

        _widgets[name] = go;
        return label;
    }

    private void CenterLabelX(LabelComponent label, float centerX)
    {
        var go = label.gameObject;
        if (go == null)
            return;

        var transform = go.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        float width = 0f;
        if (label.Font != null && !string.IsNullOrEmpty(label.Text))
        {
            float scale = label.TextSize / 48f;
            width = label.Font.MeasureString(label.Text).X * scale;
        }
        else
        {
            width = Math.Max(1, label.Text.Length) * label.TextSize * 0.42f;
        }

        // The label may hang off a nested widget: offset relative to the
        // parent chain's canvas-space position (GetScreenSpacePosition).
        float parentX = 0f;
        var parentTransform = go.Parent?.GetComponent<TransformComponent>();
        if (parentTransform != null && !ReferenceEquals(go.Parent, _canvasGo))
            parentX = parentTransform.GetScreenSpacePosition().X;

        transform.LocalPosition = new Vector2(centerX - width * 0.5f - parentX, transform.LocalPosition.Y);
    }

    // Palette (0-1 label contract).
    private static readonly Vector3 TextPrimary = new(0.94f, 0.95f, 0.97f);
    private static readonly Vector3 TextSoft = new(0.76f, 0.82f, 0.93f);
    private static readonly Vector3 TextGold = new(1.00f, 0.82f, 0.45f);
    private static readonly Vector3 TextOnButton = new(0.97f, 0.98f, 1.00f);
}
