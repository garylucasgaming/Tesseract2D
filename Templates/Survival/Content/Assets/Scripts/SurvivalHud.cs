#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// Pull-based HUD/panel presenter for the Survival template. Every frame it
/// refreshes the always-on HUD labels (health/XP/level, tech + stat point
/// badges, day-night clock) from cached controller references, and refreshes
/// panel content (inventory list, crafting recipes, tech tree, stats
/// allocation, build cards) only while that panel is open — closed panels
/// early-out instead of scanning the scene (doc 35 §6.4). Panel visibility
/// itself toggles from the Inventory/Crafting/Tech/Stats/Build input actions.
/// <para>
/// The HUD also owns the professional shell (plan doc 35 §8): the Menu action
/// or window focus loss opens the pause overlay (script-authored buttons under
/// the HUD canvas), which stops every world-simulation script through the
/// template-local <c>SurvivalRuntimeUtil.SetPaused</c> flag plus the engine
/// input context, and offers Resume / Options (volume + rebinding via the
/// engine's persistent rebind facility) / Controls (generated from the ACTIVE
/// bindings) / Quit with confirmation.
/// </para>
/// </summary>
public class SurvivalHud : ScriptComponent
{
    private readonly Dictionary<string, bool> _panelOpen = new(StringComparer.OrdinalIgnoreCase)
    {
        ["inventory"] = false,
        ["tech"] = false,
        ["stats"] = false,
        ["build"] = false,
    };

    private readonly Dictionary<string, GameObject?> _panelRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GameObject> _recipeButtons = new();
    private readonly List<LabelComponent> _recipeLabels = new();
    private readonly List<SpriteComponent> _recipeSprites = new();
    private readonly List<RecipeButtonComponent> _recipeButtonComponents = new();
    private readonly List<bool> _recipeUsed = new();
    private readonly List<GameObject> _buildButtons = new();
    private readonly List<LabelComponent> _buildLabels = new();
    private readonly List<SpriteComponent> _buildSprites = new();
    private readonly List<BuildButtonComponent> _buildButtonComponents = new();
    private readonly List<bool> _buildUsed = new();
    private bool _recipeButtonsBuilt;
    private bool _buildButtonsBuilt;
    private bool _started;
    // doc 35 §6.4: controller references are cached after the first lookup so
    // the per-frame refresh never re-scans the scene for live controllers.
    private StatsController? _stats;
    private TechController? _tech;
    private InventoryController? _inventory;
    private DayNightCycle? _cycle;
    private Crafter? _crafter;
    private BuildPlacer? _builder;
    private Harvester? _harvester;

    /// <summary>Test hook: scene-wide FindComponent scans issued by the HUD.</summary>
    public int ControllerScans { get; private set; }

    /// <summary>Test hook: cached-controller hits (no scan) served by the HUD.</summary>
    public int CachedControllerHits { get; private set; }

    /// <summary>Test hook: closed-panel content refreshes actually performed.</summary>
    public int PanelRefreshCount { get; private set; }

    public const int MaxRecipeButtons = 16;
    public const int MaxBuildButtons = 8;
    private const int RecipeColumns = 2;
    private const int RecipeRows = 8;
    private const int RecipeButtonWidth = 308;
    private const int RecipeButtonHeight = 46;
    private const int RecipeColumnGap = 10;
    private const int RecipeRowGap = 4;
    private const int InventoryPanelX = 160;
    private const int InventoryPanelY = 118;
    private const int RecipeGridX = 456;
    private const int RecipeGridY = 196;
    private const int BuildPanelX = 250;
    private const int BuildPanelY = 150;
    private const int BuildGridX = 274;
    private const int BuildGridY = 220;
    private const int BuildButtonWidth = 350;
    private const int BuildButtonHeight = 56;
    private const int BuildColumnGap = 16;
    private const int BuildRowGap = 6;
    private const int BuildRowsPerColumn = 4;
    private static readonly Vector3 ReadyColor = new(0.50f, 0.95f, 0.65f);
    private static readonly Vector3 NeedColor = new(1.0f, 0.80f, 0.44f);
    private static readonly Vector3 LockedColor = new(0.60f, 0.69f, 0.80f);
    private static readonly Vector3 CraftingColor = new(0.40f, 0.90f, 0.83f);

    public string LastMessage { get; private set; } = string.Empty;

    private static readonly Dictionary<string, string> PanelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["inventory"] = "InventoryPanel",
        ["tech"] = "TechPanel",
        ["stats"] = "StatsPanel",
        ["build"] = "BuildPanel",
    };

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

    /// <summary>Test hook: true while the pause overlay owns gameplay.</summary>
    public bool IsPaused => _paused;

    /// <summary>Test hook: which shell screen is open ("pause" / "options" / "controls"), or "none".</summary>
    public string ShellScreen => _paused ? _shellScreen : "none";

    /// <summary>Test hook: the action currently waiting for a rebind key, or null.</summary>
    public string? PendingRebindAction => _rebindAction;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        _started = true;

        EnsureShellUi();
        RefreshControlsText();
        EnsureRecipeButtons();
        EnsureBuildButtons();
        EnsurePortrait();
        TuneFonts();
        RefreshPanels();
        RefreshLabels();
    }
    private void EnsureStarted()
    {
        if(!_started)
            Start();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
        {
            // Play ended / editor stopped: never leave the pause context pushed
            // across a scene change or editor stop (doc 35 §8: resume restores
            // exactly).
            if(_paused)
                UnpauseShell(scene);
            return;
        }
        EnsureStarted();

        if(_paused)
        {
            UpdateShellPaused(scene);
            return;
        }

        // Shell/menu ownership (plan doc 35 §8): the Menu action or window
        // focus loss pauses gameplay through the template-local scene runtime
        // flag; while paused this script stops processing panel toggles.
        // Menu and Cancel share the Escape binding: with a panel open Esc
        // closes it first; with no panel open Esc opens the pause overlay.
        var anyPanelOpen = _panelOpen.Values.Any(open => open);
        if(!Input.HasFocus)
        {
            PauseShell(scene);
            return;
        }
        if(Input.WasPressed("Menu") && !anyPanelOpen)
            PauseShell(scene);
        else if(Input.WasPressed("Cancel"))
            CloseAllPanels();

        if(Input.WasPressed("Inventory"))
            TogglePanel("inventory");
        if(Input.WasPressed("Crafting"))
            TogglePanel("inventory");
        if(Input.WasPressed("Tech"))
            TogglePanel("tech");
        if(Input.WasPressed("Stats"))
            TogglePanel("stats");
        if(Input.WasPressed("Build"))
            TogglePanel("build");
        if(Input.WasPressed("Cancel"))
            CloseAllPanels();

        // Content-pipeline TTF fonts arrive with collapsed glyph advances;
        // applying a small native spacing keeps every HUD label legible.
        // doc 35 sec. 3.3: that spacing is now recorded on each label once
        // (Start / label creation) and the engine applies it to the loaded
        // SpriteFont at font-load time -- no per-frame font traversal here.
        RefreshLabels();
    }

    // ------------------------------------------------------------------
    // Professional shell: pause / options / controls / quit (plan doc 35 §8)
    // ------------------------------------------------------------------

    private UICanvasComponent? ShellCanvas(GameScene? scene)
        => _canvas ??= SurvivalRuntimeUtil.FindComponent<UICanvasComponent>(scene);

    private void UpdateShellPaused(GameScene scene)
    {
        // Rebind capture owns the keyboard first: Escape cancels the capture
        // instead of resuming (doc 35 §8.3).
        if(_rebindAction != null)
        {
            UpdateRebindCapture(scene, _rebindAction);
            return;
        }

        if(Input.WasPressed("Menu"))
            UnpauseShell(scene);
    }

    private void PauseShell(GameScene? scene)
    {
        if(_paused)
            return;
        _paused = true;
        SurvivalRuntimeUtil.SetPaused(scene, true);

        // Engine input context (plan doc 35 §7): only the menu action stays
        // enabled, so no gameplay press edge can fire while the overlay is up.
        Input.PushContext("SurvivalPause", "Menu");
        CloseAllPanels();

        // Engine focus fallbacks (§3.4): arrows/Tab/d-pad move focus between
        // the shell buttons and Enter/Space/A activates the focused one. The
        // HUD canvas only enables it while the overlay is up so in-game HUD
        // buttons are unaffected during play.
        var canvas = ShellCanvas(scene);
        if(canvas != null)
            canvas.FocusNavigationEnabled = true;

        SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
        ShowShellScreen("pause");
    }

    private void UnpauseShell(GameScene? scene)
    {
        if(!_paused)
            return;
        _paused = false;
        _rebindAction = null;
        SurvivalRuntimeUtil.SetPaused(scene, false);
        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.

        var canvas = ShellCanvas(scene);
        if(canvas != null)
            canvas.FocusNavigationEnabled = false;
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
    }

    /// <summary>Rebuilds the shell label texts for the current screen.</summary>
    private void RefreshShellLabels()
    {
        var scene = gameObject?.ContextScene;
        SetShellLabel(scene, "PauseMasterLabel", VolumeLabelText("Master", SurvivalShellSettings.MasterVolume));
        SetShellLabel(scene, "PauseMusicLabel", VolumeLabelText("Music", SurvivalShellSettings.MusicVolume));
        SetShellLabel(scene, "PauseSfxLabel", VolumeLabelText("Sfx", SurvivalShellSettings.SfxVolume));
        SetShellLabel(scene, "PauseRebindLabel",
            _rebindAction != null ? $"Press a key to rebind {_rebindAction} (Esc cancels)" : string.Empty);
        SetShellLabel(scene, "PauseQuitLabel", string.Empty);
        RefreshControlsText();
    }

    private static string VolumeLabelText(string name, float volume)
        => $"{name} {MathF.Round(volume * 100f)}%";

    private void SetShellLabel(GameScene? scene, string entityName, string text)
    {
        if(_shellLabels.TryGetValue(entityName, out var label) && label != null)
        {
            label.Text = text;
            return;
        }

        // Re-resolve once (shell UI is built lazily; after that labels are cached).
        var found = SurvivalRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        _shellLabels[entityName] = found;
        if(found != null)
            found.Text = text;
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
        if(panel != null)
            panel.IsActive = visible;
    }

    /// <summary>Entry point for every shell button click (via ShellButtonComponent).</summary>
    public void ShellMenuAction(string action)
    {
        if(!_paused || string.IsNullOrWhiteSpace(action))
            return;

        var scene = gameObject?.ContextScene;
        switch(action)
        {
            case "resume":
                UnpauseShell(scene);
                return;
            case "options":
            case "controls":
            case "back":
                ShowShellScreen(action == "back" ? "pause" : action);
                return;
            case "master-down":
                SurvivalShellSettings.AdjustMasterVolume(-0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "master-up":
                SurvivalShellSettings.AdjustMasterVolume(0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "music-down":
                SurvivalShellSettings.AdjustMusicVolume(-0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "music-up":
                SurvivalShellSettings.AdjustMusicVolume(0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "sfx-down":
                SurvivalShellSettings.AdjustSfxVolume(-0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "sfx-up":
                SurvivalShellSettings.AdjustSfxVolume(0.1f);
                SurvivalRuntimeUtil.ApplyShellAudioSettings(scene);
                RefreshShellLabels();
                return;
            case "rebind-interact":
                StartRebind("Interact");
                return;
            case "rebind-attack":
                StartRebind("Attack");
                return;
            case "quit":
                TryQuit(scene);
                return;
        }
    }

    private void StartRebind(string actionName)
    {
        _rebindAction = actionName;
        RefreshShellLabels();
    }

    /// <summary>
    /// Capture mode for keyboard rebinding through the engine's persistent
    /// rebind facility (plan doc 35 §7: InputManager.RebindAction persists to
    /// the session's rebind profile). The first keyboard/mouse binding of the
    /// action is replaced; other bindings (gamepad, extra keys) are kept.
    /// </summary>
    private void UpdateRebindCapture(GameScene scene, string actionName)
    {
        if(Input.WasPressed(Keys.Escape))
        {
            _rebindAction = null;
            RefreshShellLabels();
            return;
        }

        foreach(Keys key in Enum.GetValues<Keys>())
        {
            if(key == Keys.None || !Input.WasPressed(key))
                continue;

            RebindFirstKeyboardBinding(actionName, key);
            _rebindAction = null;
            RefreshControlsText();
            RefreshShellLabels();
            return;
        }
    }

    private static void RebindFirstKeyboardBinding(string actionName, Keys newKey)
    {
        var map = Input.Current?.ActionMap;
        if(map == null || !map.TryGet(actionName, out var action))
            return;

        var bindings = new List<InputBinding>(action.Bindings.Count);
        var replaced = false;
        foreach(var binding in action.Bindings)
        {
            if(!replaced && binding.Device == InputDevice.Keyboard)
            {
                bindings.Add(InputBinding.Key(newKey));
                replaced = true;
            }
            else
            {
                bindings.Add(binding);
            }
        }

        if(!replaced)
            bindings.Add(InputBinding.Key(newKey));

        // Persists the override to the session rebind profile automatically
        // (InputManager.RebindAction → PersistOverride, plan doc 35 §7).
        Input.Current?.RebindAction(actionName, bindings);
    }

    private void TryQuit(GameScene? scene)
    {
        var now = DateTime.UtcNow;
        if((now - _quitArmedAt).TotalSeconds > QuitConfirmSeconds)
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
        if(entry != null && string.Equals(entry.GetName().Name, "Survival.Desktop", StringComparison.OrdinalIgnoreCase))
        {
            Environment.Exit(0);
            return;
        }

        SetShellLabel(scene, "PauseQuitLabel", "Quit is available in the standalone desktop host");
        UnpauseShell(scene);
    }

    /// <summary>
    /// Controls screen generated from the ACTIVE bindings (doc 35 §8.4):
    /// refreshes the authored HUD hint line and the shell controls label from
    /// the loaded action map, so a rebind is immediately reflected.
    /// </summary>
    public void RefreshControlsText()
    {
        var text = SurvivalRuntimeUtil.BuildControlsText();
        if(string.IsNullOrWhiteSpace(text))
            return;

        var scene = gameObject?.ContextScene;
        SurvivalRuntimeUtil.SetLabelText(scene, "ControlsLabel", text);
        SetShellLabel(scene, "PauseControlsText", text);
    }

    private void EnsureShellUi()
    {
        if(_shellBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if(scene?.Entities == null)
            return;
        var canvasEntity = SurvivalRuntimeUtil.FindEntity(scene, "HUDCanvas");
        if(canvasEntity == null)
            return;
        _shellBuilt = true;
        _canvas = canvasEntity.GetComponent<UICanvasComponent>();

        const string font = "Kenney Future Narrow";
        var titleColor = new Vector3(1.0f, 0.95f, 0.80f);
        var textColor = new Vector3(0.72f, 0.80f, 0.90f);

        // -- Pause overlay (first in canvas draw order so focus navigation
        //    enters it before any other runtime HUD button). --
        _pauseRoot = SpawnShellPanel(scene, canvasEntity, "PausePanel", new Vector2(400, 160), new Vector2(480, 440));
        AddShellLabel(scene, _pauseRoot, "PauseTitle", "PAUSED", new Vector2(40, 24), new Vector2(400, 60), font, 56f, titleColor);
        AddShellButton(scene, _pauseRoot, "PauseResumeButton", "RESUME", "resume", new Vector2(40, 110), new Vector2(400, 56), font, textColor);
        AddShellButton(scene, _pauseRoot, "PauseOptionsButton", "OPTIONS", "options", new Vector2(40, 180), new Vector2(400, 56), font, textColor);
        AddShellButton(scene, _pauseRoot, "PauseControlsButton", "CONTROLS", "controls", new Vector2(40, 250), new Vector2(400, 56), font, textColor);
        AddShellButton(scene, _pauseRoot, "PauseQuitButton", "QUIT", "quit", new Vector2(40, 320), new Vector2(400, 56), font, textColor);
        AddShellLabel(scene, _pauseRoot, "PauseQuitLabel", string.Empty, new Vector2(40, 388), new Vector2(400, 40), font, 28f, titleColor);

        // -- Options screen: volume rows + keyboard rebinding rows. --
        _optionsRoot = SpawnShellPanel(scene, canvasEntity, "PauseOptionsPanel", new Vector2(340, 100), new Vector2(600, 580));
        AddShellLabel(scene, _optionsRoot, "PauseOptionsTitle", "OPTIONS", new Vector2(30, 20), new Vector2(540, 56), font, 44f, titleColor);
        AddShellButton(scene, _optionsRoot, "PauseMasterDownButton", "-", "master-down", new Vector2(60, 100), new Vector2(64, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseMasterLabel", string.Empty, new Vector2(150, 108), new Vector2(300, 40), font, 38f, textColor);
        AddShellButton(scene, _optionsRoot, "PauseMasterUpButton", "+", "master-up", new Vector2(476, 100), new Vector2(64, 56), font, textColor);
        AddShellButton(scene, _optionsRoot, "PauseMusicDownButton", "-", "music-down", new Vector2(60, 175), new Vector2(64, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseMusicLabel", string.Empty, new Vector2(150, 183), new Vector2(300, 40), font, 38f, textColor);
        AddShellButton(scene, _optionsRoot, "PauseMusicUpButton", "+", "music-up", new Vector2(476, 175), new Vector2(64, 56), font, textColor);
        AddShellButton(scene, _optionsRoot, "PauseSfxDownButton", "-", "sfx-down", new Vector2(60, 250), new Vector2(64, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseSfxLabel", string.Empty, new Vector2(150, 258), new Vector2(300, 40), font, 38f, textColor);
        AddShellButton(scene, _optionsRoot, "PauseSfxUpButton", "+", "sfx-up", new Vector2(476, 250), new Vector2(64, 56), font, textColor);
        AddShellButton(scene, _optionsRoot, "PauseRebindInteractButton", "REBIND INTERACT", "rebind-interact", new Vector2(60, 330), new Vector2(480, 56), font, textColor);
        AddShellButton(scene, _optionsRoot, "PauseRebindAttackButton", "REBIND ATTACK", "rebind-attack", new Vector2(60, 400), new Vector2(480, 56), font, textColor);
        AddShellLabel(scene, _optionsRoot, "PauseRebindLabel", string.Empty, new Vector2(60, 468), new Vector2(480, 30), font, 26f, titleColor);
        AddShellButton(scene, _optionsRoot, "PauseOptionsBackButton", "BACK", "back", new Vector2(60, 510), new Vector2(480, 56), font, textColor);

        // -- Controls screen: text generated from the ACTIVE bindings. --
        _controlsRoot = SpawnShellPanel(scene, canvasEntity, "PauseControlsPanel", new Vector2(240, 90), new Vector2(800, 560));
        AddShellLabel(scene, _controlsRoot, "PauseControlsTitle", "CONTROLS", new Vector2(30, 16), new Vector2(740, 56), font, 44f, titleColor);
        AddShellLabel(scene, _controlsRoot, "PauseControlsText", string.Empty, new Vector2(30, 84), new Vector2(740, 386), font, 22f, textColor);
        AddShellButton(scene, _controlsRoot, "PauseControlsBackButton", "BACK", "back", new Vector2(160, 486), new Vector2(480, 56), font, textColor);

        // Everything starts hidden; PauseShell/ShowShellScreen opens it.
        SetShellRootVisible(_pauseRoot, false);
        SetShellRootVisible(_optionsRoot, false);
        SetShellRootVisible(_controlsRoot, false);
    }

    // Baked 96x96 portrait set (plan 34 §3.4 item 6): static top-bar portrait
    // sprite. Purely additive UI art; no panel/scan behavior changes.
    private void EnsurePortrait()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || SurvivalRuntimeUtil.FindEntity(scene, "HudPortrait") != null)
            return;
        var entity = scene.Spawn("HudPortrait", isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = new Vector2(1180, 16);
        transform.LocalPosition = new Vector2(1180, 16);
        transform.Size = new Vector2(64, 64);
        transform.Scale = Vector2.One;
        var sprite = entity.AddComponent<SpriteComponent>();
        // Portrait: HEAD-era Survival has no baked portrait texture; show the
        // player's own sprite (units sheet slice 0) instead.
        sprite.isUI = true;
        sprite.SpriteSheetPath = "units";
        sprite.SliceIndex = 0;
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
        GameObject parent,
        string name,
        string text,
        string action,
        Vector2 position,
        Vector2 size,
        string font,
        Vector3 color)
    {
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_hud_slot";

        var button = entity.AddComponent<ButtonComponent>();
        button.Clicked = new GameEvent
        {
            TargetGameObject = entity,
            TargetComponentTypeName = "ShellButtonComponent",
            MethodName = "Click",
        };
        // UICanvasComponent rebuilds ChildElements during Render; register
        // immediately too so headless input dispatch and first-frame clicks
        // see the runtime button.
        ShellCanvas(scene)?.ChildElements.Add(button);

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = 40f;
        label.TextColor = color;
        label.Text = text;
        SurvivalRuntimeUtil.TuneReadableFont(label); // doc 35 sec. 3.3: tracking at config time

        var shellButton = entity.AddComponent<ShellButtonComponent>();
        shellButton.Action = action;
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
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = color;
        label.Text = text;
        SurvivalRuntimeUtil.TuneReadableFont(label); // doc 35 sec. 3.3: tracking at config time

        _shellLabels[name] = label;
    }

    private void EnsureRecipeButtons()
    {
        if(_recipeButtonsBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if(scene?.Entities == null)
            return;
        var panel = SurvivalRuntimeUtil.FindEntity(scene, "InventoryPanel");
        if(panel == null)
            return;
        _recipeButtonsBuilt = true;

        var font = "Kenney Future Narrow";
        for(var i = 0; i < MaxRecipeButtons; i++)
        {
            var column = i / RecipeRows;
            var row = i % RecipeRows;
            var x = RecipeGridX + column * (RecipeButtonWidth + RecipeColumnGap);
            var y = RecipeGridY + row * (RecipeButtonHeight + RecipeRowGap);

            var entity = scene.Spawn($"RecipeButton{i}", panel, isRuntimeCreated: true);
            var transform = entity.GetComponent<TransformComponent>()!;
            transform.Origin = TransformComponent.TransformOrigin.TopLeft;
            transform.WorldPosition = new Vector2(x, y);
            transform.LocalPosition = new Vector2(x - InventoryPanelX, y - InventoryPanelY);
            transform.Size = new Vector2(RecipeButtonWidth, RecipeButtonHeight);
            transform.Scale = Vector2.One;

            var sprite = entity.AddComponent<SpriteComponent>();
            sprite.isUI = true;
            sprite.TexturePath = "ui_hud_recipe_locked";

            var button = entity.AddComponent<ButtonComponent>();
            button.Clicked = new GameEvent
            {
                TargetGameObject = entity,
                TargetComponentTypeName = "RecipeButtonComponent",
                MethodName = "Click",
            };
            // UICanvasComponent rebuilds ChildElements during Render; register
            // immediately too so headless input dispatch and first-frame clicks
            // see the runtime button.
            SurvivalRuntimeUtil.FindComponent<UICanvasComponent>(scene)?.ChildElements.Add(button);

            var label = entity.AddComponent<LabelComponent>();
            label.FontAssetPath = font;
            label.TextSize = 44f;
            label.TextColor = LockedColor;
            label.Text = string.Empty;
            SurvivalRuntimeUtil.TuneReadableFont(label); // doc 35 sec. 3.3: tracking at config time

            var recipeButton = entity.AddComponent<RecipeButtonComponent>();
            recipeButton.RecipeName = string.Empty;

            _recipeButtons.Add(entity);
            _recipeSprites.Add(sprite);
            _recipeLabels.Add(label);
            _recipeButtonComponents.Add(recipeButton);
            _recipeUsed.Add(false);
        }
    }

    /// <summary>Called by a recipe button click; queues that recipe immediately.</summary>
    public void CraftRecipeFromUi(string recipeName)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        var crafter = SurvivalRuntimeUtil.FindComponent<Crafter>(scene);
        if(crafter == null)
            return;
        crafter.Craft(recipeName);
        LastMessage = crafter.LastMessage;
        RefreshLabels();
    }

    private void RefreshRecipeButtons(GameScene scene, Crafter crafter)
    {
        EnsureRecipeButtons();
        if(!_recipeButtonsBuilt)
            return;

        var entries = new List<(RecipeDataComponent Row, bool Ready, string Reason)>();
        foreach(var row in crafter.GetRecipeRows())
        {
            var ready = crafter.CanCraftRecipe(row, out var reason);
            entries.Add((row, ready, reason));
        }
        var sorted = entries
            .OrderBy(e => e.Ready ? 0 : ReasonGroup(e.Reason))
            .ThenBy(e => e.Row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRecipeButtons)
            .ToList();

        var panelOpen = IsPanelOpen("inventory");
        for(var i = 0; i < _recipeButtons.Count; i++)
        {
            var used = i < sorted.Count;
            var transform = _recipeButtons[i].GetComponent<TransformComponent>();
            if(!used)
            {
                if(_recipeUsed[i] || panelOpen)
                {
                    _recipeLabels[i].Text = string.Empty;
                    _recipeSprites[i].TexturePath = "ui_hud_recipe_locked";
                    _recipeButtonComponents[i].RecipeName = string.Empty;
                    _recipeUsed[i] = false;
                    if(transform != null)
                        transform.Scale = Vector2.Zero;
                }
                continue;
            }

            if(!_recipeUsed[i] && panelOpen && transform != null)
                transform.Scale = Vector2.One;
            _recipeUsed[i] = true;

            var entry = sorted[i];
            var row = entry.Row;
            _recipeButtonComponents[i].RecipeName = row.DisplayName;

            var craftingThis = crafter.IsCrafting &&
                string.Equals(crafter.PendingRecipe, row.DisplayName, StringComparison.OrdinalIgnoreCase);
            string text;
            Vector3 color;
            var readyVisual = entry.Ready || craftingThis;
            if(craftingThis)
            {
                text = $"CRAFTING {row.DisplayName} {crafter.CraftProgress * 100f:0}%";
                color = CraftingColor;
            }
            else
            {
                var cost = FormatIngredients(row);
                text = entry.Ready
                    ? $"{row.DisplayName}  [{cost}]  CRAFT"
                    : $"{row.DisplayName}  [{cost}]  {StatusTag(entry.Reason)}";
                if(entry.Ready)
                    color = ReadyColor;
                else if(entry.Reason.StartsWith("Missing ingredients", StringComparison.OrdinalIgnoreCase))
                    color = NeedColor;
                else
                    color = LockedColor;
            }

            if(_recipeLabels[i].Text != text)
                _recipeLabels[i].Text = text;
            if(_recipeLabels[i].TextColor != color)
                _recipeLabels[i].TextColor = color;

            var texture = readyVisual ? "ui_hud_recipe_ready" : "ui_hud_recipe_locked";
            if(_recipeSprites[i].TexturePath != texture)
                _recipeSprites[i].TexturePath = texture;
        }
    }

    private static string FormatIngredients(RecipeDataComponent row)
    {
        if(row.Ingredients == null || row.Ingredients.Count == 0)
            return "free";
        var parts = new List<string>();
        for(var i = 0; i < row.Ingredients.Count; i++)
        {
            var count = row.IngredientCounts != null && i < row.IngredientCounts.Count
                ? row.IngredientCounts[i]
                : 1;
            parts.Add($"{row.Ingredients[i]} x{count}");
        }
        return string.Join(", ", parts);
    }

    private static int ReasonGroup(string reason)
    {
        if(reason.StartsWith("Missing ingredients", StringComparison.OrdinalIgnoreCase))
            return 1;
        if(reason.Contains("station", StringComparison.OrdinalIgnoreCase))
            return 2;
        if(reason.Contains("tech", StringComparison.OrdinalIgnoreCase) ||
           reason.Contains("locked", StringComparison.OrdinalIgnoreCase))
            return 3;
        return 2;
    }

    private static string StatusTag(string reason)
    {
        if(reason.StartsWith("Missing ingredients", StringComparison.OrdinalIgnoreCase))
            return "NEED ITEMS";
        if(reason.Contains("station", StringComparison.OrdinalIgnoreCase))
            return "STATION";
        if(reason.Contains("tech", StringComparison.OrdinalIgnoreCase) ||
           reason.Contains("locked", StringComparison.OrdinalIgnoreCase))
            return "TECH LOCK";
        return "LOCKED";
    }

    private void EnsureBuildButtons()
    {
        if(_buildButtonsBuilt)
            return;
        var scene = gameObject?.ContextScene;
        if(scene?.Entities == null)
            return;
        var panel = SurvivalRuntimeUtil.FindEntity(scene, "BuildPanel");
        if(panel == null)
            return;
        _buildButtonsBuilt = true;

        for(var i = 0; i < MaxBuildButtons; i++)
        {
            var column = i / BuildRowsPerColumn;
            var row = i % BuildRowsPerColumn;
            var x = BuildGridX + column * (BuildButtonWidth + BuildColumnGap);
            var y = BuildGridY + row * (BuildButtonHeight + BuildRowGap);

            var entity = scene.Spawn($"BuildButton{i}", panel, isRuntimeCreated: true);
            var transform = entity.GetComponent<TransformComponent>()!;
            transform.Origin = TransformComponent.TransformOrigin.TopLeft;
            transform.WorldPosition = new Vector2(x, y);
            transform.LocalPosition = new Vector2(x - BuildPanelX, y - BuildPanelY);
            transform.Size = new Vector2(BuildButtonWidth, BuildButtonHeight);
            transform.Scale = Vector2.One;

            var sprite = entity.AddComponent<SpriteComponent>();
            sprite.isUI = true;
            sprite.TexturePath = "ui_hud_build_locked";

            var button = entity.AddComponent<ButtonComponent>();
            button.Clicked = new GameEvent
            {
                TargetGameObject = entity,
                TargetComponentTypeName = "BuildButtonComponent",
                MethodName = "Click",
            };
            SurvivalRuntimeUtil.FindComponent<UICanvasComponent>(scene)?.ChildElements.Add(button);

            var label = entity.AddComponent<LabelComponent>();
            label.FontAssetPath = "Kenney Future Narrow";
            label.TextSize = 44f;
            label.TextColor = LockedColor;
            label.Text = string.Empty;
            SurvivalRuntimeUtil.TuneReadableFont(label); // doc 35 sec. 3.3: tracking at config time

            var buildButton = entity.AddComponent<BuildButtonComponent>();
            buildButton.BuildingName = string.Empty;

            _buildButtons.Add(entity);
            _buildSprites.Add(sprite);
            _buildLabels.Add(label);
            _buildButtonComponents.Add(buildButton);
            _buildUsed.Add(false);
        }
    }

    /// <summary>Called by a building button click; places that building near the player.</summary>
    public void BuildFromUi(string buildingName)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        var builder = SurvivalRuntimeUtil.FindComponent<BuildPlacer>(scene);
        if(builder == null)
            return;
        builder.TryPlaceNearPlayer(buildingName);
        LastMessage = builder.LastMessage;
        RefreshLabels();
    }

    private void RefreshBuildButtons(GameScene scene, BuildPlacer builder)
    {
        EnsureBuildButtons();
        if(!_buildButtonsBuilt)
            return;

        var entries = new List<(BuildingDataComponent Row, bool Ready, string Reason)>();
        foreach(var row in builder.GetBuildingRows())
        {
            var ready = builder.CanBuildNow(row, out var reason);
            entries.Add((row, ready, reason));
        }
        var sorted = entries
            .OrderBy(e => e.Ready ? 0 : BuildReasonGroup(e.Reason))
            .ThenBy(e => e.Row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxBuildButtons)
            .ToList();

        var panelOpen = IsPanelOpen("build");
        for(var i = 0; i < _buildButtons.Count; i++)
        {
            var transform = _buildButtons[i].GetComponent<TransformComponent>();
            if(i >= sorted.Count)
            {
                if(_buildUsed[i] || panelOpen)
                {
                    _buildLabels[i].Text = string.Empty;
                    _buildSprites[i].TexturePath = "ui_hud_build_locked";
                    _buildButtonComponents[i].BuildingName = string.Empty;
                    _buildUsed[i] = false;
                    if(transform != null)
                        transform.Scale = Vector2.Zero;
                }
                continue;
            }

            if(!_buildUsed[i] && panelOpen && transform != null)
                transform.Scale = Vector2.One;
            _buildUsed[i] = true;

            var entry = sorted[i];
            var row = entry.Row;
            _buildButtonComponents[i].BuildingName = row.DisplayName;
            var cost = FormatBuildingCost(row);
            var status = entry.Ready
                ? "BUILD"
                : entry.Reason.StartsWith("Missing", StringComparison.OrdinalIgnoreCase)
                    ? "NEED ITEMS"
                    : "TECH LOCK";
            var text = $"{row.DisplayName}  {row.FootprintW}x{row.FootprintH}  [{cost}]  {status}";
            if(_buildLabels[i].Text != text)
                _buildLabels[i].Text = text;

            var color = entry.Ready
                ? ReadyColor
                : entry.Reason.StartsWith("Missing", StringComparison.OrdinalIgnoreCase)
                    ? NeedColor
                    : LockedColor;
            if(_buildLabels[i].TextColor != color)
                _buildLabels[i].TextColor = color;

            var texture = entry.Ready ? "ui_hud_build_ready" : "ui_hud_build_locked";
            if(_buildSprites[i].TexturePath != texture)
                _buildSprites[i].TexturePath = texture;
        }
    }

    private static int BuildReasonGroup(string reason)
    {
        if(reason.StartsWith("Missing", StringComparison.OrdinalIgnoreCase))
            return 1;
        return 2;
    }

    private static string FormatBuildingCost(BuildingDataComponent row)
    {
        if(row.CostItems == null || row.CostItems.Count == 0)
            return "free";
        var parts = new List<string>();
        for(var i = 0; i < row.CostItems.Count; i++)
        {
            var count = row.CostCounts != null && i < row.CostCounts.Count
                ? row.CostCounts[i]
                : 1;
            parts.Add($"{row.CostItems[i]} x{count}");
        }
        return string.Join(", ", parts);
    }

    /// <summary>
    /// doc 35 sec. 3.3: records readable tracking on every HUD label once at
    /// Start time (and on runtime-created labels at creation). The engine
    /// applies each label's FontSpacing to its loaded SpriteFont at font-load
    /// time; this must not be called per frame.
    /// </summary>
    private void TuneFonts()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Entities == null)
            return;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null)
                continue;
            var label = entity.GetComponent<LabelComponent>();
            if(label?.Font != null)
                SurvivalRuntimeUtil.TuneReadableFont(label, 2f);
        }
        foreach(var label in _recipeLabels)
        {
            if(label?.Font != null)
                SurvivalRuntimeUtil.TuneReadableFont(label, 2f);
        }
        foreach(var label in _buildLabels)
        {
            if(label?.Font != null)
                SurvivalRuntimeUtil.TuneReadableFont(label, 2f);
        }
    }

    public bool IsPanelOpen(string panel) => _panelOpen.TryGetValue(panel, out var open) && open;

    /// <summary>
    /// doc 35 §6.4: cached controller lookup. Re-scans only when the cached
    /// reference is missing or its entity was destroyed; every hit afterwards
    /// is bookkeeping-free.
    /// </summary>
    private T? Cached<T>(ref T? cache, GameScene? scene) where T : Engine.Core.ECS.GameComponent
    {
        if(cache != null && (cache.gameObject == null || cache.gameObject._isDestroyed))
            cache = null;
        if(cache == null)
        {
            ControllerScans++;
            cache = SurvivalRuntimeUtil.FindComponent<T>(scene);
            return cache;
        }
        CachedControllerHits++;
        return cache;
    }

    public void TogglePanel(string panel)
    {
        if(!_panelOpen.TryGetValue(panel, out var open))
            return;
        SetPanelOpen(panel, !open);
    }

    public void SetPanelOpen(string panel, bool open)
    {
        EnsureStarted();
        if(!_panelOpen.ContainsKey(panel))
            return;
        if(open)
        {
            foreach(var key in _panelOpen.Keys.ToList())
                _panelOpen[key] = string.Equals(key, panel, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            _panelOpen[panel] = false;
        }
        RefreshPanels();
        RefreshLabels();
    }

    public void CloseAllPanels()
    {
        foreach(var key in _panelOpen.Keys.ToList())
            _panelOpen[key] = false;
        RefreshPanels();
    }

    private void RefreshPanels()
    {
        var scene = gameObject?.ContextScene;
        foreach(var (panel, rootName) in PanelNames)
        {
            var root = SurvivalRuntimeUtil.FindEntity(scene, rootName);
            _panelRoots[panel] = root;
            ApplyVisibility(root, IsPanelOpen(panel));
        }
    }

    private static void ApplyVisibility(GameObject? root, bool visible)
    {
        if(root == null)
            return;

        var scale = visible ? Microsoft.Xna.Framework.Vector2.One : Microsoft.Xna.Framework.Vector2.Zero;
        var transform = root.GetComponent<TransformComponent>();
        if(transform != null)
            transform.Scale = scale;
        foreach(var child in root.GetAllChildren())
        {
            if(child == null)
                continue;
            var childTransform = child.GetComponent<TransformComponent>();
            if(childTransform != null)
                childTransform.Scale = scale;
        }
    }

    public void RefreshLabels()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        var stats = Cached(ref _stats, scene);
        var tech = Cached(ref _tech, scene);
        var inventory = Cached(ref _inventory, scene);
        var cycle = Cached(ref _cycle, scene);
        var crafter = Cached(ref _crafter, scene);
        var builder = Cached(ref _builder, scene);
        var harvester = Cached(ref _harvester, scene);

        if(stats != null)
        {
            SurvivalRuntimeUtil.SetLabelText(scene, "HpLabel",
                $"HP {stats.Health:0}/{stats.MaxHealth}   Lv {stats.Level}   XP {stats.Xp}/{stats.XpToNext}");
            var techPoints = tech?.TechPoints ?? 0;
            SurvivalRuntimeUtil.SetLabelText(scene, "PointsLabel",
                $"Tech Points: {techPoints}   Stat Points: {stats.StatPoints}");
        }

        if(cycle != null)
        {
            var viewZ = SurvivalRuntimeUtil.GetViewZ(scene);
            var playerZ = SurvivalRuntimeUtil.GetPlayerZ(scene);
            var band = SurvivalWorldSource.BandName(viewZ);
            SurvivalRuntimeUtil.SetLabelText(scene, "ClockLabel",
                $"{cycle.GetClockText()}   {band} z{viewZ}   Player z{playerZ}");
        }

        // doc 35 §6.4: closed-panel content refreshes early-out; the panel
        // toggle (SetPanelOpen -> ApplyVisibility) already scales the panel
        // root and all children to zero, so no per-frame cleanup is needed.
        if(IsPanelOpen("inventory"))
        {
            PanelRefreshCount++;
            if(inventory != null)
            {
                var items = inventory.GetItemsSnapshot();
                var text = items.Count == 0
                    ? "Inventory: empty"
                    : "Inventory:\n" + string.Join("\n", items.Select(i => $"{i.Name} x{i.Count}"));
                SurvivalRuntimeUtil.SetLabelText(scene, "InventoryItemsLabel", text);
            }
            if(crafter != null)
                RefreshRecipeButtons(scene, crafter);
        }

        if(IsPanelOpen("tech") && tech != null)
        {
            PanelRefreshCount++;
            var sb = new StringBuilder();
            sb.Append($"Tech Points: {tech.TechPoints}   Selected: {tech.SelectedTech}");
            foreach(var row in tech.GetAllTechRows())
                sb.Append('\n').Append(tech.DescribeRow(row));
            SurvivalRuntimeUtil.SetLabelText(scene, "TechLabel", sb.ToString());
        }

        if(IsPanelOpen("stats") && stats != null)
        {
            PanelRefreshCount++;
            var sb = new StringBuilder();
            sb.Append($"Unspent Stat Points: {stats.StatPoints}   Level {stats.Level}   Selected: {stats.SelectedStat}");
            foreach(var entry in stats.GetStatSnapshot())
            {
                sb.Append('\n').Append($"{entry.Row.DisplayName}: {entry.Value:0.##}  ({entry.Allocated}/{entry.Row.Cap})");
            }
            SurvivalRuntimeUtil.SetLabelText(scene, "StatsLabel", sb.ToString());
        }

        if(IsPanelOpen("build") && builder != null)
        {
            PanelRefreshCount++;
            RefreshBuildButtons(scene, builder);
        }

        if(harvester != null || crafter != null || builder != null)
        {
            var message = harvester?.LastGatherMessage ?? string.Empty;
            if(string.IsNullOrWhiteSpace(message))
                message = crafter?.LastMessage ?? string.Empty;
            if(string.IsNullOrWhiteSpace(message))
                message = builder?.LastMessage ?? string.Empty;
            LastMessage = message;
            SurvivalRuntimeUtil.SetLabelText(scene, "StatusLabel", message);
        }
    }
}
