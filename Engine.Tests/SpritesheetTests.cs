using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

public sealed class SpritesheetTests : IDisposable
{
    private readonly string _directory;

    public SpritesheetTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"t2d-sprsheet-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private static Spritesheet SampleSheet() => new()
    {
        Name = "heroes",
        TexturePath = "tiles/hero",
        CellWidth = 16,
        CellHeight = 16,
        Spacing = 2,
        Margin = 1,
        Slices = { new SpritesheetSlice { Name = "idle", Index = 0 } },
    };

    [Fact]
    public void ComputeGridSlicesUniformCellsWithSpacingAndMargin()
    {
        // 4x2 grid of 16px cells, 2px spacing, 1px margin → texture 74x43.
        var (columns, rows) = Spritesheet.ComputeGrid(16, 16, 2, 1, 74, 43);

        Assert.Equal((4, 2), (columns, rows));
    }

    [Fact]
    public void ComputeGridRejectsImpossibleInputs()
    {
        Assert.Equal((0, 0), Spritesheet.ComputeGrid(16, 16, 0, 0, 0, 100));
        Assert.Equal((0, 0), Spritesheet.ComputeGrid(0, 16, 0, 0, 64, 32));
        Assert.Equal((0, 0), Spritesheet.ComputeGrid(16, 16, 0, 0, 10, 10));
    }

    [Fact]
    public void CellRectangleForRowMajorSlices()
    {
        // 4x2 grid, 16px cells, no margin/spacing.
        Assert.Equal(new Rectangle(0, 0, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 0));
        Assert.Equal(new Rectangle(16, 0, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 1));
        Assert.Equal(new Rectangle(48, 0, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 3));
        Assert.Equal(new Rectangle(0, 16, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 4));
        Assert.Equal(new Rectangle(48, 16, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 7));
    }

    [Fact]
    public void CellRectangleAppliesMarginAndSpacing()
    {
        Assert.Equal(new Rectangle(1, 1, 16, 16), Spritesheet.CellRectangleFor(16, 16, 0, 1, 4, 2, 0));
        Assert.Equal(new Rectangle(19, 1, 16, 16), Spritesheet.CellRectangleFor(16, 16, 2, 1, 4, 2, 1));
        Assert.Equal(new Rectangle(1, 19, 16, 16), Spritesheet.CellRectangleFor(16, 16, 2, 1, 4, 2, 4));
    }

    [Fact]
    public void CellRectangleRejectsOutOfRangeSlices()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, 8));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Spritesheet.CellRectangleFor(16, 16, 0, 0, 4, 2, -1));
        Assert.Throws<InvalidOperationException>(
            () => Spritesheet.CellRectangleFor(16, 16, 0, 0, 0, 0, 0));
    }

    [Fact]
    public void SerializerRoundTripsSheetMetadataAndSlices()
    {
        var path = Path.Combine(_directory, "heroes.sprsheet");
        SpritesheetSerializer.Save(SampleSheet(), path);

        var text = File.ReadAllText(path);
        Assert.Contains("Version: 1", text);
        Assert.Contains("heroes", text);
        Assert.Contains("tiles/hero", text);

        var loaded = SpritesheetSerializer.Load(path);
        Assert.Equal("heroes", loaded.Name);
        Assert.Equal("tiles/hero", loaded.TexturePath);
        Assert.Equal(16, loaded.CellWidth);
        Assert.Equal(16, loaded.CellHeight);
        Assert.Equal(2, loaded.Spacing);
        Assert.Equal(1, loaded.Margin);
        var slice = Assert.Single(loaded.Slices);
        Assert.Equal("idle", slice.Name);
        Assert.Equal(0, slice.Index);
    }

    [Fact]
    public void SerializerRejectsMissingFilesAndFutureVersions()
    {
        Assert.Throws<FileNotFoundException>(
            () => SpritesheetSerializer.Load(Path.Combine(_directory, "missing.sprsheet")));

        var path = Path.Combine(_directory, "future.sprsheet");
        File.WriteAllText(path, "Version: 99\nName: x\n");
        Assert.Throws<SerializationVersionException>(() => SpritesheetSerializer.Load(path));
    }

    [Fact]
    public void SpritesheetsPathFollowsTheCanonicalAssetsLayout()
    {
        var root = Path.Combine(_directory, "project");
        Directory.CreateDirectory(root);
        var path = new EngineContext { CurrentProjectRoot = root }.SpritesheetsPath;

        Assert.EndsWith(Path.Combine("Content", "Assets", "Spritesheets"), path);
    }

    [Fact]
    public void SpriteComponentSlicesSerializeButOverridesDoNot()
    {
        var source = new SpriteComponent
        {
            SpriteSheetPath = "heroes",
            SliceIndex = 3,
            OverrideSourceRectangle = new Rectangle(0, 0, 16, 16),
        };

        var exported = ComponentSerializer.ExportComponent(source);

        Assert.Equal(3, Convert.ToInt32(exported["SliceIndex"]));
        Assert.Equal("heroes", exported["SpriteSheetPath"]);
        Assert.False(exported.ContainsKey("OverrideTexture"));
        Assert.False(exported.ContainsKey("OverrideSourceRectangle"));
        Assert.False(exported.ContainsKey("SourceRectangle"));

        var loaded = new SpriteComponent();
        ComponentSerializer.ImportComponent(loaded, exported);

        Assert.Equal("heroes", loaded.SpriteSheetPath);
        Assert.Equal(3, loaded.SliceIndex);
        Assert.Null(loaded.OverrideSourceRectangle);

        // Overrides clear without touching authored state.
        loaded.ResetToDefault();
        Assert.Null(loaded.OverrideTexture);
        Assert.Null(loaded.OverrideSourceRectangle);
        Assert.Equal(3, loaded.SliceIndex);
        Assert.Equal("heroes", loaded.SpriteSheetPath);
    }

    // --- LoadSprite semantics (headless: stub ContentManager + uninitialized Texture2D) ---

    /// <summary>
    /// Texture2D needs a GraphicsDevice to construct; an uninitialized
    /// instance (same seam as ShaderParameterTests) is enough for LoadSprite,
    /// which only carries it and reads its grid size.
    /// </summary>
    private static Texture2D UninitializedTexture(int? width = null, int? height = null)
    {
        var texture = (Texture2D)System.Runtime.Serialization.FormatterServices
            .GetUninitializedObject(typeof(Texture2D));
        if (width.HasValue)
            SetTextureField(texture, "width", "_width", width.Value);
        if (height.HasValue)
            SetTextureField(texture, "height", "_height", height.Value);
        return texture;
    }

    private static void SetTextureField(Texture2D texture, string primary, string fallback, int value)
    {
        typeof(Texture2D)
            .GetField(primary, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?.SetValue(texture, value);
        typeof(Texture2D)
            .GetField(fallback, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?.SetValue(texture, value);
    }

    /// <summary>ContentManager stand-in that serves one Texture2D instead of the pipeline.</summary>
    private sealed class StubTextureContentManager : ContentManager
    {
        private readonly Texture2D _texture;

        public StubTextureContentManager(IServiceProvider services, string rootDirectory, Texture2D texture)
            : base(services, rootDirectory)
            => _texture = texture;

        public override T Load<T>(string assetName)
        {
            if (typeof(T) == typeof(Texture2D))
                return (T)(object)_texture;
            throw new NotSupportedException($"Stub only serves Texture2D (asked for {typeof(T).Name}).");
        }
    }

    [Fact]
    public void LoadSpriteWithNothingAuthoredDropsTheStaleSprite()
    {
        // A loaded sprite whose keys are then cleared must stop rendering the
        // old cell: the nothing-authored fallthrough drops Texture/SourceRectangle.
        var sprite = new SpriteComponent
        {
            Texture = UninitializedTexture(),
            SourceRectangle = new Rectangle(0, 0, 16, 16),
        };

        sprite.LoadSprite(new ContentManager(new GameServiceContainer(), _directory));

        Assert.Null(sprite.Texture);
        Assert.Null(sprite.SourceRectangle);
        Assert.False(sprite.isSpriteLoaded);
    }

    [Fact]
    public void LoadSpriteDrawsTheAssignedCellAndFallsBackToTheWholeTexture()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Assets", "Spritesheets"));
        SpritesheetSerializer.Save(
            new Spritesheet { Name = "grid", TexturePath = "tiles/grid", CellWidth = 16, CellHeight = 16 },
            Path.Combine(_directory, "Assets", "Spritesheets", "grid.sprsheet"));

        // 16px cells on a 64x32 texture → 4x2 grid; the stub serves it for
        // every Texture2D load (sheet texture + potential normal map).
        var cm = new StubTextureContentManager(
            new GameServiceContainer(), _directory, UninitializedTexture(64, 32));

        // -1: the documented "whole texture" — no slice rectangle.
        var whole = new SpriteComponent { SpriteSheetPath = "grid", SliceIndex = -1 };
        whole.LoadSprite(cm);
        Assert.True(whole.isSpriteLoaded);
        Assert.NotNull(whole.Texture);
        Assert.Null(whole.SourceRectangle);

        // Out-of-range degrades to the whole texture (logged), never throws.
        var outOfRange = new SpriteComponent { SpriteSheetPath = "grid", SliceIndex = 8 };
        outOfRange.LoadSprite(cm);
        Assert.True(outOfRange.isSpriteLoaded);
        Assert.Null(outOfRange.SourceRectangle);

        // 0..N-1 draws that cell (row-major).
        var cell = new SpriteComponent { SpriteSheetPath = "grid", SliceIndex = 0 };
        cell.LoadSprite(cm);
        Assert.Equal(new Rectangle(0, 0, 16, 16), cell.SourceRectangle);

        var lastCell = new SpriteComponent { SpriteSheetPath = "grid", SliceIndex = 7 };
        lastCell.LoadSprite(cm);
        Assert.Equal(new Rectangle(48, 16, 16, 16), lastCell.SourceRectangle);
    }

    [Fact]
    public void HasAuthoredPathTreatsWhitespaceAsUnauthored()
    {
        Assert.True(SpriteComponent.HasAuthoredPath("cells"));
        Assert.False(SpriteComponent.HasAuthoredPath(null));
        Assert.False(SpriteComponent.HasAuthoredPath(""));
        Assert.False(SpriteComponent.HasAuthoredPath("   "));
    }
}
