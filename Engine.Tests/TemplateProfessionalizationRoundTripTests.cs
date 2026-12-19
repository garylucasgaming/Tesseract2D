using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// doc-35 professionalization verification sweep: every NEW serialized field
/// introduced by the pass must survive a save -> strict load -> save
/// round-trip on a scratch scene (D:\Temp\opencode\, never the user's saved
/// projects), and every template's REAL scenes must strict-load with zero
/// recovery notes.
///
/// Covered fields (docs/35 plan sec. 3 + the component PRs):
/// UICanvasComponent: AspectMode, DesignResolutionX/Y, PixelPerfect,
///   SafeAreaEnabled/Left/Top/Right/Bottom, TextScaleBase,
///   TextScaleRelativeToFont, FocusNavigationEnabled, FocusBorderColor,
///   FocusBorderThickness;
/// UIElementComponent.AnchorMode; SpriteComponent.NineSlice* (+ Colour);
/// LayoutComponent: Columns, CellWidth/Height, WrapWidth/Height;
/// LabelComponent: FontSpacing, WrapText, MaxWidth;
/// DataLinkComponent: DatabaseName, RowName (RowId is a non-serialized
///   runtime alias, resolved from databases — not asserted here);
/// GridFootprintOccupancy*: Width, Height, MapName, AutoRegister,
///   OccupiedTileValue, ApplyTileValues, OccupiedTileDataId,
///   OccupiedTileDataDatabase, OccupiedTileDataName;
/// HealthComponent.MaxHealth; TriggerVolume*: Width, Height,
///   FilterComponentType, OneShot; LifetimeComponent: Seconds, ExpiryAction.
/// </summary>
public class TemplateProfessionalizationRoundTripTests
{
    private static string ScratchRoot => Path.Combine(@"D:\Temp\opencode\sweep", "roundtrip-scratch");

    [Fact]
    public void ScratchScene_NewSerializedFields_SurviveSaveLoadSave()
    {
        Directory.CreateDirectory(ScratchRoot);
        string firstPath = Path.Combine(ScratchRoot, "scratch-first.scene");
        string secondPath = Path.Combine(ScratchRoot, "scratch-second.scene");

        var context = new EngineContext { CurrentProjectRoot = ScratchRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var dataLinkId = Guid.NewGuid();
        var occupiedTileId = Guid.NewGuid();

        // --- canvas: doc 35 sec. 3.2 + 3.4 fields ---------------------------
        var canvasEntity = scene.Spawn("SweepCanvas", 0f, 0f);
        var canvas = canvasEntity.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        canvas.AspectMode = UIAspectMode.Fit;
        canvas.DesignResolutionX = 1280f;
        canvas.DesignResolutionY = 720f;
        canvas.PixelPerfect = true;
        canvas.SafeAreaEnabled = true;
        canvas.SafeAreaLeft = 11f;
        canvas.SafeAreaTop = 12f;
        canvas.SafeAreaRight = 13f;
        canvas.SafeAreaBottom = 14f;
        canvas.TextScaleBase = 52.5f;
        canvas.TextScaleRelativeToFont = true;
        canvas.FocusNavigationEnabled = true;
        canvas.FocusBorderColor = new Vector3(10f, 200f, 30f);
        canvas.FocusBorderThickness = 3.5f;

        // --- element anchoring (UIElementComponent is abstract; Label is a
        //     concrete UIElementComponent, so AnchorMode rides on it) --------
        var anchoredEntity = scene.Spawn("SweepAnchored", 40f, 60f);
        anchoredEntity.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(40f, 60f);
        var element = anchoredEntity.AddComponent<LabelComponent>();
        element.Text = "anchor";
        element.AnchorMode = UIAnchorMode.BottomRight;

        // --- sprite: nine-slice + color path ---------------------------------
        var spriteEntity = scene.Spawn("SweepSprite", 8f, 9f);
        spriteEntity.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(8f, 9f);
        var sprite = spriteEntity.AddComponent<SpriteComponent>();
        sprite.Colour = new Vector3(17f, 34f, 51f);
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 7;
        sprite.NineSliceTop = 9;
        sprite.NineSliceRight = 11;
        sprite.NineSliceBottom = 13;

        // --- layout grid/flow -------------------------------------------------
        var layoutEntity = scene.Spawn("SweepLayout", 100f, 100f);
        var layout = layoutEntity.AddComponent<LayoutComponent>();
        layout.Layout = LayoutType.Grid;
        layout.Direction = LayoutDirection.Horizontal;
        layout.Columns = 4;
        layout.CellWidth = 48.5f;
        layout.CellHeight = 64.25f;
        layout.WrapWidth = 800.5f;
        layout.WrapHeight = 600.75f;
        layout.Padding = 6;

        // --- label text layout --------------------------------------------------
        var labelEntity = scene.Spawn("SweepLabel", 120f, 120f);
        var label = labelEntity.AddComponent<LabelComponent>();
        label.FontSpacing = 2.5f;
        label.WrapText = true;
        label.MaxWidth = 321.5f;

        // --- data link ------------------------------------------------------------
        var linkEntity = scene.Spawn("SweepDataLink", 140f, 140f);
        var link = linkEntity.AddComponent<DataLinkComponent>();
        link.DatabaseName = "SweepItems";
        link.RowName = "SweepRow";
        link.RowId = dataLinkId;

        // --- gameplay primitives ---------------------------------------------------
        var occupancyEntity = scene.Spawn("SweepOccupancy", 160f, 160f);
        var occupancy = occupancyEntity.AddComponent<GridFootprintOccupancyComponent>();
        occupancy.Width = 3;
        occupancy.Height = 4;
        occupancy.MapName = "SweepTiles";
        occupancy.AutoRegister = false;
        occupancy.OccupiedTileValue = 7;
        occupancy.ApplyTileValues = false;
        occupancy.OccupiedTileDataId = occupiedTileId;
        occupancy.OccupiedTileDataDatabase = "SweepTilesDatabase";
        occupancy.OccupiedTileDataName = "SweepBlocked";

        var healthEntity = scene.Spawn("SweepHealth", 180f, 180f);
        var health = healthEntity.AddComponent<HealthComponent>();
        health.MaxHealth = 87.5f;

        var triggerEntity = scene.Spawn("SweepTrigger", 200f, 200f);
        var trigger = triggerEntity.AddComponent<TriggerVolumeComponent>();
        trigger.Width = 128.5f;
        trigger.Height = 96.25f;
        trigger.FilterComponentType = "SweepFilter";
        trigger.OneShot = true;

        var lifetimeEntity = scene.Spawn("SweepLifetime", 220f, 220f);
        var lifetime = lifetimeEntity.AddComponent<LifetimeComponent>();
        lifetime.Seconds = 12.5f;
        lifetime.ExpiryAction = LifetimeExpiryAction.FireEvent;

        // --- save 1 -> strict load -> save 2 -----------------------------------
        SceneSerializer.SaveScene(scene, firstPath);
        Assert.True(File.Exists(firstPath), "first save did not produce a file");

        var loaded = SceneSerializer.LoadScene(
            firstPath, strict: true, context, database: null, session: session,
            out List<LoadRecoveryReport>? recoveries);
        Assert.True(loaded != null, "strict load returned no scene");
        Assert.True(recoveries == null || recoveries.Count == 0,
            "strict scratch load produced recovery notes: " + DescribeRecoveries(recoveries));

        SceneSerializer.SaveScene(loaded!, secondPath);

        // The second save must be byte-identical to the first: proves the
        // import captured every authored value and nothing drifted.
        byte[] firstBytes = File.ReadAllBytes(firstPath);
        byte[] secondBytes = File.ReadAllBytes(secondPath);
        Assert.True(firstBytes.SequenceEqual(secondBytes),
            "save -> load -> save drifted: the strict load dropped or altered a serialized value");

        // --- field-by-field assertions on the loaded graph ----------------------
        var loadedCanvas = FindComponent<UICanvasComponent>(loaded!, "SweepCanvas");
        Assert.Equal(UIAspectMode.Fit, loadedCanvas.AspectMode);
        Assert.Equal(1280f, loadedCanvas.DesignResolutionX);
        Assert.Equal(720f, loadedCanvas.DesignResolutionY);
        Assert.True(loadedCanvas.PixelPerfect);
        Assert.True(loadedCanvas.SafeAreaEnabled);
        Assert.Equal(11f, loadedCanvas.SafeAreaLeft);
        Assert.Equal(12f, loadedCanvas.SafeAreaTop);
        Assert.Equal(13f, loadedCanvas.SafeAreaRight);
        Assert.Equal(14f, loadedCanvas.SafeAreaBottom);
        Assert.Equal(52.5f, loadedCanvas.TextScaleBase);
        Assert.True(loadedCanvas.TextScaleRelativeToFont);
        Assert.True(loadedCanvas.FocusNavigationEnabled);
        Assert.Equal(new Vector3(10f, 200f, 30f), loadedCanvas.FocusBorderColor);
        Assert.Equal(3.5f, loadedCanvas.FocusBorderThickness);

        var loadedElement = FindComponent<LabelComponent>(loaded!, "SweepAnchored");
        Assert.Equal(UIAnchorMode.BottomRight, loadedElement.AnchorMode);

        var loadedSprite = FindComponent<SpriteComponent>(loaded!, "SweepSprite");
        Assert.Equal(new Vector3(17f, 34f, 51f), loadedSprite.Colour);
        Assert.True(loadedSprite.NineSliceEnabled);
        Assert.Equal(7, loadedSprite.NineSliceLeft);
        Assert.Equal(9, loadedSprite.NineSliceTop);
        Assert.Equal(11, loadedSprite.NineSliceRight);
        Assert.Equal(13, loadedSprite.NineSliceBottom);

        var loadedLayout = FindComponent<LayoutComponent>(loaded!, "SweepLayout");
        Assert.Equal(LayoutType.Grid, loadedLayout.Layout);
        Assert.Equal(LayoutDirection.Horizontal, loadedLayout.Direction);
        Assert.Equal(4, loadedLayout.Columns);
        Assert.Equal(48.5f, loadedLayout.CellWidth);
        Assert.Equal(64.25f, loadedLayout.CellHeight);
        Assert.Equal(800.5f, loadedLayout.WrapWidth);
        Assert.Equal(600.75f, loadedLayout.WrapHeight);
        Assert.Equal(6, loadedLayout.Padding);

        var loadedLabel = FindComponent<LabelComponent>(loaded!, "SweepLabel");
        Assert.Equal(2.5f, loadedLabel.FontSpacing);
        Assert.True(loadedLabel.WrapText);
        Assert.Equal(321.5f, loadedLabel.MaxWidth);

        var loadedLink = FindComponent<DataLinkComponent>(loaded!, "SweepDataLink");
        Assert.Equal("SweepItems", loadedLink.DatabaseName);
        Assert.Equal("SweepRow", loadedLink.RowName);

        var loadedOccupancy = FindComponent<GridFootprintOccupancyComponent>(loaded!, "SweepOccupancy");
        Assert.Equal(3, loadedOccupancy.Width);
        Assert.Equal(4, loadedOccupancy.Height);
        Assert.Equal("SweepTiles", loadedOccupancy.MapName);
        Assert.False(loadedOccupancy.AutoRegister);
        Assert.Equal(7, loadedOccupancy.OccupiedTileValue);
        Assert.False(loadedOccupancy.ApplyTileValues);
        Assert.Equal(occupiedTileId, loadedOccupancy.OccupiedTileDataId);
        Assert.Equal("SweepTilesDatabase", loadedOccupancy.OccupiedTileDataDatabase);
        Assert.Equal("SweepBlocked", loadedOccupancy.OccupiedTileDataName);

        var loadedHealth = FindComponent<HealthComponent>(loaded!, "SweepHealth");
        Assert.Equal(87.5f, loadedHealth.MaxHealth);

        var loadedTrigger = FindComponent<TriggerVolumeComponent>(loaded!, "SweepTrigger");
        Assert.Equal(128.5f, loadedTrigger.Width);
        Assert.Equal(96.25f, loadedTrigger.Height);
        Assert.Equal("SweepFilter", loadedTrigger.FilterComponentType);
        Assert.True(loadedTrigger.OneShot);

        var loadedLifetime = FindComponent<LifetimeComponent>(loaded!, "SweepLifetime");
        Assert.Equal(12.5f, loadedLifetime.Seconds);
        Assert.Equal(LifetimeExpiryAction.FireEvent, loadedLifetime.ExpiryAction);
    }

    // --- real template scenes: strict load, zero recovery notes ---------------

    [Fact]
    public void TopDownRpgScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("TopDownRpg");

    [Fact]
    public void CardRogueliteScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("CardRoguelite");

    [Fact]
    public void DoomlikeScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("Doomlike");

    [Fact]
    public void IsoTacticsScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("IsoTactics");

    [Fact]
    public void PlatformerScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("Platformer");

    [Fact]
    public void RtsScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("Rts");

    [Fact]
    public void SurvivalScenes_LoadStrictWithZeroRecoveryNotes()
        => TemplateScenes_LoadStrictWithZeroRecoveryNotes("Survival");

    private static void TemplateScenes_LoadStrictWithZeroRecoveryNotes(string templateName)
    {
        string root = ProjectRoot(templateName);
        Assembly gameplay = LoadGameplayAssembly(templateName, root);
        TypeResolver.RegisterContextAssembly(root, gameplay);

        var context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
        context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        var session = new SessionGlobals(context, new NullInputSource());
        var database = new DatabaseManager();
        database.LoadAllDatabasesFromFolder(context.DatabasePath);

        string scenesDir = Path.Combine(root, "Content", "Assets", "Scenes");
        var sceneFiles = Directory.GetFiles(scenesDir, "*.scene");
        Assert.True(sceneFiles.Length > 0, $"No scenes found under {scenesDir}");

        var failures = new List<string>();
        foreach(string sceneFile in sceneFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var scene = SceneSerializer.LoadScene(
                    sceneFile, strict: true, context, database, session,
                    out List<LoadRecoveryReport>? recoveries);
                if(scene == null)
                    failures.Add($"{Path.GetFileName(sceneFile)}: strict load returned null");
                if(recoveries != null && recoveries.Count > 0)
                    failures.Add($"{Path.GetFileName(sceneFile)}: {DescribeRecoveries(recoveries)}");
            }
            catch(Exception ex)
            {
                failures.Add($"{Path.GetFileName(sceneFile)}: strict load threw {ex.GetType().Name}: {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0,
            $"{templateName} template scenes did not strict-load cleanly:\n" + string.Join("\n", failures));
    }

    // --- shared helpers --------------------------------------------------------

    private static T FindComponent<T>(GameScene scene, string entityName) where T : Engine.Core.ECS.GameComponent
    {
        var entity = scene.Entities.FindByName(entityName)
            ?? throw new InvalidOperationException($"Entity '{entityName}' missing from the loaded scratch scene");
        return entity.GetComponent<T>()
            ?? throw new InvalidOperationException($"No {typeof(T).Name} on entity '{entityName}'");
    }

    private static string DescribeRecoveries(List<LoadRecoveryReport>? recoveries)
    {
        if(recoveries == null)
            return string.Empty;
        return string.Join("; ", recoveries.Select(report =>
            $"{Path.GetFileName(report.SourcePath)} [{string.Join(" | ", report.Notes)}]"));
    }

    private static string ProjectRoot(string templateName)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", templateName);
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static Assembly LoadGameplayAssembly(string templateName, string root)
    {
        string assemblyName = templateName + ".Gameplay";
        string dll = Path.Combine(root, "Source", assemblyName, "bin", "Debug", "net8.0", assemblyName + ".dll");
        string csproj = Path.Combine(root, "Source", assemblyName, assemblyName + ".csproj");

        var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
        var newestScript = Directory.Exists(scriptsDir)
            ? Directory.GetFiles(scriptsDir, "*.cs").Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue).Max()
            : DateTime.MinValue;

        if(!File.Exists(dll) || File.GetLastWriteTimeUtc(dll) < newestScript)
        {
            // The shared gate keeps this from racing the per-template harness
            // builds that other test classes trigger in parallel (see
            // TemplateBuildGate).
            lock(TemplateBuildGate.BuildLock)
            {
                var info = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -v q --nologo --no-restore")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                if(process.ExitCode != 0)
                {
                    var tail = string.Join("\n", output.Split('\n')
                        .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                    throw new InvalidOperationException(
                        $"Building the template's {assemblyName} assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
                }
            }
        }

        Assert.True(File.Exists(dll), $"{assemblyName} not built at {dll}");
        return Assembly.LoadFrom(dll);
    }
}
