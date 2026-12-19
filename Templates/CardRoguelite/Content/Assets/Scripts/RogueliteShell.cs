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
/// Professional shell for the Card Roguelite template (plan doc 35 sec.8):
/// a focus-navigable pause overlay (Resume / Restart Run / Quit to Title)
/// with explicit confirmation on Restart and Quit.
///
/// The game already owns a title/start screen and an explicit result flow,
/// so no title or options screen is added here; the deckbuilder has no
/// sensitivity/FOV knobs and its audio routes through one Master bus, so an
/// options screen would be empty.
///
/// Menu navigation uses the LANDED engine focus API: the runtime-built
/// <c>UICanvasComponent</c> enables <c>FocusNavigationEnabled</c>, so
/// arrows/Tab/gamepad d-pad move focus, Enter/Space/gamepad A submit and
/// Escape/gamepad B raise the canvas Cancel event - no authored Navigate
/// actions. While the overlay owns the scene the game controller gates its
/// gameplay input (<see cref="IsPaused"/>); the overlay only opens between
/// card resolutions (<c>CardRogueliteGame.Busy</c>), so no timeline resolves
/// underneath it.
///
/// Quit means "abandon the run and return to the title screen" - the
/// template's safe terminal for both the desktop host and editor play mode.
/// </summary>
public class RogueliteShell : ScriptComponent
{
    public enum ShellScreen { Closed, Root, ConfirmRestart, ConfirmQuit }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameScene, ShellPauseState> PauseStates = new();

    private sealed class ShellPauseState
    {
        public bool Paused;
    }

    /// <summary>True while the shell overlay owns the scene (the game's input gate).</summary>
    public static bool IsPaused(GameScene? scene)
        => scene != null && PauseStates.TryGetValue(scene, out var state) && state.Paused;

    private static void SetPaused(GameScene? scene, bool paused)
    {
        if (scene == null)
            return;
        PauseStates.GetOrCreateValue(scene).Paused = paused;
    }

    public bool IsOpen => Screen != ShellScreen.Closed;
    public ShellScreen Screen { get; private set; } = ShellScreen.Closed;

    private const int DesignWidth = 1280;
    private const int DesignHeight = 720;

    private UICanvasComponent? _canvas;
    private GameObject? _canvasGo;
    private readonly Dictionary<string, GameObject> _widgets = new(StringComparer.Ordinal);

    public override void Start()
    {
        IsActive = true;
        var scene = gameObject?.ContextScene;
        if (scene == null)
            return;

        BuildCanvas(scene);
    }

    private CardRogueliteGame? Controller
        => gameObject?.ContextScene?.Entities.FindByName("Game")?.GetComponent<CardRogueliteGame>();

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
            TargetComponentTypeName = "RogueliteShell",
            MethodName = "OnShellCancelled",
        };

        MakePanel("PauseDim", 0f, 0f, DesignWidth, DesignHeight, "ui_panel_title", new Vector3(24f, 26f, 40f));

        var title = MakeLabel("PauseTitleLabel", 0f, 208f, "PAUSED", 54f, RogueliteUi.AccentGold);
        CenterLabelX(title, DesignWidth * 0.5f);

        MakeMenuButton("PauseBtnResume", "Resume", RootY(0), "OnResumeClicked");
        MakeMenuButton("PauseBtnRestart", "Restart Run", RootY(1), "OnRestartClicked");
        MakeMenuButton("PauseBtnQuit", "Quit to Title", RootY(2), "OnQuitClicked");

        var confirmRestart = MakeLabel("PauseConfirmRestartLabel", 0f, 262f,
            "Restart the run? Cards, relics and progress are lost.", 30f, RogueliteUi.TextPrimary);
        CenterLabelX(confirmRestart, DesignWidth * 0.5f);
        MakeMenuButtonAt("PauseBtnRestartYes", "Restart", 346f, "OnRestartConfirmedClicked");
        MakeMenuButtonAt("PauseBtnRestartBack", "Back", 420f, "OnBackClicked");

        var confirmQuit = MakeLabel("PauseConfirmQuitLabel", 0f, 262f,
            "Quit to the title? The current run will be lost.", 30f, RogueliteUi.TextPrimary);
        CenterLabelX(confirmQuit, DesignWidth * 0.5f);
        MakeKitMenuButton("PauseBtnQuitYes", "Quit", 346f, "OnQuitConfirmedClicked", (DesignWidth - 320f) * 0.5f, 320f, 56f,
            "ui_button_small", "ui_button_hover", string.Empty);
        MakeMenuButtonAt("PauseBtnQuitBack", "Back", 420f, "OnBackClicked");

        // Runtime-built canvas: rebuild the child set now (the authored scene
        // path builds at load time; spawned children need one explicit pass).
        _canvas.ReloadChildren();

        ShowScreen(ShellScreen.Closed);
    }

    private static float RootY(int index) => 292f + index * 72f;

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
            // Opening: the authored Menu action (P / gamepad Back). The game
            // gates its gameplay input through IsPaused while the overlay is
            // up. Card resolutions finish first: the overlay never opens
            // mid-timeline (Busy), so nothing resolves underneath it.
            var controller = Controller;
            if (controller == null || controller.Busy)
                return;

            if (Input.WasPressed("Menu") || Input.WasPressed(Buttons.Back))
                Open();
        }
        else
        {
            // A second deliberate Restart press on the confirm screen confirms
            // (R / Y muscle memory alongside the focus-navigable buttons).
            if (Screen == ShellScreen.ConfirmRestart && Input.WasPressed("Restart"))
            {
                ConfirmRestart();
                return;
            }

            // Gamepad Back toggles closed from the root screen; Enter/Space
            // stay the engine's Submit fallback for the focused button.
            if (Screen == ShellScreen.Root && Input.WasPressed(Buttons.Back))
                Close();
        }
    }

    /// <summary>Canvas Cancel edge (Escape / gamepad B): step back or resume.</summary>
    public void OnShellCancelled()
    {
        if (!IsOpen)
            return;

        if (Screen == ShellScreen.Root)
        {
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

        SetPaused(scene, true);

        // Engine input context (plan doc 35 sec.7): gameplay press edges stop
        // firing while the overlay owns the session; the shell UI itself runs
        // on the engine focus fallbacks, which ignore contexts by design.
        // Engine input context (plan doc 35 sec.7): gameplay press edges stop
        // firing while the overlay owns the session, except Restart, which
        // the confirm screen itself consumes as the second confirming press.
        Input.PushContext("RoguelitePause", "Restart");

        ShowScreen(ShellScreen.Root);
    }

    /// <summary>Opens the overlay directly on the restart-confirmation screen (the R key's confirm flow).</summary>
    public void OpenRestartConfirm()
    {
        Open();
        if (Screen == ShellScreen.Root)
            ShowScreen(ShellScreen.ConfirmRestart);
    }

    public void Close()
    {
        if (!IsOpen)
            return;

        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.
        SetPaused(gameObject?.ContextScene, false);
        ShowScreen(ShellScreen.Closed);
    }

    public override void OnDisable()
    {
        // Never leave the run frozen or the context pushed across an editor
        // stop or scene unload.
        if (IsOpen)
            Close();
    }

    private void ShowScreen(ShellScreen screen)
    {
        Screen = screen;
        SetVisible("PauseDim", screen != ShellScreen.Closed);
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

    private void ConfirmRestart()
    {
        // Explicit confirmation happened on the ConfirmRestart screen.
        var controller = Controller;
        Close();
        controller?.ShellRestartRun();
    }

    public void OnRestartConfirmedClicked() => ConfirmRestart();

    public void OnQuitConfirmedClicked()
    {
        // Explicit confirmation happened on the ConfirmQuit screen: abandon
        // the run and return to the title screen (the template's safe
        // terminal for desktop host and editor play sessions alike).
        var controller = Controller;
        Close();
        controller?.ShellQuitToTitle();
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
        => MakeMenuButtonAt(name, text, y, methodName, (DesignWidth - 320f) * 0.5f, 320f, 56f);

    private GameObject MakeMenuButtonAt(string name, string text, float y, string methodName, float x = 480f, float w = 320f, float h = 56f)
        => MakeKitMenuButton(name, text, y, methodName, x, w, h, "ui_button", "ui_button_hover", string.Empty);

    private GameObject MakeKitMenuButton(string name, string text, float y, string methodName, float x, float w, float h, string normal, string hover, string pressed)
    {
        // NOTE: one UI element per widget GO - the ButtonComponent IS the
        // interactive element here (a PanelComponent sibling would shadow it
        // in the canvas's ChildElements walk and lose focusability).
        // Plan 34 Phase 3: kit button chrome (nine-sliced) with the kit's
        // baked hover/pressed frames wired to the button state textures; the
        // tint stays full-bright over the kit's own colors.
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
        sprite.TexturePath = normal;
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 24;
        sprite.NineSliceTop = 18;
        sprite.NineSliceRight = 24;
        sprite.NineSliceBottom = 18;
        sprite.Colour = new Vector3(255f, 255f, 255f);

        var button = go.AddComponent<ButtonComponent>();
        button.Sprite = sprite;
        button.HoverSprite = hover;
        button.ClickedSprite = pressed;
        button.HoverColor = new Vector3(1.05f);
        button.Clicked = new GameEvent
        {
            TargetGameObject = gameObject,
            TargetComponentTypeName = "RogueliteShell",
            MethodName = methodName,
        };

        var label = MakeChildLabel(go, 0f, (h - 30f) * 0.5f, text, 28f, RogueliteUi.TextOnButton);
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
        label.FontAssetPath = RogueliteUi.BodyFont;
        RogueliteUi.ApplyTracking(label);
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
        label.FontAssetPath = RogueliteUi.BodyFont;
        RogueliteUi.ApplyTracking(label);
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
}
