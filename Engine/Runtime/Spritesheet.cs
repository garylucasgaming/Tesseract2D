using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>One optional named slice: a display name bound to a cell index.</summary>
    public sealed class SpritesheetSlice
    {
        public string Name { get; set; } = string.Empty;
        public int Index { get; set; }
    }

    /// <summary>
    /// Runtime form of a <c>.sprsheet</c> asset: one texture cut into a uniform
    /// cell grid. Slices are indices into that grid (row-major, 0-based). The
    /// texture is loaded through the ContentManager and stays caller-owned.
    /// </summary>
    public sealed class Spritesheet
    {
        public string Name { get; set; } = string.Empty;
        public string TexturePath { get; set; } = string.Empty;
        public int CellWidth { get; set; }
        public int CellHeight { get; set; }
        public int Spacing { get; set; }
        public int Margin { get; set; }
        public List<SpritesheetSlice> Slices { get; set; } = new();

        public Texture2D? Texture { get; private set; }
        public int Columns { get; private set; }
        public int Rows { get; private set; }

        public bool IsTextureLoaded => Texture is not null;

        /// <summary>
        /// Sets the grid dimensions without a texture (the slicer tool previews
        /// before a build; headless consumers resolve cell rects by index).
        /// </summary>
        public void ConfigureGrid(int textureWidth, int textureHeight)
        {
            (Columns, Rows) = ComputeGrid(CellWidth, CellHeight, Spacing, Margin, textureWidth, textureHeight);
        }

        /// <summary>Grid dimensions for a texture size; pure so tests can drive it headlessly.</summary>
        public static (int Columns, int Rows) ComputeGrid(
            int cellWidth,
            int cellHeight,
            int spacing,
            int margin,
            int textureWidth,
            int textureHeight)
        {
            if (cellWidth <= 0 || cellHeight <= 0 || textureWidth <= 0 || textureHeight <= 0)
                return (0, 0);

            var stepX = cellWidth + Math.Max(0, spacing);
            var stepY = cellHeight + Math.Max(0, spacing);

            var columns = (textureWidth - 2 * Math.Max(0, margin) + Math.Max(0, spacing)) / stepX;
            var rows = (textureHeight - 2 * Math.Max(0, margin) + Math.Max(0, spacing)) / stepY;
            return (Math.Max(0, columns), Math.Max(0, rows));
        }

        public Rectangle CellRectangle(int sliceIndex)
        {
            // Only the grid is required to slice; a texture is needed to render,
            // and a sheet without one still has Columns/Rows == 0 (clear error).
            return CellRectangleFor(
                CellWidth,
                CellHeight,
                Spacing,
                Margin,
                Columns,
                Rows,
                sliceIndex);
        }

        /// <summary>Row-major cell rect for a slice index; pure so tests can drive it headlessly.</summary>
        public static Rectangle CellRectangleFor(
            int cellWidth,
            int cellHeight,
            int spacing,
            int margin,
            int columns,
            int rows,
            int sliceIndex)
        {
            if (columns <= 0 || rows <= 0)
                throw new InvalidOperationException("[Spritesheet] The sheet grid has no cells; load a texture first.");

            if (cellWidth <= 0 || cellHeight <= 0)
                throw new ArgumentOutOfRangeException(nameof(cellWidth), "Cell dimensions must be positive.");

            var cellCount = columns * rows;
            if (sliceIndex < 0 || sliceIndex >= cellCount)
                throw new ArgumentOutOfRangeException(
                    nameof(sliceIndex),
                    sliceIndex,
                    $"[Spritesheet] The sheet has {cellCount} cells; slice {sliceIndex} is out of range.");

            var column = sliceIndex % columns;
            var row = sliceIndex / columns;
            return new Rectangle(
                Math.Max(0, margin) + column * (cellWidth + Math.Max(0, spacing)),
                Math.Max(0, margin) + row * (cellHeight + Math.Max(0, spacing)),
                cellWidth,
                cellHeight);
        }

        /// <summary>Loads the sheet's texture through the ContentManager (asset key → Textures/...).</summary>
        public void LoadTexture(ContentManager content)
        {
            ArgumentNullException.ThrowIfNull(content);
            var relativePath = AssetManager.GetContentRelativePath(TexturePath, AssetType.Texture);
            Texture = content.Load<Texture2D>(relativePath);
            (Columns, Rows) = ComputeGrid(CellWidth, CellHeight, Spacing, Margin, Texture.Width, Texture.Height);
        }

        /// <summary>
        /// Resolves a <c>.sprsheet</c> asset key relative to the project's
        /// Spritesheets folder (or the canonical <c>Content/Assets/Spritesheets</c>
        /// layout when no project is loaded). Returns null with a warning instead
        /// of throwing so a stale sprite path cannot break the render pass. Callers
        /// with a live scene context should pass it: the static
        /// <see cref="EngineContext.Current"/> is not kept in sync by every host.
        /// </summary>
        public static Spritesheet? TryLoad(ContentManager content, string assetKey, IEngineContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return null;

            var path = ResolvePath(content, assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[Spritesheet] No .sprsheet file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return Serialization.SpritesheetSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[Spritesheet] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }

        public static string? ResolvePath(ContentManager content, string assetKey, IEngineContext? context = null)
        {
            var cleanKey = assetKey.Replace('\\', '/').Trim().TrimStart('/');
            if (cleanKey.EndsWith(".sprsheet", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".sprsheet".Length];

            var effectiveContext = context ?? EngineContext.Current;
            if (effectiveContext.IsProjectLoaded)
                return Path.Combine(effectiveContext.SpritesheetsPath, cleanKey + ".sprsheet");

            var root = content?.RootDirectory;
            if (string.IsNullOrWhiteSpace(root))
                return null;

            return Path.Combine(root, "Assets", "Spritesheets", cleanKey + ".sprsheet");
        }
    }
}
