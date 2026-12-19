#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// Professional shell for the IsoTactics template (plan doc 35 sec.8).
/// The scene is a single scripted encounter, so the shell is deliberately
/// minimal: a focus-navigable pause overlay (Resume / Restart / Quit) with
/// explicit confirmation on Restart and Quit — no options screen (there is
/// nothing persistent to tune: audio routes through the single Master bus,
/// and the encounter has no sensitivity/FOV knobs).
///
/// Menu navigation uses the LANDED engine focus API: the runtime-built
/// <c>UICanvasComponent</c> enables <c>FocusNavigationEnabled</c>, so
/// arrows/Tab/gamepad d-pad move focus, Enter/Space/gamepad A submit and
/// Escape/gamepad B raise the canvas Cancel event — no authored Navigate
/// actions (the engine fallbacks cover keyboard and gamepad). While the
/// overlay owns the scene the <see cref="TurnSystem"/> is paused and the
/// engine input context blocks gameplay action edges.
///
/// Quit cannot reach the host process from template scripts, so a confirmed
/// quit only raises <see cref="QuitRequested"/> (plus the
/// <see cref="HostQuitHandler"/> seam a host may wire).
/// </summary>
public class TacticalPauseMenu : ScriptComponent
{
    public enum ShellScreen { Closed, Root, ConfirmRestart, ConfirmQuit }

    /// <summary>Host/test seam: invoked when a confirmed quit should end the session (e.g. MonoGame <c>Game.Exit</c>).</summary>
    public static Action? HostQuitHandler;

    /// <summary>True after the user confirmed quit on the confirm screen.</summary>
    public bool QuitRequested { get; private set; }

    public bool IsOpen => Screen != ShellScreen.Closed;
    public ShellScreen Screen { get; private set; } = ShellScreen.Closed;

    private const int DesignWidth = 1280;
    private const int DesignHeight = 720;

    private UICanvasComponent? _canvas;
    private GameObject? _canvasGo;
    private readonly Dictionary<string, GameObject> _widgets = new(StringComparer.Ordinal);
    private bool _cancelEdgeThisFrame;

    public override void Start()
    {
        IsActive = true;
        var scene = gameObject?.ContextScene;
        if (scene == null)
            return;

        BuildCanvas(scene);
    }

    private void BuildCanvas(GameScene scene)
    {
        _canvasGo = scene.Spawn("PauseCanvas", isRuntimeCreated: true);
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
        // Doc 35 sec.3.4: engine focus navigation on the shell canvas.
        _canvas.FocusNavigationEnabled = true;
        _canvas.Cancelled = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "TacticalPauseMenu",
            MethodName = "OnShellCancelled",
        };

        MakePanel("PauseDim", 0f, 0f, DesignWidth, DesignHeight, "ui_overlay_dim", new Vector3(120f, 120f, 140f));
        MakePanel("PausePanel", 400f, 168f, 480f, 388f, "ui_end_panel", new Vector3(255f, 255f, 255f));

        var title = MakeLabel("PauseTitleLabel", 0f, 200f, "PAUSED", 54f, TextGold);
        CenterLabelX(title, DesignWidth * 0.5f);

        MakeMenuButton("PauseBtnResume", "Resume", RootY(0), "OnResumeClicked");
        MakeMenuButton("PauseBtnRestart", "Restart Encounter", RootY(1), "OnRestartClicked");
        MakeMenuButton("PauseBtnQuit", "Quit", RootY(2), "OnQuitClicked");

        var confirmRestart = MakeLabel("PauseConfirmRestartLabel", 0f, 250f,
            "Restart the encounter? Unspent turns are lost.", 30f, TextPrimary);
        CenterLabelX(confirmRestart, DesignWidth * 0.5f);
        MakeMenuButtonAt("PauseBtnRestartYes", "Restart", 330f, "OnRestartConfirmedClicked");
        MakeMenuButtonAt("PauseBtnRestartBack", "Back", 404f, "OnBackClicked");

        var confirmQuit = MakeLabel("PauseConfirmQuitLabel", 0f, 250f,
            "Quit to the desktop? The encounter will be lost.", 30f, TextPrimary);
        CenterLabelX(confirmQuit, DesignWidth * 0.5f);
        MakeMenuButtonAt("PauseBtnQuitYes", "Quit", 330f, "OnQuitConfirmedClicked");
        MakeMenuButtonAt("PauseBtnQuitBack", "Back", 404f, "OnBackClicked");

        // Runtime-built canvas: rebuild the child set now (the authored scene
        // path builds at load time; spawned children need one explicit pass).
        _canvas.ReloadChildren();

        ShowScreen(ShellScreen.Closed);
    }

    private static float RootY(int index) => 286f + index * 72f;

    // ------------------------------------------------------------------ per-frame

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
        {
            if (IsOpen)
                Close();
            return;
        }

        if (!IsOpen)
        {
            // Opening: the authored Menu action (P / gamepad Start) only.
            // Escape stays the in-game Cancel (backs out of tactic menus),
            // so the canvas Cancel edge opens nothing here; while the
            // overlay is up, Cancel closes/backsteps via OnShellCancelled.
            if (Input.WasPressed("Menu") || Input.WasPressed(Buttons.Start))
                Open();
        }
        else if (Screen == ShellScreen.Root && Input.WasPressed(Buttons.Start))
        {
            // Gamepad Start toggles closed; Enter/Space remain the engine's
            // Submit fallback for the focused button.
            Close();
        }

        _cancelEdgeThisFrame = false;
    }

    /// <summary>Canvas Cancel edge (Escape / gamepad B): open, resume, or step back.</summary>
    public void OnShellCancelled()
    {
        _cancelEdgeThisFrame = true;

        if (!IsOpen)
            return;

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
        if (scene == null)
            return;

        var turn = scene.Systems?.GetSystem<TurnSystem>();
        if (turn == null)
            return;

        turn.Paused = true;

        // Engine input context (plan doc 35 sec.7): gameplay press edges stop
        // firing while the overlay owns the session; the shell UI itself runs
        // on the engine focus fallbacks, which ignore contexts by design.
        Input.PushContext("IsoPause");

        Screen = ShellScreen.Root;
        ShowScreen(ShellScreen.Root);
    }

    public void Close()
    {
        if (!IsOpen)
            return;

        if (gameObject?.ContextScene?.Systems?.GetSystem<TurnSystem>() is { } turn)
            turn.Paused = false;

        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.
        ShowScreen(ShellScreen.Closed);
    }

    public override void OnDisable()
    {
        // Never leave the encounter frozen or the context pushed across an
        // editor stop or scene unload.
        if (IsOpen)
            Close();
    }

    private void ShowScreen(ShellScreen screen)
    {
        Screen = screen;
        SetVisible("PauseDim", screen != ShellScreen.Closed);
        SetVisible("PausePanel", screen != ShellScreen.Closed);
        SetVisible("PauseTitleLabel", screen == ShellScreen.Root);
        SetVisible("PauseBtnResume", screen == ShellScreen.Root);
        SetVisible("PauseBtnRestart", screen == ShellScreen.Root);
        SetVisible("PauseBtnQuit", screen == ShellScreen.Root);

        SetVisible("PauseConfirmRestartLabel", screen == ShellScreen.ConfirmRestart);
        SetVisible("PauseBtnRestartYes", screen == ShellScreen.ConfirmRestart);
        SetVisible("PauseBtnRestartBack", screen == ShellScreen.ConfirmRestart);

        SetVisible("PauseConfirmQuitLabel", screen == ShellScreen.ConfirmQuit);
        SetVisible("PauseBtnQuitYes", screen == ShellScreen.ConfirmQuit);
        SetVisible("PauseBtnQuitBack", screen == ShellScreen.ConfirmQuit);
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

    public void OnRestartClicked() => ShowScreen(ShellScreen.ConfirmRestart);

    public void OnQuitClicked() => ShowScreen(ShellScreen.ConfirmQuit);

    public void OnBackClicked() => ShowScreen(ShellScreen.Root);

    public void OnRestartConfirmedClicked()
    {
        // Explicit confirmation happened on the ConfirmRestart screen.
        var scene = gameObject?.ContextScene;
        Close();
        scene?.Systems?.GetSystem<TurnSystem>()?.ResetEncounter();
    }

    public void OnQuitConfirmedClicked()
    {
        // Explicit confirmation happened on the ConfirmQuit screen. Template
        // scripts cannot reach the host process, so quit only raises the
        // request (and the HostQuitHandler seam a host may wire); restoring
        // the encounter first keeps an editor session interactive.
        QuitRequested = true;
        Close();
        HostQuitHandler?.Invoke();
    }

    // ------------------------------------------------------------------ widget factories

    private GameObject MakePanel(string name, float x, float y, float w, float h, string texture, Vector3 tint)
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
        sprite.TexturePath = texture;
        sprite.Colour = tint;

        var panel = go.AddComponent<PanelComponent>();
        panel.Sprite = panel.gameObject.GetComponent<SpriteComponent>();

        _widgets[name] = go;
        return go;
    }

    private GameObject MakeMenuButton(string name, string text, float y, string methodName)
        => MakeMenuButtonAt(name, text, y, methodName, (DesignWidth - 300f) * 0.5f, 300f, 54f);

    private GameObject MakeMenuButtonAt(string name, string text, float y, string methodName, float x = 490f, float w = 300f, float h = 54f)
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
        sprite.TexturePath = "ui_end_panel";
        sprite.Colour = new Vector3(210f, 216f, 236f);

        var button = go.AddComponent<ButtonComponent>();
        button.Sprite = sprite;
        button.HoverColor = new Vector3(1.22f);
        button.Clicked = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "TacticalPauseMenu",
            MethodName = methodName,
        };

        var label = MakeChildLabel(go, 0f, (h - 30f) * 0.5f, text, 28f, TextPrimary);
        CenterLabelX(label, x + w * 0.5f);

        _widgets[name] = go;
        return go;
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
        label.FontAssetPath = "Kenney Future";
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
        label.FontAssetPath = "Kenney Future";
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

    // Palette (0-1 label contract, matching TacticalHud's colors).
    private static readonly Vector3 TextPrimary = new(0.94f, 0.95f, 0.97f);
    private static readonly Vector3 TextGold = new(1.00f, 0.82f, 0.45f);
}
