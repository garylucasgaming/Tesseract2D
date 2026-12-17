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

/// <summary>
/// Pull-based HUD/panel presenter for the Survival template. Every frame it
/// refreshes the HUD labels (health/XP/level, tech + stat point badges,
/// day-night clock), inventory list, crafting recipe list, tech tree, stats
/// allocation and build card from the live controllers, and toggles the
/// Inventory/Crafting/Tech/Stats/Build panels from input actions.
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

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        _started = true;

        SurvivalRuntimeUtil.SetLabelText(gameObject?.ContextScene, "ControlsLabel",
            "Left Click Move   , / . View Z   E Interact   Z Attack   I Inventory & Crafting   B Build Menu   T Tech   K Stats\n" +
            "V Inventory   T/U/G Tech Select/Buy   L/H Stat Select/Spend   Esc Close");
        EnsureRecipeButtons();
        EnsureBuildButtons();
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
            return;
        EnsureStarted();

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
        TuneFonts();
        RefreshLabels();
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

        var stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
        var tech = SurvivalRuntimeUtil.FindComponent<TechController>(scene);
        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        var cycle = SurvivalRuntimeUtil.FindComponent<DayNightCycle>(scene);
        var crafter = SurvivalRuntimeUtil.FindComponent<Crafter>(scene);
        var builder = SurvivalRuntimeUtil.FindComponent<BuildPlacer>(scene);
        var harvester = SurvivalRuntimeUtil.FindComponent<Harvester>(scene);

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

        if(tech != null)
        {
            var sb = new StringBuilder();
            sb.Append($"Tech Points: {tech.TechPoints}   Selected: {tech.SelectedTech}");
            foreach(var row in tech.GetAllTechRows())
                sb.Append('\n').Append(tech.DescribeRow(row));
            SurvivalRuntimeUtil.SetLabelText(scene, "TechLabel", sb.ToString());
        }

        if(stats != null)
        {
            var sb = new StringBuilder();
            sb.Append($"Unspent Stat Points: {stats.StatPoints}   Level {stats.Level}   Selected: {stats.SelectedStat}");
            foreach(var entry in stats.GetStatSnapshot())
            {
                sb.Append('\n').Append($"{entry.Row.DisplayName}: {entry.Value:0.##}  ({entry.Allocated}/{entry.Row.Cap})");
            }
            SurvivalRuntimeUtil.SetLabelText(scene, "StatsLabel", sb.ToString());
        }

        if(builder != null)
            RefreshBuildButtons(scene, builder);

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
